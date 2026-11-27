using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public class SentinelHubClient : ISentinelHubClient
    {
        private readonly HttpClient _httpClient;
        private readonly SentinelHubSettings _settings;
        private readonly IMemoryCache _memoryCache;
        private readonly ILogger<SentinelHubClient> _logger;

        private const string TokenCacheKey = "Copernicus_SentinelHub_AccessToken";

        /// <summary>
        /// Global gate across concurrent Sentinel-5P Statistical API calls (2-3 calls in parallel)
        /// so Copernicus CDSE is never flooded with simultaneous heavy P1D aggregations.
        /// </summary>
        private static readonly SemaphoreSlim GlobalStatisticalGate = new(3, 3);

        public const string ProcessImageMimeType = "image/png";

        private const string Sentinel2TrueColourEvalscript = @"//VERSION=3
function setup() {
  return {
    input: [""B02"", ""B03"", ""B04""],
    output: {
      bands: 3,
      sampleType: ""AUTO""
    }
  };
}

function evaluatePixel(sample) {
  return [
    2.5 * sample.B04,
    2.5 * sample.B03,
    2.5 * sample.B02
  ];
}";

        private static string BuildSentinel2FurnaceHeatEvalscript(double b12Threshold)
        {
            var thresh = b12Threshold.ToString("0.###", CultureInfo.InvariantCulture);
            return $@"//VERSION=3
function setup() {{
  return {{
    input: [{{
      bands: [""B12"", ""SCL"", ""dataMask""]
    }}],
    output: [
      {{
        id: ""output_b12"",
        bands: 1,
        sampleType: ""FLOAT32""
      }},
      {{
        id: ""output_hot"",
        bands: 1,
        sampleType: ""FLOAT32""
      }},
      {{
        id: ""dataMask"",
        bands: 1
      }}
    ]
  }};
}}

function evaluatePixel(s) {{
  const scl = s.SCL;
  // Mask out no-data(0), saturated(1), dark/shadows(2,3), water(6), clouds(8,9,10), snow/ice(11)
  const isInvalid = s.dataMask === 0 || scl === 0 || scl === 1 || scl === 2 || scl === 3 || scl === 6 || scl === 8 || scl === 9 || scl === 10 || scl === 11;
  if (isInvalid) {{
    return {{
      output_b12: [NaN],
      output_hot: [NaN],
      dataMask: [0]
    }};
  }}
  return {{
    output_b12: [s.B12],
    output_hot: [s.B12 > {thresh} ? 1 : 0],
    dataMask: [1]
  }};
}}";
        }

        private static string BuildSentinel5pGasEvalscript(string gasBand)
        {
            var normalizedBand = string.IsNullOrWhiteSpace(gasBand) ? "NO2" : gasBand.Trim().ToUpperInvariant();
            return $@"//VERSION=3
function setup() {{
  return {{
    input: [{{
      bands: [""{normalizedBand}"", ""dataMask""]
    }}],
    output: [
      {{
        id: ""output_gas"",
        bands: 1,
        sampleType: ""FLOAT32""
      }},
      {{
        id: ""dataMask"",
        bands: 1
      }}
    ]
  }};
}}

function evaluatePixel(samples) {{
  return {{
    output_gas: [samples.{normalizedBand}],
    dataMask: [samples.dataMask]
  }};
}}";
        }

        public SentinelHubClient(
            HttpClient httpClient,
            IOptions<SentinelHubSettings> settings,
            IMemoryCache memoryCache,
            ILogger<SentinelHubClient> logger)
        {
            _httpClient = httpClient;
            _settings = settings.Value;
            _memoryCache = memoryCache;
            _logger = logger;
        }

        public async Task<string> GetAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
        {
            if (!forceRefresh && _memoryCache.TryGetValue(TokenCacheKey, out string? cachedToken) && !string.IsNullOrWhiteSpace(cachedToken))
            {
                return cachedToken;
            }

            var clientId = _settings.ClientId?.Trim();
            var clientSecret = _settings.ClientSecret?.Trim();

            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            {
                var msg = "Copernicus Sentinel Hub credentials are not configured. Please set SentinelHub:ClientId and SentinelHub:ClientSecret via user-secrets or environment variables (CLIENT_ID, CLIENT_SECRET).";
                _logger.LogWarning(msg);
                throw new InvalidOperationException(msg);
            }

            var tokenUrl = !string.IsNullOrWhiteSpace(_settings.TokenUrl)
                ? _settings.TokenUrl
                : "https://identity.dataspace.copernicus.eu/auth/realms/CDSE/protocol/openid-connect/token";

            var formData = new Dictionary<string, string>
            {
                { "grant_type", "client_credentials" },
                { "client_id", clientId },
                { "client_secret", clientSecret }
            };

            using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
            {
                Content = new FormUrlEncodedContent(formData)
            };

            _logger.LogInformation("[SentinelHub-Token] Requesting OAuth2 token from Copernicus CDSE token endpoint");
            var sw = Stopwatch.StartNew();

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(tokenRequest, cancellationToken);
                sw.Stop();
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested || ex.InnerException is TimeoutException)
            {
                sw.Stop();
                _logger.LogError(ex, "[SentinelHub-Token] TIMEOUT: Token request timed out after {ElapsedMs}ms", sw.ElapsedMilliseconds);
                throw new SentinelHubAuthException($"Copernicus OAuth token request timed out after {sw.ElapsedMilliseconds}ms.", ex);
            }
            catch (Exception ex) when (ex is not SentinelHubException)
            {
                sw.Stop();
                _logger.LogError(ex, "[SentinelHub-Token] Token request failed after {ElapsedMs}ms: {Message}", sw.ElapsedMilliseconds, ex.Message);
                throw new SentinelHubAuthException($"Copernicus OAuth token request network error after {sw.ElapsedMilliseconds}ms: {ex.Message}", ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("[SentinelHub-Token] Failed to acquire access token after {ElapsedMs}ms. Status: {StatusCode}, Details: {Details}", sw.ElapsedMilliseconds, response.StatusCode, errorBody);

                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.BadRequest)
                {
                    throw new SentinelHubAuthException($"Copernicus authentication failed ({response.StatusCode}): Invalid ClientId or ClientSecret. Server response: {errorBody}");
                }

                if ((int)response.StatusCode == 429)
                {
                    throw new HttpRequestException("Copernicus authentication rate limit reached (HTTP 429). Please try again shortly.", null, HttpStatusCode.TooManyRequests);
                }

                throw new HttpRequestException($"Copernicus token endpoint returned error status {response.StatusCode}: {errorBody}", null, response.StatusCode);
            }

            var jsonContent = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(jsonContent);
            var root = doc.RootElement;

            if (!root.TryGetProperty("access_token", out var tokenProp))
            {
                throw new InvalidOperationException("Copernicus token response did not contain 'access_token'.");
            }

            var accessToken = tokenProp.GetString() ?? throw new InvalidOperationException("Parsed access token is null.");
            var expiresInSeconds = root.TryGetProperty("expires_in", out var expProp) ? expProp.GetInt32() : 3600;

            var cacheDuration = TimeSpan.FromSeconds(Math.Max(60, expiresInSeconds - 60));
            _memoryCache.Set(TokenCacheKey, accessToken, cacheDuration);

            _logger.LogInformation("[SentinelHub-Token] Copernicus access token acquired in {ElapsedMs}ms and cached for {DurationSeconds} seconds", sw.ElapsedMilliseconds, cacheDuration.TotalSeconds);
            return accessToken;
        }

        public async Task<RawSatelliteImageResponse> GetProcessImageAsync(IndustrialSiteConfig site, CancellationToken cancellationToken = default)
        {
            return await ExecuteWithTokenRetryAsync(async (token) =>
            {
                var baseUrl = !string.IsNullOrWhiteSpace(_settings.BaseUrl)
                    ? _settings.BaseUrl.TrimEnd('/')
                    : "https://sh.dataspace.copernicus.eu";

                var processEndpoint = $"{baseUrl}/api/v1/process";

                var now = DateTime.UtcNow;
                var daysBack = site.ImageDaysBack > 0 ? site.ImageDaysBack : 90;
                var fromDate = now.AddDays(-daysBack);

                var fromIso = fromDate.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var toIso = now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

                var bbox = (site.BoundingBox != null && site.BoundingBox.Length == 4)
                    ? site.BoundingBox
                    : new double[] { 69.820, 22.300, 69.910, 22.390 };

                var requestedWidth = site.ImageWidth > 0 ? site.ImageWidth : 512;
                var requestedHeight = site.ImageHeight > 0 ? site.ImageHeight : 512;
                var width = Math.Clamp(requestedWidth, 256, 1024);
                var height = Math.Clamp(requestedHeight, 256, 1024);
                var cloudCoverage = site.MaxCloudCoverage > 0 ? site.MaxCloudCoverage : 20;

                var requestBody = new
                {
                    input = new
                    {
                        bounds = new
                        {
                            bbox = bbox,
                            properties = new
                            {
                                crs = "http://www.opengis.net/def/crs/OGC/1.3/CRS84"
                            }
                        },
                        data = new object[]
                        {
                            new
                            {
                                type = "sentinel-2-l2a",
                                dataFilter = new
                                {
                                    timeRange = new
                                    {
                                        from = fromIso,
                                        to = toIso
                                    },
                                    maxCloudCoverage = cloudCoverage,
                                    mosaickingOrder = "mostRecent"
                                }
                            }
                        }
                    },
                    output = new
                    {
                        width = width,
                        height = height,
                        responses = new object[]
                        {
                            new
                            {
                                identifier = "default",
                                format = new
                                {
                                    type = ProcessImageMimeType
                                }
                            }
                        }
                    },
                    evalscript = Sentinel2TrueColourEvalscript
                };

                var jsonPayload = JsonSerializer.Serialize(requestBody);
                using var request = new HttpRequestMessage(HttpMethod.Post, processEndpoint)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };

                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Accept.Clear();
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(ProcessImageMimeType));

                var sw = Stopwatch.StartNew();
                HttpResponseMessage response;
                try
                {
                    response = await _httpClient.SendAsync(request, cancellationToken);
                    sw.Stop();
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested || ex.InnerException is TimeoutException)
                {
                    sw.Stop();
                    throw new SentinelHubImageException($"Sentinel Hub Process API (image) request timed out after {sw.ElapsedMilliseconds}ms.", ex);
                }
                catch (Exception ex) when (ex is not SentinelHubException)
                {
                    sw.Stop();
                    throw new SentinelHubImageException($"Sentinel Hub Process API (image) failed after {sw.ElapsedMilliseconds}ms: {ex.Message}", ex);
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new SentinelHubUnauthorizedException("Received 401 Unauthorized from Process API");
                }

                if ((int)response.StatusCode == 429)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta?.TotalSeconds;
                    throw new HttpRequestException($"Sentinel Hub Process API rate limit reached (HTTP 429). Retry after {retryAfter ?? 15} seconds.", null, HttpStatusCode.TooManyRequests);
                }

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = await response.Content.ReadAsStringAsync(cancellationToken);
                    throw new SentinelHubImageException($"Sentinel Hub Process API (image) error ({response.StatusCode}): {errorDetails}");
                }

                var imageBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                var contentType = response.Content.Headers.ContentType?.MediaType ?? ProcessImageMimeType;

                return new RawSatelliteImageResponse(
                    ImageBytes: imageBytes,
                    ContentType: contentType,
                    FromDateIso: fromIso,
                    ToDateIso: toIso,
                    Width: width,
                    Height: height
                );
            }, cancellationToken);
        }

        /// <summary>
        /// Queries Sentinel Hub Statistical API for daily (P1D, qa_value > 0.75) Sentinel-5P NO2 observations
        /// aggregated into calendar months over an explicit UTC date range, requesting 12 months per call
        /// with up to 3 calls in parallel.
        /// </summary>
        public async Task<StatisticalSeriesResponse> GetMonthlyGasStatisticsForRangeAsync(
            IndustrialSiteConfig site,
            string gasBand,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken cancellationToken = default)
        {
            var normalizedGas = string.IsNullOrWhiteSpace(gasBand) ? "NO2" : gasBand.Trim().ToUpperInvariant();
            if (toUtc <= fromUtc)
            {
                return new StatisticalSeriesResponse(
                    SiteId: site.Id,
                    SiteName: site.Name,
                    Unit: "mol/m²",
                    TotalMonths: 0,
                    ValidMonths: 0,
                    Points: Array.Empty<StatisticalDataPoint>());
            }

            return await ExecuteWithTokenRetryAsync(async (token) =>
            {
                var baseUrl = !string.IsNullOrWhiteSpace(_settings.BaseUrl)
                    ? _settings.BaseUrl.TrimEnd('/')
                    : "https://sh.dataspace.copernicus.eu";

                var statisticsEndpoint = $"{baseUrl}/api/v1/statistics";

                var bbox = (site.BoundingBox != null && site.BoundingBox.Length == 4)
                    ? site.BoundingBox
                    : new double[] { 69.820, 22.300, 69.910, 22.390 };

                var chunks = BuildMonthlyChunks(fromUtc, toUtc, 12);

                _logger.LogInformation("[SentinelHub-Statistical{Gas}] Fetching {From:yyyy-MM-dd} to {To:yyyy-MM-dd} for {SiteId} in {ChunkCount} 12-month chunk(s)",
                    normalizedGas, fromUtc, toUtc, site.Id, chunks.Count);

                var totalSw = Stopwatch.StartNew();

                Exception? firstChunkFailure = null;
                var chunkTasks = chunks.Select(async chunk =>
                {
                    await GlobalStatisticalGate.WaitAsync(cancellationToken);
                    try
                    {
                        var pts = await FetchSingleStatisticalChunkAsync(
                            statisticsEndpoint,
                            token,
                            site,
                            normalizedGas,
                            bbox,
                            chunk.From,
                            chunk.To,
                            chunk.Index,
                            chunks.Count,
                            cancellationToken);
                        return (Succeeded: true, Points: pts);
                    }
                    catch (SentinelHubUnauthorizedException)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref firstChunkFailure, ex, null);
                        _logger.LogWarning("[SentinelHub-Statistical{Gas}] Chunk {Index}/{Total} failed ({Message}); continuing with remaining chunks.",
                            normalizedGas, chunk.Index, chunks.Count, ex.Message);
                        return (Succeeded: false, Points: new List<StatisticalDataPoint>());
                    }
                    finally
                    {
                        GlobalStatisticalGate.Release();
                    }
                });

                var chunkResults = await Task.WhenAll(chunkTasks);
                totalSw.Stop();

                if (chunkResults.All(r => !r.Succeeded) && firstChunkFailure != null)
                {
                    throw firstChunkFailure;
                }

                var points = chunkResults
                    .Where(r => r.Succeeded)
                    .SelectMany(r => r.Points)
                    .GroupBy(p => p.Month)
                    .Select(g => g.OrderByDescending(p => p.HasValidData).ThenByDescending(p => p.SampleCount).First())
                    .OrderBy(p => p.FromUtc)
                    .ToList();

                var validCount = points.Count(p => p.HasValidData && p.MeanNo2.HasValue);

                _logger.LogInformation("[SentinelHub-Statistical{Gas}] Completed {ChunkCount} chunk(s) for {SiteId} in {ElapsedMs}ms. Points: {TotalPoints}, Valid: {ValidCount}",
                    normalizedGas, chunks.Count, site.Id, totalSw.ElapsedMilliseconds, points.Count, validCount);

                return new StatisticalSeriesResponse(
                    SiteId: site.Id,
                    SiteName: site.Name,
                    Unit: "mol/m²",
                    TotalMonths: points.Count,
                    ValidMonths: validCount,
                    Points: points
                );
            }, cancellationToken);
        }

        private async Task<List<StatisticalDataPoint>> FetchSingleStatisticalChunkAsync(
            string statisticsEndpoint,
            string token,
            IndustrialSiteConfig site,
            string gasBand,
            double[] bbox,
            DateTime chunkFrom,
            DateTime chunkTo,
            int chunkIndex,
            int totalChunks,
            CancellationToken cancellationToken)
        {
            var fromIso = chunkFrom.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var toIso = chunkTo.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            // Sentinel-5P QA threshold: NO2 qa_value > 0.75 (minQa 76)
            const int minQa = 76;

            var requestBody = new
            {
                input = new
                {
                    bounds = new
                    {
                        bbox = bbox,
                        properties = new
                        {
                            crs = "http://www.opengis.net/def/crs/OGC/1.3/CRS84"
                        }
                    },
                    data = new object[]
                    {
                        new
                        {
                            type = "sentinel-5p-l2",
                            dataFilter = new { },
                            processing = new
                            {
                                minQa = minQa
                            }
                        }
                    }
                },
                aggregation = new
                {
                    timeRange = new
                    {
                        from = fromIso,
                        to = toIso
                    },
                    aggregationInterval = new
                    {
                        of = "P1D"
                    },
                    resx = 0.05,
                    resy = 0.05,
                    evalscript = BuildSentinel5pGasEvalscript(gasBand)
                }
            };

            var jsonPayload = JsonSerializer.Serialize(requestBody);
            HttpRequestMessage CreateRequest()
            {
                var req = new HttpRequestMessage(HttpMethod.Post, statisticsEndpoint)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Clear();
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return req;
            }

            _logger.LogInformation("[SentinelHub-Statistical{Gas}] Executing chunk {Index}/{Total} ({From:yyyy-MM-dd} to {To:yyyy-MM-dd}) for {SiteId}",
                gasBand, chunkIndex, totalChunks, chunkFrom, chunkTo, site.Id);

            var chunkSw = Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                response = await SendStatisticalWithRetryAsync(CreateRequest, $"Statistical {gasBand} chunk {chunkIndex}/{totalChunks}", cancellationToken);
                chunkSw.Stop();
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested || ex.InnerException is TimeoutException)
            {
                chunkSw.Stop();
                _logger.LogError(ex, "[SentinelHub-Statistical{Gas}] TIMEOUT: Statistical chunk {Index}/{Total} timed out after {ElapsedMs}ms",
                    gasBand, chunkIndex, totalChunks, chunkSw.ElapsedMilliseconds);
                throw new SentinelHubStatisticalException(
                    $"Sentinel Hub Statistical API ({gasBand}) request timed out after {chunkSw.ElapsedMilliseconds}ms while requesting chunk {chunkIndex}/{totalChunks} ({chunkFrom:yyyy-MM-dd} to {chunkTo:yyyy-MM-dd}).",
                    ex);
            }
            catch (Exception ex) when (ex is not SentinelHubException)
            {
                chunkSw.Stop();
                _logger.LogError(ex, "[SentinelHub-Statistical{Gas}] Statistical chunk {Index}/{Total} network error after {ElapsedMs}ms: {Message}",
                    gasBand, chunkIndex, totalChunks, chunkSw.ElapsedMilliseconds, ex.Message);
                throw new SentinelHubStatisticalException(
                    $"Sentinel Hub Statistical API ({gasBand}) network error on chunk {chunkIndex}/{totalChunks} after {chunkSw.ElapsedMilliseconds}ms: {ex.Message}",
                    ex);
            }

            using (response)
            {
                var puCost = ExtractProcessingUnits(response);
                CopernicusTelemetryContext.Current?.Record(new CopernicusCallMetric
                {
                    Operation = $"Statistical-{gasBand}",
                    SiteId = site.Id,
                    Range = $"{chunkFrom:yyyy-MM-dd}..{chunkTo:yyyy-MM-dd}",
                    StatusCode = (int)response.StatusCode,
                    ElapsedMs = chunkSw.ElapsedMilliseconds,
                    ProcessingUnits = puCost
                });

                _logger.LogInformation(
                    "[Copernicus-Call] Statistical-{Gas} | Site={SiteId} | Range={From:yyyy-MM-dd}..{To:yyyy-MM-dd} | Status={Status} | ElapsedMs={ElapsedMs} | EstPU={PU}",
                    gasBand, site.Id, chunkFrom, chunkTo, (int)response.StatusCode, chunkSw.ElapsedMilliseconds,
                    puCost.HasValue ? puCost.Value.ToString("0.###", CultureInfo.InvariantCulture) : "n/a");

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new SentinelHubUnauthorizedException("Received 401 Unauthorized from Statistical API");
                }

                if ((int)response.StatusCode == 429)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta?.TotalSeconds;
                    throw new HttpRequestException($"Sentinel Hub Statistical API rate limit reached (HTTP 429). Retry after {retryAfter ?? 15} seconds.", null, HttpStatusCode.TooManyRequests);
                }

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogError("[SentinelHub-Statistical{Gas}] Statistical chunk {Index}/{Total} failed with status {StatusCode} after {ElapsedMs}ms: {Details}",
                        gasBand, chunkIndex, totalChunks, response.StatusCode, chunkSw.ElapsedMilliseconds, errorDetails);
                    throw new SentinelHubStatisticalException(
                        $"Sentinel Hub Statistical API ({gasBand}) failed on chunk {chunkIndex}/{totalChunks} with HTTP {response.StatusCode}: {errorDetails}");
                }

                var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
                return ParseDailyGasResponseToMonthly(responseJson);
            }
        }

        private List<StatisticalDataPoint> ParseDailyGasResponseToMonthly(string json)
        {
            var dailyObservations = new List<(DateTime DateUtc, double? MeanVal, bool IsValidDay)>();

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (!root.TryGetProperty("data", out var dataArray) || dataArray.ValueKind != JsonValueKind.Array)
                {
                    _logger.LogWarning("Statistical API response contains no 'data' array. Returning empty series.");
                    return new List<StatisticalDataPoint>();
                }

                foreach (var item in dataArray.EnumerateArray())
                {
                    DateTime fromUtc = DateTime.MinValue;
                    if (item.TryGetProperty("interval", out var intervalProp) &&
                        intervalProp.TryGetProperty("from", out var fromP) &&
                        DateTime.TryParse(fromP.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var fVal))
                    {
                        fromUtc = fVal;
                    }

                    if (fromUtc == DateTime.MinValue) continue;

                    double? dayMean = null;
                    bool isValidDay = false;

                    if (item.TryGetProperty("outputs", out var outputsProp) && outputsProp.ValueKind == JsonValueKind.Object)
                    {
                        JsonProperty? targetOutput = null;
                        foreach (var outProp in outputsProp.EnumerateObject())
                        {
                            if (outProp.Name.Equals("output_gas", StringComparison.OrdinalIgnoreCase) ||
                                outProp.Name.Equals("output_NO2", StringComparison.OrdinalIgnoreCase) ||
                                outProp.Name.Equals("default", StringComparison.OrdinalIgnoreCase))
                            {
                                targetOutput = outProp;
                                break;
                            }
                        }

                        if (!targetOutput.HasValue)
                        {
                            using var enumerator = outputsProp.EnumerateObject();
                            if (enumerator.MoveNext()) targetOutput = enumerator.Current;
                        }

                        if (targetOutput.HasValue && targetOutput.Value.Value.TryGetProperty("bands", out var bandsProp) && bandsProp.ValueKind == JsonValueKind.Object)
                        {
                            using var bandEnum = bandsProp.EnumerateObject();
                            if (bandEnum.MoveNext())
                            {
                                var bandObj = bandEnum.Current.Value;
                                if (bandObj.TryGetProperty("stats", out var statsProp) && statsProp.ValueKind == JsonValueKind.Object)
                                {
                                    int sampleCount = statsProp.TryGetProperty("sampleCount", out var scProp) && scProp.TryGetInt32(out var sc) ? sc : 0;
                                    int noDataCount = statsProp.TryGetProperty("noDataCount", out var ndProp) && ndProp.TryGetInt32(out var nd) ? nd : 0;
                                    int validPixels = Math.Max(0, sampleCount - noDataCount);

                                    if (validPixels > 0 && statsProp.TryGetProperty("mean", out var meanProp) && meanProp.ValueKind == JsonValueKind.Number)
                                    {
                                        double rawMean = meanProp.GetDouble();
                                        if (!double.IsNaN(rawMean) && !double.IsInfinity(rawMean))
                                        {
                                            dayMean = rawMean;
                                            isValidDay = true;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    dailyObservations.Add((fromUtc, dayMean, isValidDay));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to parse P1D Statistical API JSON response");
            }

            int minValidDays = _settings.MinValidDaysPerMonth > 0 ? _settings.MinValidDaysPerMonth : 8;
            var groupedByMonth = dailyObservations.GroupBy(d => new DateTime(d.DateUtc.Year, d.DateUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc));
            var results = new List<StatisticalDataPoint>();

            foreach (var grp in groupedByMonth.OrderBy(g => g.Key))
            {
                var monthStart = grp.Key;
                var monthEnd = monthStart.AddMonths(1);
                var validDailyMeans = grp.Where(d => d.IsValidDay && d.MeanVal.HasValue).Select(d => d.MeanVal!.Value).ToList();
                int validDays = validDailyMeans.Count;
                bool meetsThreshold = validDays >= minValidDays;

                results.Add(new StatisticalDataPoint(
                    Month: monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    MonthLabel: monthStart.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromUtc: monthStart,
                    ToUtc: monthEnd,
                    MeanNo2: meetsThreshold ? validDailyMeans.Average() : null,
                    SampleCount: validDays,
                    HasValidData: meetsThreshold,
                    Status: meetsThreshold
                        ? $"Valid ({validDays} valid days)"
                        : (validDays == 0
                            ? "No valid daily observations (cloud/QA)"
                            : $"No data ({validDays}/{minValidDays} valid days)")
                ));
            }

            return results;
        }

        private static double? ExtractProcessingUnits(HttpResponseMessage response)
        {
            string[] headerNames = { "X-Processing-Units", "X-SH-ProcessingUnits", "X-Copernicus-Processing-Units" };
            foreach (var headerName in headerNames)
            {
                if (response.Headers.TryGetValues(headerName, out var values))
                {
                    var raw = values.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(raw) &&
                        double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    {
                        return parsed;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Fetches monthly Sentinel-2 L2A SWIR B12 furnace heat hot-pixel statistics inside PlantCoreBoundingBox
        /// and HeatControlBoundingBox over an explicit UTC date range using 12-month P1D chunks (no median second pass).
        /// </summary>
        public async Task<FurnaceHeatSeriesResponse> GetMonthlyFurnaceHeatForRangeAsync(
            IndustrialSiteConfig site,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken cancellationToken = default)
        {
            if (toUtc <= fromUtc)
            {
                return new FurnaceHeatSeriesResponse(site.Id, site.Name, 0, 0, Array.Empty<FurnaceHeatDataPoint>());
            }

            return await ExecuteWithTokenRetryAsync(async (token) =>
            {
                var baseUrl = !string.IsNullOrWhiteSpace(_settings.BaseUrl)
                    ? _settings.BaseUrl.TrimEnd('/')
                    : "https://sh.dataspace.copernicus.eu";

                var statisticsEndpoint = $"{baseUrl}/api/v1/statistics";
                var coreBbox = site.GetEffectivePlantCoreBoundingBox();
                var controlBbox = site.GetEffectiveHeatControlBoundingBox();
                double b12Thresh = site.GetEffectiveHotPixelB12Threshold(_settings);
                double minValidRatio = site.GetEffectiveMinValidPixelRatio(_settings);
                var chunks = BuildMonthlyChunks(fromUtc, toUtc, 12);

                _logger.LogInformation("[SentinelHub-FurnaceHeat] Fetching {From:yyyy-MM-dd} to {To:yyyy-MM-dd} for {SiteId} in {ChunkCount} 12-month chunk(s) (B12>{Thresh:0.##}, MinValid={MinValid:0.##})",
                    fromUtc, toUtc, site.Id, chunks.Count, b12Thresh, minValidRatio);

                var totalSw = Stopwatch.StartNew();
                Exception? firstChunkFailure = null;

                var chunkTasks = chunks.Select(async chunk =>
                {
                    await GlobalStatisticalGate.WaitAsync(cancellationToken);
                    try
                    {
                        var plantTask = FetchSingleFurnaceHeatBoxChunkAsync(
                            statisticsEndpoint, token, site, "plant", coreBbox, b12Thresh, minValidRatio,
                            chunk.From, chunk.To, chunk.Index, chunks.Count, cancellationToken);

                        var controlTask = controlBbox != null
                            ? FetchSingleFurnaceHeatBoxChunkAsync(
                                statisticsEndpoint, token, site, "control", controlBbox, b12Thresh, minValidRatio,
                                chunk.From, chunk.To, chunk.Index, chunks.Count, cancellationToken)
                            : Task.FromResult(new Dictionary<string, (int UsableDates, double MeanHotPixels, double MeanValidRatio)>());

                        await Task.WhenAll(plantTask, controlTask);

                        var pts = CombinePlantAndControlMonths(chunk.From, chunk.To, plantTask.Result, controlTask.Result);
                        return (Succeeded: true, Points: pts);
                    }
                    catch (SentinelHubUnauthorizedException)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref firstChunkFailure, ex, null);
                        _logger.LogWarning("[SentinelHub-FurnaceHeat] Chunk {Index}/{Total} failed ({Message}); continuing with remaining chunks.",
                            chunk.Index, chunks.Count, ex.Message);
                        return (Succeeded: false, Points: new List<FurnaceHeatDataPoint>());
                    }
                    finally
                    {
                        GlobalStatisticalGate.Release();
                    }
                });

                var chunkResults = await Task.WhenAll(chunkTasks);
                totalSw.Stop();

                if (chunkResults.All(r => !r.Succeeded) && firstChunkFailure != null)
                {
                    throw firstChunkFailure;
                }

                var points = chunkResults
                    .Where(r => r.Succeeded)
                    .SelectMany(r => r.Points)
                    .GroupBy(p => p.Month)
                    .Select(g => g.OrderByDescending(p => p.HasValidData).ThenByDescending(p => p.UsableDateCount).First())
                    .OrderBy(p => p.FromUtc)
                    .ToList();

                int validCount = points.Count(p => p.HasValidData);

                _logger.LogInformation("[SentinelHub-FurnaceHeat] Completed {ChunkCount} chunk(s) for {SiteId} in {ElapsedMs}ms. Points: {TotalPoints}, Valid: {ValidCount}",
                    chunks.Count, site.Id, totalSw.ElapsedMilliseconds, points.Count, validCount);

                return new FurnaceHeatSeriesResponse(
                    SiteId: site.Id,
                    SiteName: site.Name,
                    TotalMonths: points.Count,
                    ValidMonths: validCount,
                    Points: points);
            }, cancellationToken);
        }

        private async Task<Dictionary<string, (int UsableDates, double MeanHotPixels, double MeanValidRatio)>> FetchSingleFurnaceHeatBoxChunkAsync(
            string statisticsEndpoint,
            string token,
            IndustrialSiteConfig site,
            string boxRole,
            double[] bbox,
            double b12Thresh,
            double minValidRatio,
            DateTime chunkFrom,
            DateTime chunkTo,
            int chunkIndex,
            int totalChunks,
            CancellationToken cancellationToken)
        {
            var fromIso = chunkFrom.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var toIso = chunkTo.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            var requestBody = new
            {
                input = new
                {
                    bounds = new
                    {
                        bbox = bbox,
                        properties = new { crs = "http://www.opengis.net/def/crs/OGC/1.3/CRS84" }
                    },
                    data = new object[]
                    {
                        new
                        {
                            type = "sentinel-2-l2a",
                            dataFilter = new { mosaickingOrder = "leastCC" }
                        }
                    }
                },
                aggregation = new
                {
                    timeRange = new { from = fromIso, to = toIso },
                    aggregationInterval = new { of = "P1D" },
                    resx = 0.0002,
                    resy = 0.0002,
                    evalscript = BuildSentinel2FurnaceHeatEvalscript(b12Thresh)
                }
            };

            var jsonPayload = JsonSerializer.Serialize(requestBody);
            HttpRequestMessage CreateRequest()
            {
                var req = new HttpRequestMessage(HttpMethod.Post, statisticsEndpoint)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Clear();
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return req;
            }

            var chunkSw = Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                response = await SendStatisticalWithRetryAsync(CreateRequest, $"FurnaceHeat-{boxRole} chunk {chunkIndex}/{totalChunks}", cancellationToken);
                chunkSw.Stop();
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested || ex.InnerException is TimeoutException)
            {
                chunkSw.Stop();
                throw new SentinelHubStatisticalException(
                    $"Sentinel Hub Sentinel-2 FurnaceHeat ({boxRole}) request timed out after {chunkSw.ElapsedMilliseconds}ms on chunk {chunkIndex}/{totalChunks}.", ex);
            }
            catch (Exception ex) when (ex is not SentinelHubException)
            {
                chunkSw.Stop();
                throw new SentinelHubStatisticalException(
                    $"Sentinel Hub Sentinel-2 FurnaceHeat ({boxRole}) network error on chunk {chunkIndex}/{totalChunks}: {ex.Message}", ex);
            }

            using (response)
            {
                var puCost = ExtractProcessingUnits(response);
                CopernicusTelemetryContext.Current?.Record(new CopernicusCallMetric
                {
                    Operation = $"Statistical-FurnaceHeat-{boxRole}",
                    SiteId = site.Id,
                    Range = $"{chunkFrom:yyyy-MM-dd}..{chunkTo:yyyy-MM-dd}",
                    StatusCode = (int)response.StatusCode,
                    ElapsedMs = chunkSw.ElapsedMilliseconds,
                    ProcessingUnits = puCost
                });

                _logger.LogInformation(
                    "[Copernicus-Call] Statistical-FurnaceHeat-{Role} | Site={SiteId} | Range={From:yyyy-MM-dd}..{To:yyyy-MM-dd} | Status={Status} | ElapsedMs={ElapsedMs} | EstPU={PU}",
                    boxRole, site.Id, chunkFrom, chunkTo, (int)response.StatusCode, chunkSw.ElapsedMilliseconds,
                    puCost.HasValue ? puCost.Value.ToString("0.###", CultureInfo.InvariantCulture) : "n/a");

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new SentinelHubUnauthorizedException("Received 401 Unauthorized from Statistical API");
                }

                if ((int)response.StatusCode == 429)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta?.TotalSeconds;
                    throw new HttpRequestException($"Sentinel Hub Statistical API rate limit reached (HTTP 429). Retry after {retryAfter ?? 15} seconds.", null, HttpStatusCode.TooManyRequests);
                }

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = await response.Content.ReadAsStringAsync(cancellationToken);
                    throw new SentinelHubStatisticalException(
                        $"Sentinel Hub Statistical API (FurnaceHeat-{boxRole}) failed on chunk {chunkIndex}/{totalChunks} with HTTP {response.StatusCode}: {errorDetails}");
                }

                var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
                return ParseDailyFurnaceHeatBoxResponse(responseJson, minValidRatio);
            }
        }

        public static Dictionary<string, (int UsableDates, double MeanHotPixels, double MeanValidRatio)> ParseDailyFurnaceHeatBoxResponse(
            string json,
            double minValidPixelRatio = 0.50)
        {
            var dailyByMonth = new Dictionary<string, List<(double HotCount, double ValidRatio)>>(StringComparer.OrdinalIgnoreCase);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataArray) || dataArray.ValueKind != JsonValueKind.Array)
            {
                return new Dictionary<string, (int, double, double)>();
            }

            foreach (var item in dataArray.EnumerateArray())
            {
                if (!item.TryGetProperty("interval", out var intervalProp) ||
                    !intervalProp.TryGetProperty("from", out var fromP) ||
                    !DateTime.TryParse(fromP.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var fromUtc))
                {
                    continue;
                }

                string monthKey = fromUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture);

                if (!item.TryGetProperty("outputs", out var outputsProp) || outputsProp.ValueKind != JsonValueKind.Object)
                    continue;

                int sampleCount = 0;
                int noDataCount = 0;
                if (outputsProp.TryGetProperty("output_b12", out var b12Out) &&
                    b12Out.TryGetProperty("bands", out var b12Bands) &&
                    TryGetFirstBand(b12Bands, out var b12Band) &&
                    b12Band.TryGetProperty("stats", out var b12Stats))
                {
                    sampleCount = b12Stats.TryGetProperty("sampleCount", out var sc) && sc.TryGetInt32(out var scv) ? scv : 0;
                    noDataCount = b12Stats.TryGetProperty("noDataCount", out var nd) && nd.TryGetInt32(out var ndv) ? ndv : 0;
                }

                int validPixels = Math.Max(0, sampleCount - noDataCount);
                if (sampleCount <= 0 || validPixels <= 0) continue;

                double validRatio = (double)validPixels / sampleCount;
                if (validRatio < minValidPixelRatio) continue;

                double hotCount = 0;
                if (outputsProp.TryGetProperty("output_hot", out var hotOut) &&
                    hotOut.TryGetProperty("bands", out var hotBands) &&
                    TryGetFirstBand(hotBands, out var hotBand) &&
                    hotBand.TryGetProperty("stats", out var hotStats) &&
                    hotStats.TryGetProperty("mean", out var meanProp) &&
                    meanProp.ValueKind == JsonValueKind.Number)
                {
                    double meanVal = meanProp.GetDouble();
                    if (!double.IsNaN(meanVal) && !double.IsInfinity(meanVal))
                    {
                        hotCount = Math.Max(0, meanVal * validPixels);
                    }
                }

                if (!dailyByMonth.TryGetValue(monthKey, out var list))
                {
                    list = new List<(double, double)>();
                    dailyByMonth[monthKey] = list;
                }
                list.Add((hotCount, validRatio));
            }

            var result = new Dictionary<string, (int UsableDates, double MeanHotPixels, double MeanValidRatio)>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in dailyByMonth)
            {
                result[kvp.Key] = (
                    UsableDates: kvp.Value.Count,
                    MeanHotPixels: Math.Round(kvp.Value.Average(x => x.HotCount), 2),
                    MeanValidRatio: Math.Round(kvp.Value.Average(x => x.ValidRatio), 4)
                );
            }
            return result;
        }

        private static List<FurnaceHeatDataPoint> CombinePlantAndControlMonths(
            DateTime chunkFrom,
            DateTime chunkTo,
            Dictionary<string, (int UsableDates, double MeanHotPixels, double MeanValidRatio)> plantByMonth,
            Dictionary<string, (int UsableDates, double MeanHotPixels, double MeanValidRatio)> controlByMonth)
        {
            var points = new List<FurnaceHeatDataPoint>();
            var cur = new DateTime(chunkFrom.Year, chunkFrom.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            while (cur < chunkTo)
            {
                var monthKey = cur.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var monthEnd = cur.AddMonths(1);

                bool hasPlant = plantByMonth.TryGetValue(monthKey, out var p);
                bool hasControl = controlByMonth.TryGetValue(monthKey, out var c);

                int plantUsable = hasPlant ? p.UsableDates : 0;
                double plantMean = hasPlant ? p.MeanHotPixels : 0.0;
                double validRatio = hasPlant ? p.MeanValidRatio : 0.0;
                int ctrlUsable = hasControl ? c.UsableDates : 0;
                double? ctrlMean = hasControl ? c.MeanHotPixels : null;

                var (hasValid, isUnreliable, reason, status) = EvaluateFurnaceHeatMonthRule(plantUsable, plantMean, ctrlMean);

                points.Add(new FurnaceHeatDataPoint(
                    Month: monthKey,
                    MonthLabel: cur.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromUtc: cur,
                    ToUtc: monthEnd,
                    HotPixelCount: (int)Math.Round(plantMean),
                    ValidPixelRatio: validRatio,
                    HasValidData: hasValid,
                    SceneMedianB12: null,
                    MeanHotPixelB12: null,
                    Status: status,
                    UsableDateCount: plantUsable,
                    PlantMeanHotPixels: plantMean,
                    ControlMeanHotPixels: ctrlMean,
                    ControlUsableDateCount: ctrlUsable,
                    IsUnreliable: isUnreliable,
                    UnreliableReason: reason));

                cur = monthEnd;
            }
            return points;
        }

        /// <summary>
        /// Month rules:
        /// - 0 usable dates = "No data"
        /// - exactly 1 usable date, or control mean count >= plant mean count = "Not reliable"
        /// - otherwise valid.
        /// </summary>
        public static (bool HasValidData, bool IsUnreliable, string? UnreliableReason, string Status) EvaluateFurnaceHeatMonthRule(
            int usableDateCount,
            double plantMeanHotPixels,
            double? controlMeanHotPixels)
        {
            if (usableDateCount <= 0)
            {
                return (false, false, null, "No data (clouds)");
            }

            if (usableDateCount == 1)
            {
                const string msg = "Reading not reliable: only 1 usable cloud-free date in this month";
                return (false, true, msg, "Not reliable (1 usable date)");
            }

            if (controlMeanHotPixels.HasValue && controlMeanHotPixels.Value >= plantMeanHotPixels)
            {
                const string msg = "Reading not reliable: background area shows as many or more hot pixels than the plant (e.g. dry soil in spring)";
                return (false, true, msg, "Not reliable (background >= plant)");
            }

            return (true, false, null, $"Valid ({usableDateCount} usable dates, avg {plantMeanHotPixels:0.0} hot px)");
        }

        public static List<FurnaceHeatDataPoint> ParseFurnaceHeatResponse(
            string json,
            double b12Threshold = 0.50,
            double medianMultiplier = 1.5,
            double minValidPixelRatio = 0.50)
        {
            var results = new List<FurnaceHeatDataPoint>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataArray) || dataArray.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (var item in dataArray.EnumerateArray())
            {
                if (!item.TryGetProperty("interval", out var intervalProp) ||
                    !intervalProp.TryGetProperty("from", out var fromP) ||
                    !DateTime.TryParse(fromP.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var fromUtc))
                {
                    continue;
                }

                var monthStart = new DateTime(fromUtc.Year, fromUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                var monthEnd = monthStart.AddMonths(1);

                int sampleCount = 0;
                int noDataCount = 0;
                double? medianB12 = null;
                int rawHotCountAboveFloor = 0;
                double? rawHotMeanAboveFloor = null;
                var bins = new List<(double LowEdge, double HighEdge, int Count)>();

                if (item.TryGetProperty("outputs", out var outputsProp) && outputsProp.ValueKind == JsonValueKind.Object)
                {
                    if (outputsProp.TryGetProperty("output_b12", out var b12Out) &&
                        b12Out.TryGetProperty("bands", out var b12Bands) &&
                        TryGetFirstBand(b12Bands, out var b12Band))
                    {
                        if (b12Band.TryGetProperty("stats", out var statsProp))
                        {
                            sampleCount = statsProp.TryGetProperty("sampleCount", out var sc) && sc.TryGetInt32(out var scv) ? scv : 0;
                            noDataCount = statsProp.TryGetProperty("noDataCount", out var nd) && nd.TryGetInt32(out var ndv) ? ndv : 0;
                            if (statsProp.TryGetProperty("percentiles", out var percProp) &&
                                percProp.ValueKind == JsonValueKind.Object &&
                                (percProp.TryGetProperty("50.0", out var p50) || percProp.TryGetProperty("50", out p50)) &&
                                p50.ValueKind == JsonValueKind.Number)
                            {
                                double med = p50.GetDouble();
                                if (!double.IsNaN(med) && !double.IsInfinity(med))
                                {
                                    medianB12 = med;
                                }
                            }
                        }

                        if (b12Band.TryGetProperty("histogram", out var histProp) &&
                            histProp.TryGetProperty("bins", out var binsProp) &&
                            binsProp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var b in binsProp.EnumerateArray())
                            {
                                double lo = b.TryGetProperty("lowEdge", out var lp) && lp.ValueKind == JsonValueKind.Number ? lp.GetDouble() : 0;
                                double hi = b.TryGetProperty("highEdge", out var hp) && hp.ValueKind == JsonValueKind.Number ? hp.GetDouble() : lo;
                                int cnt = b.TryGetProperty("count", out var cp) && cp.TryGetInt32(out var cv) ? cv : 0;
                                if (cnt > 0) bins.Add((lo, hi, cnt));
                            }
                        }
                    }

                    if (outputsProp.TryGetProperty("output_hot", out var hotOut) &&
                        hotOut.TryGetProperty("bands", out var hotBands) &&
                        TryGetFirstBand(hotBands, out var hotBand) &&
                        hotBand.TryGetProperty("stats", out var hotStats))
                    {
                        int hSc = hotStats.TryGetProperty("sampleCount", out var sc) && sc.TryGetInt32(out var scv) ? scv : 0;
                        int hNd = hotStats.TryGetProperty("noDataCount", out var nd) && nd.TryGetInt32(out var ndv) ? ndv : 0;
                        rawHotCountAboveFloor = Math.Max(0, hSc - hNd);
                        if (rawHotCountAboveFloor > 0 &&
                            hotStats.TryGetProperty("mean", out var mp) &&
                            mp.ValueKind == JsonValueKind.Number)
                        {
                            double m = mp.GetDouble();
                            if (!double.IsNaN(m) && !double.IsInfinity(m))
                            {
                                rawHotMeanAboveFloor = m;
                            }
                        }
                    }
                }

                int validPixels = Math.Max(0, sampleCount - noDataCount);
                double validRatio = sampleCount > 0 ? Math.Round((double)validPixels / sampleCount, 4) : 0.0;
                bool hasValidData = sampleCount > 0 && validRatio >= minValidPixelRatio && medianB12.HasValue;

                int hotPixelCount = 0;
                double? meanHotB12 = null;

                if (hasValidData && medianB12.HasValue)
                {
                    double medianFloor = medianMultiplier * medianB12.Value;
                    if (medianFloor <= b12Threshold && (rawHotCountAboveFloor > 0 || bins.Count == 0))
                    {
                        hotPixelCount = rawHotCountAboveFloor;
                        meanHotB12 = rawHotMeanAboveFloor.HasValue ? Math.Round(rawHotMeanAboveFloor.Value, 4) : null;
                    }
                    else
                    {
                        double cutoff = Math.Max(b12Threshold, medianFloor);
                        double weightedSum = 0;
                        foreach (var (lo, hi, cnt) in bins)
                        {
                            double mid = (lo + hi) / 2.0;
                            if (lo >= cutoff || (hi > cutoff && mid > cutoff))
                            {
                                hotPixelCount += cnt;
                                weightedSum += cnt * mid;
                            }
                        }
                        meanHotB12 = hotPixelCount > 0 ? Math.Round(weightedSum / hotPixelCount, 4) : null;
                    }
                }

                string status = hasValidData
                    ? $"Valid ({hotPixelCount} hot px, {Math.Round(validRatio * 100.0, 1)}% valid)"
                    : (sampleCount == 0
                        ? "No data (no scenes)"
                        : $"No data ({Math.Round(validRatio * 100.0, 1)}% valid px < {Math.Round(minValidPixelRatio * 100.0)}%)");

                results.Add(new FurnaceHeatDataPoint(
                    Month: monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    MonthLabel: monthStart.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromUtc: monthStart,
                    ToUtc: monthEnd,
                    HotPixelCount: hotPixelCount,
                    ValidPixelRatio: validRatio,
                    HasValidData: hasValidData,
                    SceneMedianB12: medianB12.HasValue ? Math.Round(medianB12.Value, 4) : null,
                    MeanHotPixelB12: meanHotB12,
                    Status: status));
            }

            return results;
        }

        private static bool TryGetFirstBand(JsonElement bandsProp, out JsonElement bandObj)
        {
            bandObj = default;
            if (bandsProp.ValueKind != JsonValueKind.Object) return false;
            using var e = bandsProp.EnumerateObject();
            if (!e.MoveNext()) return false;
            bandObj = e.Current.Value;
            return true;
        }

        /// <summary>
        /// Pure calculation helper enforcing:
        /// - SCL-valid pixel ratio >= minValidPixelRatio (default 0.50), else invalid ("No data")
        /// - Hot pixel = B12 > b12Threshold (default 0.50) AND B12 > medianMultiplier * sceneMedian (default 1.5x).
        /// </summary>
        public static (int HotPixelCount, double? MeanHotPixelB12, double? SceneMedianB12, double ValidPixelRatio, bool HasValidData) EvaluateHotPixelsFromSamples(
            IReadOnlyList<double> validB12Samples,
            int totalPixels,
            double b12Threshold = 0.50,
            double medianMultiplier = 1.5,
            double minValidPixelRatio = 0.50)
        {
            if (totalPixels <= 0 || validB12Samples == null || validB12Samples.Count == 0)
            {
                return (0, null, null, 0.0, false);
            }

            double validRatio = Math.Round((double)validB12Samples.Count / totalPixels, 4);
            var sorted = validB12Samples.OrderBy(v => v).ToList();
            int mid = sorted.Count / 2;
            double median = sorted.Count % 2 == 1
                ? sorted[mid]
                : (sorted[mid - 1] + sorted[mid]) / 2.0;

            if (validRatio < minValidPixelRatio)
            {
                return (0, null, Math.Round(median, 4), validRatio, false);
            }

            double cutoff = Math.Max(b12Threshold, medianMultiplier * median);
            var hotPixels = sorted.Where(v => v > cutoff).ToList();
            double? meanHot = hotPixels.Count > 0 ? Math.Round(hotPixels.Average(), 4) : null;

            return (hotPixels.Count, meanHot, Math.Round(median, 4), validRatio, true);
        }

        /// <summary>
        /// Splits a UTC date window into fixed-month chunks (12 months per call).
        /// </summary>
        private static List<(DateTime From, DateTime To, int Index)> BuildMonthlyChunks(DateTime fromUtc, DateTime toUtc, int chunkSizeMonths)
        {
            var chunks = new List<(DateTime From, DateTime To, int Index)>();
            var currentFrom = new DateTime(fromUtc.Year, fromUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            int chunkIdx = 1;

            while (currentFrom < toUtc)
            {
                var nextTo = currentFrom.AddMonths(chunkSizeMonths);
                if (nextTo >= toUtc)
                {
                    chunks.Add((currentFrom, toUtc, chunkIdx));
                    break;
                }
                chunks.Add((currentFrom, nextTo, chunkIdx));
                currentFrom = nextTo;
                chunkIdx++;
            }

            return chunks;
        }

        private async Task<HttpResponseMessage> SendStatisticalWithRetryAsync(
            Func<HttpRequestMessage> requestFactory,
            string operationLabel,
            CancellationToken cancellationToken)
        {
            const int maxRetries = 3;
            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                using var req = requestFactory();
                try
                {
                    var response = await _httpClient.SendAsync(req, cancellationToken);
                    int code = (int)response.StatusCode;
                    bool isTransient = code == 429 || code >= 500;
                    if (!isTransient || attempt == maxRetries)
                    {
                        return response;
                    }

                    TimeSpan delay = code == 429 && response.Headers.RetryAfter?.Delta is TimeSpan ra && ra > TimeSpan.Zero
                        ? TimeSpan.FromSeconds(Math.Min(30.0, ra.TotalSeconds))
                        : TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));

                    _logger.LogWarning("[SentinelHub-Retry] {Operation} returned HTTP {StatusCode}; retrying in {DelaySec:0.0}s (attempt {Attempt}/{MaxRetries})",
                        operationLabel, code, delay.TotalSeconds, attempt + 1, maxRetries);
                    response.Dispose();
                    await Task.Delay(delay, cancellationToken);
                }
                catch (HttpRequestException ex) when (attempt < maxRetries && !cancellationToken.IsCancellationRequested)
                {
                    var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                    _logger.LogWarning(ex, "[SentinelHub-Retry] {Operation} encountered transient error; retrying in {DelaySec:0.0}s (attempt {Attempt}/{MaxRetries})",
                        operationLabel, delay.TotalSeconds, attempt + 1, maxRetries);
                    await Task.Delay(delay, cancellationToken);
                }
            }

            throw new SentinelHubStatisticalException($"{operationLabel} exhausted retry attempts.");
        }

        private async Task<T> ExecuteWithTokenRetryAsync<T>(Func<string, Task<T>> action, CancellationToken cancellationToken)
        {
            var token = await GetAccessTokenAsync(forceRefresh: false, cancellationToken);
            try
            {
                return await action(token);
            }
            catch (SentinelHubUnauthorizedException ex)
            {
                _logger.LogWarning(ex, "[SentinelHub-Auth] Token was rejected with 401 Unauthorized. Evicting token from cache and retrying once.");
                _memoryCache.Remove(TokenCacheKey);

                var freshToken = await GetAccessTokenAsync(forceRefresh: true, cancellationToken);
                return await action(freshToken);
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // DEV-ONLY: furnace-heat feasibility investigation
        // Remove this region + FeasibilityModels.cs + DevFurnaceFeasibilityController.cs
        // to roll back cleanly.
        // ════════════════════════════════════════════════════════════════════

        public async Task<FeasibilityResult> RunFurnaceFeasibilityAsync(
            double[] plantBox,
            double[] controlBox,
            string outputFolder,
            CancellationToken cancellationToken = default)
        {
            if (plantBox == null || plantBox.Length != 4)
                throw new ArgumentException("plantBox must be [minLon, minLat, maxLon, maxLat].", nameof(plantBox));
            if (controlBox == null || controlBox.Length != 4)
                throw new ArgumentException("controlBox must be [minLon, minLat, maxLon, maxLat].", nameof(controlBox));

            var totalSw = Stopwatch.StartNew();
            int callCount = 0;

            var toUtc = DateTime.UtcNow.Date;
            var fromUtc = toUtc.AddMonths(-12);

            var baseUrl = !string.IsNullOrWhiteSpace(_settings.BaseUrl)
                ? _settings.BaseUrl.TrimEnd('/')
                : "https://sh.dataspace.copernicus.eu";
            var statisticsEndpoint = $"{baseUrl}/api/v1/statistics";
            var processEndpoint = $"{baseUrl}/api/v1/process";

            return await ExecuteWithTokenRetryAsync(async token =>
            {
                // Step 2 & 3 (Pass 1): 12-month P1D Statistics API for both boxes in parallel
                var plantTask = FetchFeasibilityStatsAsync(statisticsEndpoint, token, plantBox, fromUtc, toUtc, "plant", cancellationToken);
                var controlTask = FetchFeasibilityStatsAsync(statisticsEndpoint, token, controlBox, fromUtc, toUtc, "control", cancellationToken);
                await Task.WhenAll(plantTask, controlTask);
                Interlocked.Add(ref callCount, 2);

                var plantRows = plantTask.Result;
                var controlRows = controlTask.Result;

                // Step 3 (Pass 2): Second pass per usable date (validRatio >= 50%) using 1.5 x scene median as threshold
                await PopulateHotAbove1p5MedianAsync(statisticsEndpoint, token, plantBox, plantRows, () => Interlocked.Increment(ref callCount), cancellationToken);
                await PopulateHotAbove1p5MedianAsync(statisticsEndpoint, token, controlBox, controlRows, () => Interlocked.Increment(ref callCount), cancellationToken);

                var allRows = new List<FeasibilityDayRow>(plantRows.Count + controlRows.Count);
                allRows.AddRange(plantRows);
                allRows.AddRange(controlRows);
                allRows.Sort((a, b) =>
                {
                    int d = string.Compare(a.Date, b.Date, StringComparison.Ordinal);
                    return d != 0 ? d : string.Compare(a.Box, b.Box, StringComparison.Ordinal);
                });

                var monthlySummary = BuildFeasibilityMonthSummaries(plantRows, controlRows);

                // Step 4: 3 clearest plant dates (highest valid-pixel ratio) -> false-colour PNGs (B12, B11, B8A) for both boxes
                var top3PlantDates = plantRows
                    .Where(r => r.ValidPixelRatio >= 0.50)
                    .OrderByDescending(r => r.ValidPixelRatio)
                    .Take(3)
                    .Select(r => r.Date)
                    .ToList();

                System.IO.Directory.CreateDirectory(outputFolder);
                var images = new List<FeasibilityImageRecord>();

                foreach (var dateStr in top3PlantDates)
                {
                    var plantImg = await FetchFeasibilityImageAsync(processEndpoint, token, plantBox, dateStr, "plant", outputFolder, cancellationToken);
                    images.Add(plantImg);
                    Interlocked.Increment(ref callCount);

                    var controlImg = await FetchFeasibilityImageAsync(processEndpoint, token, controlBox, dateStr, "control", outputFolder, cancellationToken);
                    images.Add(controlImg);
                    Interlocked.Increment(ref callCount);
                }

                // Step 5: Save CSV
                var csvName = $"feasibility_{fromUtc:yyyyMMdd}_{toUtc:yyyyMMdd}.csv";
                var csvPath = System.IO.Path.Combine(outputFolder, csvName);
                WriteFeasibilityCsv(csvPath, allRows);

                // Step 6: Verdict & Short Report
                var (verdict, verdictExpl, shortReport) = BuildFeasibilityVerdict(plantRows, controlRows, monthlySummary, fromUtc, toUtc);

                totalSw.Stop();

                return new FeasibilityResult
                {
                    PlantBox = plantBox,
                    PlantBoxReasoning = "Tight box [85.992, 20.968, 86.022, 21.002] (~3.1 x 3.8 km) in the right-centre of [85.955, 20.965, 86.025, 21.025] around plant centroid (~20.9704N, 86.0152E) isolating furnaces/sinter/coke ovens.",
                    ControlBox = controlBox,
                    ControlBoxReasoning = "Same-size box [86.145, 20.900, 86.175, 20.934] (~17 km ESE) over rural agricultural land, non-industrial and free of major water bodies.",
                    FromDate = fromUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ToDate = toUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Rows = allRows,
                    MonthlySummary = monthlySummary,
                    Images = images,
                    Verdict = verdict,
                    VerdictExplanation = verdictExpl,
                    ShortReport = shortReport,
                    CopernicusCallCount = callCount,
                    TotalElapsedSeconds = Math.Round(totalSw.Elapsed.TotalSeconds, 2),
                    CsvFileName = csvName
                };
            }, cancellationToken);
        }

        private static readonly string FeasibilityPass1Evalscript = @"//VERSION=3
function setup() {
  return {
    input: [{
      bands: [""B12"", ""B11"", ""SCL"", ""dataMask""]
    }],
    output: [
      { id: ""b12"",   bands: 1, sampleType: ""FLOAT32"" },
      { id: ""b11"",   bands: 1, sampleType: ""FLOAT32"" },
      { id: ""hot03"", bands: 1, sampleType: ""FLOAT32"" },
      { id: ""hot04"", bands: 1, sampleType: ""FLOAT32"" },
      { id: ""hot05"", bands: 1, sampleType: ""FLOAT32"" },
      { id: ""dataMask"", bands: 1 }
    ]
  };
}
function evaluatePixel(s) {
  const scl = s.SCL;
  const bad = s.dataMask === 0 || scl === 0 || scl === 1 || scl === 2 ||
              scl === 3 || scl === 6 || scl === 8 || scl === 9 ||
              scl === 10 || scl === 11;
  if (bad) {
    return { b12: [NaN], b11: [NaN], hot03: [NaN], hot04: [NaN], hot05: [NaN], dataMask: [0] };
  }
  return {
    b12:   [s.B12],
    b11:   [s.B11],
    hot03: [s.B12 > 0.30 ? 1 : 0],
    hot04: [s.B12 > 0.40 ? 1 : 0],
    hot05: [s.B12 > 0.50 ? 1 : 0],
    dataMask: [1]
  };
}";

        private static string BuildFeasibilityMedianPassEvalscript(double threshold)
        {
            var threshStr = threshold.ToString("0.######", CultureInfo.InvariantCulture);
            return $@"//VERSION=3
function setup() {{
  return {{
    input: [{{
      bands: [""B12"", ""SCL"", ""dataMask""]
    }}],
    output: [
      {{ id: ""hot_med"", bands: 1, sampleType: ""FLOAT32"" }},
      {{ id: ""dataMask"", bands: 1 }}
    ]
  }};
}}
function evaluatePixel(s) {{
  const scl = s.SCL;
  const bad = s.dataMask === 0 || scl === 0 || scl === 1 || scl === 2 ||
              scl === 3 || scl === 6 || scl === 8 || scl === 9 ||
              scl === 10 || scl === 11;
  if (bad) {{
    return {{ hot_med: [NaN], dataMask: [0] }};
  }}
  return {{
    hot_med: [s.B12 > {threshStr} ? 1 : 0],
    dataMask: [1]
  }};
}}";
        }

        private static readonly string FeasibilityRgbEvalscript = @"//VERSION=3
function setup() {
  return {
    input: [{ bands: [""B12"", ""B11"", ""B8A"", ""dataMask""] }],
    output: { bands: 3, sampleType: ""UINT8"" }
  };
}
function evaluatePixel(s) {
  if (s.dataMask === 0) return [0, 0, 0];
  const gain = 2.5;
  const gamma = 0.5;
  const r = Math.min(255, Math.round(Math.pow(Math.max(0, s.B12 * gain), gamma) * 255));
  const g = Math.min(255, Math.round(Math.pow(Math.max(0, s.B11 * gain), gamma) * 255));
  const b = Math.min(255, Math.round(Math.pow(Math.max(0, s.B8A * gain), gamma) * 255));
  return [r, g, b];
}";

        private async Task<List<FeasibilityDayRow>> FetchFeasibilityStatsAsync(
            string statisticsEndpoint,
            string token,
            double[] bbox,
            DateTime fromUtc,
            DateTime toUtc,
            string boxLabel,
            CancellationToken cancellationToken)
        {
            var fromIso = fromUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var toIso = toUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            var requestBody = new
            {
                input = new
                {
                    bounds = new
                    {
                        bbox = bbox,
                        properties = new { crs = "http://www.opengis.net/def/crs/OGC/1.3/CRS84" }
                    },
                    data = new object[]
                    {
                        new
                        {
                            type = "sentinel-2-l2a",
                            dataFilter = new { mosaickingOrder = "leastCC" }
                        }
                    }
                },
                aggregation = new
                {
                    timeRange = new { from = fromIso, to = toIso },
                    aggregationInterval = new { of = "P1D" },
                    resx = 0.0002,
                    resy = 0.0002,
                    evalscript = FeasibilityPass1Evalscript
                },
                calculations = new
                {
                    b12 = new
                    {
                        statistics = new
                        {
                            @default = new
                            {
                                percentiles = new { k = new[] { 50.0, 90.0, 99.0 } }
                            }
                        }
                    },
                    b11 = new
                    {
                        statistics = new
                        {
                            @default = new
                            {
                                percentiles = new { k = new[] { 50.0, 90.0, 99.0 } }
                            }
                        }
                    }
                }
            };

            var payload = JsonSerializer.Serialize(requestBody);
            HttpRequestMessage CreateReq()
            {
                var req = new HttpRequestMessage(HttpMethod.Post, statisticsEndpoint)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Clear();
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return req;
            }

            _logger.LogInformation("[Feasibility-Stats] Fetching {Box} box {From} -> {To}", boxLabel, fromIso, toIso);
            using var response = await SendStatisticalWithRetryAsync(CreateReq, $"Feasibility-{boxLabel}", cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new SentinelHubUnauthorizedException("Received 401 Unauthorized from Statistical API");

            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new SentinelHubStatisticalException($"Feasibility stats for {boxLabel} failed HTTP {response.StatusCode}: {err}");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseFeasibilityStats(json, boxLabel);
        }

        private async Task PopulateHotAbove1p5MedianAsync(
            string statisticsEndpoint,
            string token,
            double[] bbox,
            List<FeasibilityDayRow> rows,
            Action incrementCallCount,
            CancellationToken cancellationToken)
        {
            var usableRows = rows.Where(r => r.ValidPixelRatio >= 0.50 && r.B12P50.HasValue && r.B12P50.Value > 0).ToList();
            if (usableRows.Count == 0) return;

            using var gate = new SemaphoreSlim(1, 1);
            var tasks = usableRows.Select(async row =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    await Task.Delay(250, cancellationToken);
                    var fromDt = DateTime.ParseExact(row.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
                    var fromIso = fromDt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                    var toIso = fromDt.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                    double dynamicThresh = 1.5 * row.B12P50!.Value;

                    var requestBody = new
                    {
                        input = new
                        {
                            bounds = new
                            {
                                bbox = bbox,
                                properties = new { crs = "http://www.opengis.net/def/crs/OGC/1.3/CRS84" }
                            },
                            data = new object[]
                            {
                                new
                                {
                                    type = "sentinel-2-l2a",
                                    dataFilter = new { mosaickingOrder = "leastCC" }
                                }
                            }
                        },
                        aggregation = new
                        {
                            timeRange = new { from = fromIso, to = toIso },
                            aggregationInterval = new { of = "P1D" },
                            resx = 0.0002,
                            resy = 0.0002,
                            evalscript = BuildFeasibilityMedianPassEvalscript(dynamicThresh)
                        }
                    };

                    var payload = JsonSerializer.Serialize(requestBody);
                    HttpRequestMessage CreateReq()
                    {
                        var req = new HttpRequestMessage(HttpMethod.Post, statisticsEndpoint)
                        {
                            Content = new StringContent(payload, Encoding.UTF8, "application/json")
                        };
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        req.Headers.Accept.Clear();
                        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        return req;
                    }

                    using var response = await SendStatisticalWithRetryAsync(CreateReq, $"Feasibility-Med15-{row.Box}-{row.Date}", cancellationToken);
                    incrementCallCount();

                    if (response.IsSuccessStatusCode)
                    {
                        var json = await response.Content.ReadAsStringAsync(cancellationToken);
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in dataArr.EnumerateArray())
                            {
                                if (item.TryGetProperty("outputs", out var outputs))
                                {
                                    row.HotAbove1p5Median = ComputeHotCount(outputs, "hot_med", row.TotalValidPixels);
                                    break;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks);
        }

        private static List<FeasibilityDayRow> ParseFeasibilityStats(string json, string boxLabel)
        {
            var rows = new List<FeasibilityDayRow>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataArray) || dataArray.ValueKind != JsonValueKind.Array)
                return rows;

            foreach (var item in dataArray.EnumerateArray())
            {
                if (!item.TryGetProperty("interval", out var iv) ||
                    !iv.TryGetProperty("from", out var fromP) ||
                    !DateTime.TryParse(fromP.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var fromDt))
                    continue;

                string dateStr = fromDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!item.TryGetProperty("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Object)
                    continue;

                int sampleCount = 0, noDataCount = 0;
                double? b12Mean = null, b12Max = null, b12P50 = null, b12P90 = null, b12P99 = null;

                if (outputs.TryGetProperty("b12", out var b12Out) &&
                    b12Out.TryGetProperty("bands", out var b12Bands) &&
                    TryGetFirstBand(b12Bands, out var b12Band) &&
                    b12Band.TryGetProperty("stats", out var b12Stats))
                {
                    sampleCount = GetInt(b12Stats, "sampleCount");
                    noDataCount = GetInt(b12Stats, "noDataCount");
                    b12Mean = GetDouble(b12Stats, "mean");
                    b12Max = GetDouble(b12Stats, "max");
                    if (b12Stats.TryGetProperty("percentiles", out var percs) && percs.ValueKind == JsonValueKind.Object)
                    {
                        b12P50 = GetDouble(percs, "50.0") ?? GetDouble(percs, "50");
                        b12P90 = GetDouble(percs, "90.0") ?? GetDouble(percs, "90");
                        b12P99 = GetDouble(percs, "99.0") ?? GetDouble(percs, "99");
                    }
                }

                int validPixels = Math.Max(0, sampleCount - noDataCount);
                double validRatio = sampleCount > 0 ? Math.Round((double)validPixels / sampleCount, 4) : 0.0;

                double? b11Mean = null, b11Max = null, b11P50 = null, b11P90 = null, b11P99 = null;
                if (outputs.TryGetProperty("b11", out var b11Out) &&
                    b11Out.TryGetProperty("bands", out var b11Bands) &&
                    TryGetFirstBand(b11Bands, out var b11Band) &&
                    b11Band.TryGetProperty("stats", out var b11Stats))
                {
                    b11Mean = GetDouble(b11Stats, "mean");
                    b11Max = GetDouble(b11Stats, "max");
                    if (b11Stats.TryGetProperty("percentiles", out var percs) && percs.ValueKind == JsonValueKind.Object)
                    {
                        b11P50 = GetDouble(percs, "50.0") ?? GetDouble(percs, "50");
                        b11P90 = GetDouble(percs, "90.0") ?? GetDouble(percs, "90");
                        b11P99 = GetDouble(percs, "99.0") ?? GetDouble(percs, "99");
                    }
                }

                bool isUsable = validRatio >= 0.50;
                int hot03 = isUsable ? ComputeHotCount(outputs, "hot03", validPixels) : 0;
                int hot04 = isUsable ? ComputeHotCount(outputs, "hot04", validPixels) : 0;
                int hot05 = isUsable ? ComputeHotCount(outputs, "hot05", validPixels) : 0;

                rows.Add(new FeasibilityDayRow
                {
                    Date = dateStr,
                    Box = boxLabel,
                    SampleCount = sampleCount,
                    NoDataCount = noDataCount,
                    TotalValidPixels = validPixels,
                    ValidPixelRatio = validRatio,
                    B12Mean = Round4(b12Mean),
                    B12Max = Round4(b12Max),
                    B12P50 = Round4(b12P50),
                    B12P90 = Round4(b12P90),
                    B12P99 = Round4(b12P99),
                    B11Mean = Round4(b11Mean),
                    B11Max = Round4(b11Max),
                    B11P50 = Round4(b11P50),
                    B11P90 = Round4(b11P90),
                    B11P99 = Round4(b11P99),
                    HotAbove03 = hot03,
                    HotAbove04 = hot04,
                    HotAbove05 = hot05,
                    HotAbove1p5Median = 0
                });
            }

            return rows;

            static double? Round4(double? v) => v.HasValue ? Math.Round(v.Value, 4) : null;
        }

        private static int ComputeHotCount(JsonElement outputs, string outputName, int validPixels)
        {
            if (validPixels <= 0) return 0;
            if (!outputs.TryGetProperty(outputName, out var hotOut) ||
                !hotOut.TryGetProperty("bands", out var bands) ||
                !TryGetFirstBand(bands, out var band) ||
                !band.TryGetProperty("stats", out var stats))
                return 0;

            var mean = GetDouble(stats, "mean");
            if (!mean.HasValue || double.IsNaN(mean.Value)) return 0;
            return (int)Math.Round(mean.Value * validPixels);
        }

        private static int GetInt(JsonElement el, string key) =>
            el.TryGetProperty(key, out var p) && p.TryGetInt32(out var v) ? v : 0;

        private static double? GetDouble(JsonElement el, string key)
        {
            if (!el.TryGetProperty(key, out var p) || p.ValueKind != JsonValueKind.Number) return null;
            double v = p.GetDouble();
            return double.IsNaN(v) || double.IsInfinity(v) ? null : v;
        }

        private async Task<FeasibilityImageRecord> FetchFeasibilityImageAsync(
            string processEndpoint,
            string token,
            double[] bbox,
            string dateStr,
            string boxLabel,
            string outputFolder,
            CancellationToken cancellationToken)
        {
            var fromDt = DateTime.ParseExact(dateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
            var fromIso = fromDt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var toIso = fromDt.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            var fileName = $"feasibility_{boxLabel}_{dateStr}.png";
            var filePath = System.IO.Path.Combine(outputFolder, fileName);

            var requestBody = new
            {
                input = new
                {
                    bounds = new
                    {
                        bbox = bbox,
                        properties = new { crs = "http://www.opengis.net/def/crs/OGC/1.3/CRS84" }
                    },
                    data = new object[]
                    {
                        new
                        {
                            type = "sentinel-2-l2a",
                            dataFilter = new
                            {
                                timeRange = new { from = fromIso, to = toIso },
                                maxCloudCoverage = 100
                            }
                        }
                    }
                },
                output = new
                {
                    width = 512,
                    height = 512,
                    responses = new object[]
                    {
                        new
                        {
                            identifier = "default",
                            format = new { type = "image/png" }
                        }
                    }
                },
                evalscript = FeasibilityRgbEvalscript
            };

            try
            {
                var payload = JsonSerializer.Serialize(requestBody);
                using var req = new HttpRequestMessage(HttpMethod.Post, processEndpoint)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Clear();
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/png"));

                using var response = await _httpClient.SendAsync(req, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    var err = await response.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogWarning("[Feasibility-Image] {Box} {Date} HTTP {Code}: {Err}", boxLabel, dateStr, (int)response.StatusCode, err);
                    return new FeasibilityImageRecord { Date = dateStr, Box = boxLabel, FileName = fileName, Saved = false, Error = $"HTTP {(int)response.StatusCode}" };
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                await System.IO.File.WriteAllBytesAsync(filePath, bytes, cancellationToken);
                return new FeasibilityImageRecord { Date = dateStr, Box = boxLabel, FileName = fileName, Saved = true };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Feasibility-Image] Failed {Box} {Date}", boxLabel, dateStr);
                return new FeasibilityImageRecord { Date = dateStr, Box = boxLabel, FileName = fileName, Saved = false, Error = ex.Message };
            }
        }

        private static List<FeasibilityMonthSummary> BuildFeasibilityMonthSummaries(
            List<FeasibilityDayRow> plantRows,
            List<FeasibilityDayRow> controlRows)
        {
            var summaries = new List<FeasibilityMonthSummary>();
            var plantByMonth = plantRows.GroupBy(r => r.Date.Substring(0, 7)).ToDictionary(g => g.Key, g => g.ToList());
            var controlByMonth = controlRows.GroupBy(r => r.Date.Substring(0, 7)).ToDictionary(g => g.Key, g => g.ToList());

            foreach (var month in plantByMonth.Keys.Union(controlByMonth.Keys).OrderBy(m => m))
            {
                var pUsable = (plantByMonth.TryGetValue(month, out var pr) ? pr : new List<FeasibilityDayRow>())
                    .Where(r => r.ValidPixelRatio >= 0.50).ToList();
                var cUsable = (controlByMonth.TryGetValue(month, out var cr) ? cr : new List<FeasibilityDayRow>())
                    .Where(r => r.ValidPixelRatio >= 0.50).ToList();

                double? pAvg03 = pUsable.Count > 0 ? Math.Round(pUsable.Average(r => r.HotAbove03), 1) : null;
                double? cAvg03 = cUsable.Count > 0 ? Math.Round(cUsable.Average(r => r.HotAbove03), 1) : null;
                double? pAvgMed = pUsable.Count > 0 ? Math.Round(pUsable.Average(r => r.HotAbove1p5Median), 1) : null;
                double? cAvgMed = cUsable.Count > 0 ? Math.Round(cUsable.Average(r => r.HotAbove1p5Median), 1) : null;

                summaries.Add(new FeasibilityMonthSummary
                {
                    Month = month,
                    UsableDatesPlant = pUsable.Count,
                    UsableDatesControl = cUsable.Count,
                    PlantAvgHot03 = pAvg03,
                    ControlAvgHot03 = cAvg03,
                    PlantAvgHot1p5Median = pAvgMed,
                    ControlAvgHot1p5Median = cAvgMed,
                    PlantAboveControl = pAvg03.HasValue && cAvg03.HasValue && pAvg03.Value > cAvg03.Value
                });
            }

            return summaries;
        }

        private static (string verdict, string explanation, string report) BuildFeasibilityVerdict(
            List<FeasibilityDayRow> plantRows,
            List<FeasibilityDayRow> controlRows,
            List<FeasibilityMonthSummary> monthlySummary,
            DateTime fromUtc,
            DateTime toUtc)
        {
            int monthsWithGe2UsableDates = monthlySummary.Count(m => m.UsableDatesPlant >= 2);
            var usablePlantDates = plantRows.Where(r => r.ValidPixelRatio >= 0.50).ToList();
            var usableControlDates = controlRows.Where(r => r.ValidPixelRatio >= 0.50).ToList();

            int matchedDates = 0;
            int plantAboveCount = 0;
            foreach (var pRow in usablePlantDates)
            {
                var cRow = usableControlDates.FirstOrDefault(c => c.Date == pRow.Date);
                if (cRow == null) continue;
                matchedDates++;
                if (pRow.HotAbove03 > cRow.HotAbove03) plantAboveCount++;
            }

            bool criterion1 = monthsWithGe2UsableDates >= 8;
            bool criterion2 = matchedDates > 0 && (double)plantAboveCount / matchedDates > 0.5;

            string verdict, explanation;
            if (criterion1 && criterion2)
            {
                verdict = "usable";
                explanation = $"Plant box has >=2 usable dates in {monthsWithGe2UsableDates}/12 months (>=8 required) AND plant hot pixels exceed control on {plantAboveCount}/{matchedDates} matched dates (>50% required).";
            }
            else if (criterion1 || criterion2)
            {
                verdict = "weak";
                explanation = criterion1
                    ? $"Coverage is adequate ({monthsWithGe2UsableDates}/12 months >=2 usable dates), but plant hot pixels exceed control on only {plantAboveCount}/{matchedDates} matched dates."
                    : $"Plant hot pixels exceed control on {plantAboveCount}/{matchedDates} matched dates, but coverage is insufficient ({monthsWithGe2UsableDates}/12 months have >=2 usable dates; need >=8).";
            }
            else
            {
                verdict = "not usable";
                explanation = $"Coverage: {monthsWithGe2UsableDates}/12 months have >=2 usable dates (need >=8). Plant > control: {plantAboveCount}/{matchedDates} matched dates (need >50%).";
            }

            // Month-to-month stability note
            var monthlyAvgs = monthlySummary
                .Where(m => m.PlantAvgHot03.HasValue)
                .Select(m => m.PlantAvgHot03!.Value)
                .ToList();
            int zeroMonths = monthlyAvgs.Count(v => v == 0);
            string stabilityNote = monthlyAvgs.Count < 2
                ? "Insufficient usable months to assess month-to-month stability."
                : $"Usable months: {monthlyAvgs.Count}, min/max monthly avg hot03 = {monthlyAvgs.Min():0.0}/{monthlyAvgs.Max():0.0}, zero-count months = {zeroMonths}.";

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"=== Furnace-Heat Feasibility Report ({fromUtc:yyyy-MM-dd} -> {toUtc:yyyy-MM-dd}) ===");
            foreach (var m in monthlySummary)
            {
                sb.AppendLine($"  {m.Month}: plant={m.UsableDatesPlant} usable (avg hot03={m.PlantAvgHot03?.ToString("0.0") ?? "n/a"}, 1.5xMed={m.PlantAvgHot1p5Median?.ToString("0.0") ?? "n/a"}), control={m.UsableDatesControl} usable (avg hot03={m.ControlAvgHot03?.ToString("0.0") ?? "n/a"})");
            }
            sb.AppendLine($"Months >=2 usable dates: {monthsWithGe2UsableDates}/12");
            sb.AppendLine($"Plant > control on matched dates: {plantAboveCount}/{matchedDates}");
            sb.AppendLine($"Month-to-month stability: {stabilityNote}");
            sb.AppendLine($"VERDICT: {verdict.ToUpperInvariant()} — {explanation}");

            return (verdict, explanation, sb.ToString());
        }

        private static void WriteFeasibilityCsv(string path, List<FeasibilityDayRow> rows)
        {
            var lines = new List<string>
            {
                "Date,Box,ValidPixelRatio,B12Mean,B12Max,B12P50,B12P90,B12P99,B11Mean,B11Max,HotAbove03,HotAbove04,HotAbove05,HotAbove1p5Median,TotalValidPixels"
            };
            foreach (var r in rows)
            {
                lines.Add(string.Join(",",
                    r.Date,
                    r.Box,
                    r.ValidPixelRatio.ToString("0.0000", CultureInfo.InvariantCulture),
                    Fmt(r.B12Mean), Fmt(r.B12Max), Fmt(r.B12P50), Fmt(r.B12P90), Fmt(r.B12P99),
                    Fmt(r.B11Mean), Fmt(r.B11Max),
                    r.HotAbove03, r.HotAbove04, r.HotAbove05, r.HotAbove1p5Median,
                    r.TotalValidPixels));
            }
            System.IO.File.WriteAllLines(path, lines, Encoding.UTF8);

            static string Fmt(double? v) => v.HasValue
                ? v.Value.ToString("0.0000", CultureInfo.InvariantCulture)
                : string.Empty;
        }
    }
}
