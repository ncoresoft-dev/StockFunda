using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using StockLens_Infrastructure.ExternalServices.Mapbox;
using StockLens_Infrastructure.ExternalServices.ShipFinder;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_BusinessLayer.Services
{
    public class SatelliteDataService : ISatelliteDataService
    {
        private readonly ISentinelHubClient _sentinelHubClient;
        private readonly ISatelliteDetectionService _satelliteDetectionService;
        private readonly IMapboxStaticMapService? _mapboxService;
        private readonly IShipFinderClient? _shipFinderClient;
        private readonly IPortVesselSnapshotRepository? _portSnapshotRepository;
        private readonly ISatelliteEmissionRepository? _emissionRepository;
        private readonly ISatelliteSyncManager? _syncManager;
        private readonly SentinelHubSettings _settings;
        private readonly MapboxSettings _mapboxSettings;
        private readonly RoboflowSettings _roboflowSettings;
        private readonly IMemoryCache _memoryCache;
        private readonly ILogger<SatelliteDataService> _logger;

        private static readonly TimeSpan ImageCacheDuration = TimeSpan.FromHours(1);
        private static readonly TimeSpan OverlayCacheDuration = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan DetectionCacheDuration = TimeSpan.FromHours(24);
        private static readonly TimeSpan PortTrafficCacheDuration = TimeSpan.FromMinutes(5);
        private const int OverlayTotalWindowMonths = 24;
        private const int OverlayDisplayMonths = 12;

        [ActivatorUtilitiesConstructor]
        public SatelliteDataService(
            ISentinelHubClient sentinelHubClient,
            ISatelliteDetectionService satelliteDetectionService,
            IMapboxStaticMapService mapboxService,
            IShipFinderClient? shipFinderClient,
            IPortVesselSnapshotRepository? portSnapshotRepository,
            ISatelliteEmissionRepository? emissionRepository,
            ISatelliteSyncManager? syncManager,
            IOptions<SentinelHubSettings> settings,
            IOptions<MapboxSettings> mapboxSettings,
            IOptions<RoboflowSettings> roboflowSettings,
            IMemoryCache memoryCache,
            ILogger<SatelliteDataService> logger)
        {
            _sentinelHubClient = sentinelHubClient;
            _satelliteDetectionService = satelliteDetectionService;
            _mapboxService = mapboxService;
            _shipFinderClient = shipFinderClient;
            _portSnapshotRepository = portSnapshotRepository;
            _emissionRepository = emissionRepository;
            _syncManager = syncManager;
            _settings = settings.Value;
            _mapboxSettings = mapboxSettings.Value;
            _roboflowSettings = roboflowSettings.Value;
            _memoryCache = memoryCache;
            _logger = logger;
        }

        public SatelliteDataService(
            ISentinelHubClient sentinelHubClient,
            ISatelliteDetectionService satelliteDetectionService,
            IMapboxStaticMapService mapboxService,
            ISatelliteEmissionRepository? emissionRepository,
            ISatelliteSyncManager? syncManager,
            IOptions<SentinelHubSettings> settings,
            IOptions<MapboxSettings> mapboxSettings,
            IOptions<RoboflowSettings> roboflowSettings,
            IMemoryCache memoryCache,
            ILogger<SatelliteDataService> logger)
            : this(sentinelHubClient, satelliteDetectionService, mapboxService, null, null, emissionRepository, syncManager, settings, mapboxSettings, roboflowSettings, memoryCache, logger)
        {
        }

        public SatelliteDataService(
            ISentinelHubClient sentinelHubClient,
            ISatelliteDetectionService satelliteDetectionService,
            IMapboxStaticMapService mapboxService,
            ISatelliteEmissionRepository? emissionRepository,
            IOptions<SentinelHubSettings> settings,
            IOptions<MapboxSettings> mapboxSettings,
            IOptions<RoboflowSettings> roboflowSettings,
            IMemoryCache memoryCache,
            ILogger<SatelliteDataService> logger)
            : this(sentinelHubClient, satelliteDetectionService, mapboxService, emissionRepository, null, settings, mapboxSettings, roboflowSettings, memoryCache, logger)
        {
        }

        public SatelliteDataService(
            ISentinelHubClient sentinelHubClient,
            ISatelliteDetectionService satelliteDetectionService,
            IMapboxStaticMapService mapboxService,
            IOptions<SentinelHubSettings> settings,
            IOptions<MapboxSettings> mapboxSettings,
            IMemoryCache memoryCache,
            ILogger<SatelliteDataService> logger)
            : this(sentinelHubClient, satelliteDetectionService, mapboxService, null, null, settings, mapboxSettings, Options.Create(new RoboflowSettings()), memoryCache, logger)
        {
        }

        public Task<IReadOnlyList<IndustrialSiteDto>> GetConfiguredSitesAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<IndustrialSiteDto> sites = GetSitesInternal()
                .Select(MapSiteToDto)
                .ToList();
            return Task.FromResult(sites);
        }

        #region Persistent Satellite Image Disk Storage

        private string GetStorageDirectory()
        {
            var baseDir = AppContext.BaseDirectory;
            var storageDir = Path.Combine(baseDir, "SatelliteStorage");
            if (!Directory.Exists(storageDir))
            {
                Directory.CreateDirectory(storageDir);
            }
            return storageDir;
        }

        private void PersistImageToDisk(string storageKey, byte[] imageBytes, string contentType, string? fromDate, string? toDate, int width, int height)
        {
            try
            {
                var dir = GetStorageDirectory();
                var imgPath = Path.Combine(dir, $"{storageKey}.raw");
                var metaPath = Path.Combine(dir, $"{storageKey}.meta.json");

                File.WriteAllBytes(imgPath, imageBytes);

                var meta = new
                {
                    SiteId = storageKey,
                    ContentType = contentType,
                    FromDate = fromDate,
                    ToDate = toDate,
                    Width = width,
                    Height = height,
                    SavedAtUtc = DateTime.UtcNow
                };

                File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteStorage] Failed to persist satellite image to disk for {Key}: {Message}", storageKey, ex.Message);
            }
        }

        private bool TryLoadImageFromDisk(
            string storageKey,
            out byte[]? imageBytes,
            out string? contentType,
            out string? fromDate,
            out string? toDate,
            out int width,
            out int height)
        {
            imageBytes = null;
            contentType = null;
            fromDate = null;
            toDate = null;
            width = 512;
            height = 512;

            try
            {
                var dir = GetStorageDirectory();
                var imgPath = Path.Combine(dir, $"{storageKey}.raw");
                var metaPath = Path.Combine(dir, $"{storageKey}.meta.json");

                if (!File.Exists(imgPath))
                {
                    var altPaths = new[]
                    {
                        Path.Combine(Directory.GetCurrentDirectory(), "SatelliteStorage", $"{storageKey}.raw"),
                        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "StockLens_API", "SatelliteStorage", $"{storageKey}.raw"),
                        Path.Combine(AppContext.BaseDirectory, "..", "StockLens_API", "SatelliteStorage", $"{storageKey}.raw")
                    };

                    foreach (var alt in altPaths)
                    {
                        if (File.Exists(alt))
                        {
                            imgPath = alt;
                            var altMeta = Path.ChangeExtension(alt, ".meta.json");
                            if (File.Exists(altMeta)) metaPath = altMeta;
                            break;
                        }
                    }
                }

                if (!File.Exists(imgPath))
                {
                    return false;
                }

                imageBytes = File.ReadAllBytes(imgPath);
                contentType = "image/png";

                if (File.Exists(metaPath))
                {
                    var json = File.ReadAllText(metaPath);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("ContentType", out var ctProp)) contentType = ctProp.GetString() ?? "image/png";
                    if (root.TryGetProperty("FromDate", out var fdProp)) fromDate = fdProp.GetString();
                    if (root.TryGetProperty("ToDate", out var tdProp)) toDate = tdProp.GetString();
                    if (root.TryGetProperty("Width", out var wProp)) width = wProp.GetInt32();
                    if (root.TryGetProperty("Height", out var hProp)) height = hProp.GetInt32();
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteStorage] Error reading stored image for {Key}: {Message}", storageKey, ex.Message);
                return false;
            }
        }

        #endregion

        public async Task<SatelliteImageDto> GetRecentSatelliteImageAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var cacheKey = $"sat_img_{site.Id}";

            if (!refresh && _memoryCache.TryGetValue(cacheKey, out SatelliteImageDto? cachedDto) && cachedDto != null)
            {
                return cachedDto;
            }

            var mapboxKey = $"{site.Id}_mapbox";

            if (!refresh && TryLoadImageFromDisk(mapboxKey, out var mbDiskBytes, out var mbDiskContentType, out _, out _, out var mbDiskW, out var mbDiskH) && mbDiskBytes != null)
            {
                var storedBase64 = Convert.ToBase64String(mbDiskBytes);
                var storedDataUrl = $"data:{mbDiskContentType ?? "image/jpeg"};base64,{storedBase64}";

                var diskResult = new SatelliteImageDto
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    ImageDataUrl = storedDataUrl,
                    ContentType = mbDiskContentType ?? "image/jpeg",
                    SensorType = "Mapbox Aerial (High-Res 0.5m)",
                    AcquiredFrom = "High-Res Optical Basemap",
                    AcquiredTo = "Cloud-Free Aerial Composite",
                    CloudCoverage = 0,
                    BoundingBox = site.BoundingBox,
                    Width = mbDiskW > 0 ? mbDiskW : 1024,
                    Height = mbDiskH > 0 ? mbDiskH : 1024,
                    FetchedAtUtc = DateTime.UtcNow
                };

                _memoryCache.Set(cacheKey, diskResult, ImageCacheDuration);
                _memoryCache.Set($"sat_img_raw_{site.Id}", (mbDiskBytes, mbDiskContentType ?? "image/jpeg"), ImageCacheDuration);
                return diskResult;
            }

            if (_mapboxService != null && _mapboxService.IsConfigured)
            {
                try
                {
                    var (imgBytes, imgContentType, imgW, imgH) = await _mapboxService.GetStaticSatelliteImageAsync(site, cancellationToken);
                    PersistImageToDisk(mapboxKey, imgBytes, imgContentType, "High-Res Optical Basemap", "Cloud-Free Composite", imgW, imgH);

                    var dataUrl = $"data:{imgContentType};base64,{Convert.ToBase64String(imgBytes)}";
                    var mbResult = new SatelliteImageDto
                    {
                        SiteId = site.Id,
                        SiteName = site.Name,
                        ImageDataUrl = dataUrl,
                        ContentType = imgContentType,
                        SensorType = "Mapbox Aerial (High-Res 0.5m)",
                        AcquiredFrom = "High-Res Optical Basemap",
                        AcquiredTo = "Cloud-Free Aerial Composite",
                        CloudCoverage = 0,
                        BoundingBox = site.BoundingBox,
                        Width = imgW,
                        Height = imgH,
                        FetchedAtUtc = DateTime.UtcNow
                    };

                    _memoryCache.Set(cacheKey, mbResult, ImageCacheDuration);
                    _memoryCache.Set($"sat_img_raw_{site.Id}", (imgBytes, imgContentType), ImageCacheDuration);
                    return mbResult;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Mapbox] Failed to fetch Mapbox static map for {SiteId}: {Message}", site.Id, ex.Message);
                    if (TryLoadImageFromDisk(site.Id, out var fallbackBytes, out var fallbackType, out _, out _, out var fW, out var fH) && fallbackBytes != null)
                    {
                        return new SatelliteImageDto
                        {
                            SiteId = site.Id,
                            SiteName = site.Name,
                            ImageDataUrl = $"data:{fallbackType ?? "image/jpeg"};base64,{Convert.ToBase64String(fallbackBytes)}",
                            ContentType = fallbackType ?? "image/jpeg",
                            SensorType = "High-Res Satellite (Offline Reference)",
                            AcquiredFrom = "Disk Cache",
                            AcquiredTo = "Stored High-Res Raster",
                            CloudCoverage = 0,
                            BoundingBox = site.BoundingBox,
                            Width = fW,
                            Height = fH,
                            FetchedAtUtc = DateTime.UtcNow
                        };
                    }
                    throw;
                }
            }

            if (!refresh && TryLoadImageFromDisk(site.Id, out var diskBytes, out var diskContentType, out var diskFrom, out var diskTo, out var dW, out var dH) && diskBytes != null)
            {
                var diskResult = new SatelliteImageDto
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    ImageDataUrl = $"data:{diskContentType ?? "image/jpeg"};base64,{Convert.ToBase64String(diskBytes)}",
                    ContentType = diskContentType ?? "image/jpeg",
                    SensorType = "High-Res Satellite (Offline Reference)",
                    AcquiredFrom = diskFrom ?? "Offline Reference Basemap",
                    AcquiredTo = diskTo ?? "High-Res Optical",
                    CloudCoverage = 0,
                    BoundingBox = site.BoundingBox,
                    Width = dW > 0 ? dW : 1024,
                    Height = dH > 0 ? dH : 1024,
                    FetchedAtUtc = DateTime.UtcNow
                };

                _memoryCache.Set(cacheKey, diskResult, ImageCacheDuration);
                _memoryCache.Set($"sat_img_raw_{site.Id}", (diskBytes, diskContentType ?? "image/jpeg"), ImageCacheDuration);
                return diskResult;
            }

            throw new InvalidOperationException(
                "Mapbox AccessToken is not configured. Please set 'Mapbox:AccessToken' in appsettings.json to generate high-resolution satellite imagery.");
        }

        public async Task<(byte[] Bytes, string ContentType)> GetRawSatelliteImageAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var rawCacheKey = $"sat_img_raw_{site.Id}";

            if (!refresh && _memoryCache.TryGetValue(rawCacheKey, out (byte[] Bytes, string ContentType) cachedRaw) && cachedRaw.Bytes != null)
            {
                return cachedRaw;
            }

            var mapboxKey = $"{site.Id}_mapbox";

            if (!refresh && TryLoadImageFromDisk(mapboxKey, out var mbDiskBytes, out var mbDiskType, out _, out _, out _, out _) && mbDiskBytes != null)
            {
                var resolvedType = mbDiskType ?? "image/jpeg";
                _memoryCache.Set(rawCacheKey, (mbDiskBytes, resolvedType), ImageCacheDuration);
                return (mbDiskBytes, resolvedType);
            }

            if (_mapboxService != null && _mapboxService.IsConfigured)
            {
                try
                {
                    var (mbBytes, mbType, mbW, mbH) = await _mapboxService.GetStaticSatelliteImageAsync(site, cancellationToken);
                    PersistImageToDisk(mapboxKey, mbBytes, mbType, "High-Res Optical Basemap", "Cloud-Free Composite", mbW, mbH);
                    _memoryCache.Set(rawCacheKey, (mbBytes, mbType), ImageCacheDuration);
                    return (mbBytes, mbType);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Mapbox] Raw image fetch failed for {SiteId}: {Message}", site.Id, ex.Message);
                    if (TryLoadImageFromDisk(site.Id, out var fallbackBytes, out var fallbackType, out _, out _, out _, out _) && fallbackBytes != null)
                    {
                        return (fallbackBytes, fallbackType ?? "image/jpeg");
                    }
                    throw;
                }
            }

            if (!refresh && TryLoadImageFromDisk(site.Id, out var diskBytes, out var diskContentType, out _, out _, out _, out _) && diskBytes != null)
            {
                var resolvedType = diskContentType ?? "image/jpeg";
                _memoryCache.Set(rawCacheKey, (diskBytes, resolvedType), ImageCacheDuration);
                return (diskBytes, resolvedType);
            }

            throw new InvalidOperationException(
                "Mapbox AccessToken is not configured. Please set 'Mapbox:AccessToken' in appsettings.json to generate high-resolution satellite imagery.");
        }

        private static (DateTime WindowStart, DateTime EndExclusive, List<DateTime> Months24, List<DateTime> ThisYearMonths12) GetOverlayWindowBounds()
        {
            var now = DateTime.UtcNow;
            var startOfCurrentMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var windowStart = startOfCurrentMonth.AddMonths(-OverlayTotalWindowMonths);
            var months24 = Enumerable.Range(0, OverlayTotalWindowMonths)
                .Select(i => windowStart.AddMonths(i))
                .ToList();
            var thisYear12 = months24.Skip(OverlayDisplayMonths).ToList();
            return (windowStart, startOfCurrentMonth, months24, thisYear12);
        }

        private static string GetSiteSeriesKey(IndustrialSiteConfig site) => site.Id.Trim().ToLowerInvariant();
        private static string GetPrimaryControlSeriesKey(IndustrialSiteConfig site) => $"{site.Id.Trim().ToLowerInvariant()}__control";
        private static string GetFurnaceHeatSeriesKey(IndustrialSiteConfig site) => $"{site.Id.Trim().ToLowerInvariant()}__furnace_heat";
        private static string GetFurnaceHeatCacheKey(IndustrialSiteConfig site) => $"furnace_heat_overlay_{site.Id.Trim().ToLowerInvariant()}";

        public async Task<FurnaceHeatSeriesDto> GetMonthlyFurnaceHeatSeriesAsync(
            string? siteId = null,
            bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            double minValidRatio = site.GetEffectiveMinValidPixelRatio(_settings);
            double b12Threshold = site.GetEffectiveHotPixelB12Threshold(_settings);
            double medianMult = _settings.FurnaceHeatMedianMultiplier > 0 ? _settings.FurnaceHeatMedianMultiplier : 1.5;

            if (!site.HasFurnaceHeatSecondarySignal())
            {
                return new FurnaceHeatSeriesDto
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    CompanySymbol = site.CompanySymbol,
                    Sector = NormalizeSector(site.Sector),
                    SecondarySignal = "None",
                    PlantCoreBoundingBox = site.GetEffectivePlantCoreBoundingBox(),
                    HeatControlBoundingBox = site.GetEffectiveHeatControlBoundingBox(),
                    MinValidPixelRatio = minValidRatio,
                    B12Threshold = b12Threshold,
                    MedianMultiplier = medianMult,
                    SyncStatus = new SatelliteSyncStatusDto { SiteId = site.Id, State = "Ready", MonthsDone = 0, MonthsTotal = 0 },
                    ActivitySignal = new PlantActivitySignalDto
                    {
                        Level = "Unavailable",
                        Sector = NormalizeSector(site.Sector),
                        Label = "Secondary signal disabled for this site",
                        Summary = string.Empty,
                        BasedOnMonthsText = "Based on 0 months",
                        DataSource = "DatabaseCache"
                    }
                };
            }

            var cacheKey = GetFurnaceHeatCacheKey(site);
            if (!refresh && _memoryCache.TryGetValue(cacheKey, out FurnaceHeatSeriesDto? cachedDto) && cachedDto != null &&
                string.Equals(cachedDto.SiteId, site.Id, StringComparison.OrdinalIgnoreCase))
            {
                return cachedDto;
            }

            var (windowStart, endExclusive, months24, _) = GetOverlayWindowBounds();
            var heatKey = GetFurnaceHeatSeriesKey(site);

            var existingRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(heatKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var closedMonthKeys = existingRows
                .Where(r => r.IsMonthClosed)
                .Select(r => r.Month)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missingRanges = BuildMissingContiguousRanges(months24, m =>
                !refresh && closedMonthKeys.Contains(m.ToString("yyyy-MM", CultureInfo.InvariantCulture)));

            if (missingRanges.Count > 0 && _syncManager != null)
            {
                var syncStatus = await _syncManager.StartFurnaceHeatSyncAsync(site.Id, refresh, cancellationToken);
                return BuildFurnaceHeatOverlayDto(site, existingRows, minValidRatio, b12Threshold, medianMult, syncStatus);
            }

            if (missingRanges.Count > 0)
            {
                var sw = Stopwatch.StartNew();
                var metrics = new CopernicusSyncMetrics();
                using var telemetryScope = CopernicusTelemetryContext.BeginScope(metrics);
                var fetchedLists = await Task.WhenAll(missingRanges.Select(r =>
                    _sentinelHubClient.GetMonthlyFurnaceHeatForRangeAsync(site, r.From, r.To, cancellationToken)));

                var nowUtc = DateTime.UtcNow;
                var toUpsert = MapFurnaceHeatPointsToEntities(site, heatKey, fetchedLists.SelectMany(res => res.Points), windowStart, endExclusive, nowUtc);

                if (_emissionRepository != null && toUpsert.Count > 0)
                {
                    await _emissionRepository.UpsertMonthlyEmissionsAsync(toUpsert, cancellationToken);
                    existingRows = await _emissionRepository.GetBySiteRangeAsync(heatKey, windowStart, endExclusive, cancellationToken);
                }
                else
                {
                    var mergedByMonth = existingRows.ToDictionary(r => r.Month, StringComparer.OrdinalIgnoreCase);
                    foreach (var row in toUpsert) mergedByMonth[row.Month] = row;
                    existingRows = mergedByMonth.Values.OrderBy(r => r.FromDateUtc).ToList();
                }

                sw.Stop();
                _logger.LogInformation(
                    "[FurnaceHeat-Sync] Site={SiteId} | Calls={Calls} | ElapsedMs={ElapsedMs} | EstPU={PU}",
                    site.Id,
                    metrics.CallCount,
                    sw.ElapsedMilliseconds,
                    metrics.TotalEstimatedProcessingUnits?.ToString("0.###", CultureInfo.InvariantCulture) ?? "n/a");
            }

            var readyDto = BuildFurnaceHeatOverlayDto(site, existingRows, minValidRatio, b12Threshold, medianMult);
            _memoryCache.Set(cacheKey, readyDto, TimeSpan.FromMinutes(15));
            return readyDto;
        }

        public async Task<SatelliteSyncStatusDto> GetFurnaceHeatSyncStatusAsync(string siteId, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var (_, _, months24, _) = GetOverlayWindowBounds();
            var (windowStart, endExclusive, _, _) = GetOverlayWindowBounds();
            var heatKey = GetFurnaceHeatSeriesKey(site);

            var existingRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(heatKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var closedSet = existingRows
                .Where(r => r.IsMonthClosed)
                .Select(r => r.Month)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            int done = months24.Count(m => closedSet.Contains(m.ToString("yyyy-MM", CultureInfo.InvariantCulture)));
            int total = months24.Count;

            return new SatelliteSyncStatusDto
            {
                SiteId = site.Id,
                State = done >= total ? "Ready" : (done > 0 ? "Partial" : "Partial"),
                MonthsDone = done,
                MonthsTotal = total
            };
        }

        public async Task<SatelliteSyncStatusDto> SyncFurnaceHeatAsync(
            string siteId,
            bool forceRefresh = false,
            IProgress<SatelliteSyncProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            if (!site.HasFurnaceHeatSecondarySignal())
            {
                return new SatelliteSyncStatusDto { SiteId = site.Id, State = "Ready", MonthsDone = 0, MonthsTotal = 0 };
            }

            var (windowStart, endExclusive, months24, _) = GetOverlayWindowBounds();
            var heatKey = GetFurnaceHeatSeriesKey(site);

            var existingRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(heatKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var closedMonthKeys = existingRows
                .Where(r => r.IsMonthClosed)
                .Select(r => r.Month)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missingRanges = BuildMissingContiguousRanges(months24, m =>
                !forceRefresh && closedMonthKeys.Contains(m.ToString("yyyy-MM", CultureInfo.InvariantCulture)));

            int done = months24.Count - missingRanges.Sum(r =>
            {
                int m = 0;
                for (var d = r.From; d < r.To; d = d.AddMonths(1)) m++;
                return m;
            });
            progress?.Report(new SatelliteSyncProgress(site.Id, done, months24.Count, "Fetching Sentinel-2 SWIR"));

            var sw = Stopwatch.StartNew();
            var metrics = new CopernicusSyncMetrics();
            if (missingRanges.Count > 0)
            {
                using var telemetryScope = CopernicusTelemetryContext.BeginScope(metrics);
                var fetchedLists = await Task.WhenAll(missingRanges.Select(r =>
                    _sentinelHubClient.GetMonthlyFurnaceHeatForRangeAsync(site, r.From, r.To, cancellationToken)));

                var nowUtc = DateTime.UtcNow;
                var toUpsert = MapFurnaceHeatPointsToEntities(site, heatKey, fetchedLists.SelectMany(res => res.Points), windowStart, endExclusive, nowUtc);

                if (_emissionRepository != null && toUpsert.Count > 0)
                {
                    await _emissionRepository.UpsertMonthlyEmissionsAsync(toUpsert, cancellationToken);
                }

                _memoryCache.Remove(GetFurnaceHeatCacheKey(site));
            }

            sw.Stop();
            var finalStatus = await GetFurnaceHeatSyncStatusAsync(site.Id, cancellationToken);
            finalStatus.ElapsedMs = sw.ElapsedMilliseconds;
            finalStatus.CopernicusCalls = metrics.CallCount;
            finalStatus.EstimatedProcessingUnits = metrics.TotalEstimatedProcessingUnits;
            progress?.Report(new SatelliteSyncProgress(site.Id, finalStatus.MonthsDone, finalStatus.MonthsTotal, finalStatus.State));
            return finalStatus;
        }

        private static List<SatelliteMonthlyEmission> MapFurnaceHeatPointsToEntities(
            IndustrialSiteConfig site,
            string heatKey,
            IEnumerable<FurnaceHeatDataPoint> points,
            DateTime windowStart,
            DateTime endExclusive,
            DateTime nowUtc)
        {
            return points
                .Where(pt => pt.FromUtc >= windowStart && pt.FromUtc < endExclusive)
                .Select(pt => new SatelliteMonthlyEmission
                {
                    SiteId = heatKey,
                    CompanySymbol = site.CompanySymbol,
                    Month = pt.Month,
                    MonthLabel = pt.MonthLabel,
                    FromDateUtc = pt.FromUtc,
                    ToDateUtc = pt.ToUtc,
                    No2SampleCount = pt.UsableDateCount,
                    MeanNo2 = pt.PlantMeanHotPixels,
                    MeanSo2 = pt.ControlMeanHotPixels,
                    So2SampleCount = pt.ControlUsableDateCount,
                    Sentinel2SampleCount = pt.HotPixelCount,
                    BuiltUpPercent = pt.ValidPixelRatio,
                    HeatIntensity = pt.MeanHotPixelB12,
                    HasValidSentinel2 = pt.HasValidData,
                    No2Status = pt.Status,
                    IsMonthClosed = true,
                    FetchedAtUtc = nowUtc
                })
                .ToList();
        }

        public static FurnaceHeatSeriesDto BuildFurnaceHeatOverlayDto(
            IndustrialSiteConfig site,
            IReadOnlyList<SatelliteMonthlyEmission> heatRows,
            double minValidRatio,
            double b12Threshold,
            double medianMult,
            SatelliteSyncStatusDto? syncStatusOverride = null)
        {
            var (_, _, _, thisYearMonths12) = GetOverlayWindowBounds();
            var byMonth = heatRows
                .GroupBy(r => r.Month, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.FetchedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

            var overlayPoints = new List<MonthlyFurnaceHeatPointDto>(OverlayDisplayMonths);
            int pairedValidCount = 0;

            foreach (var thisMonth in thisYearMonths12)
            {
                var thisKey = thisMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var prevMonth = thisMonth.AddMonths(-12);
                var prevKey = prevMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);

                byMonth.TryGetValue(thisKey, out var currRow);
                byMonth.TryGetValue(prevKey, out var prevRow);

                var currEval = EvaluateStoredFurnaceHeatRow(currRow);
                var prevEval = EvaluateStoredFurnaceHeatRow(prevRow);

                bool bothValid = currEval.HasValidData && prevEval.HasValidData && currEval.PlantCount.HasValue && prevEval.PlantCount.HasValue;
                if (bothValid)
                {
                    pairedValidCount++;
                }

                double? diffPct = null;
                if (bothValid)
                {
                    if (prevEval.PlantCount!.Value > 0)
                    {
                        diffPct = Math.Round(((double)(currEval.PlantCount!.Value - prevEval.PlantCount.Value) / prevEval.PlantCount.Value) * 100.0, 1);
                    }
                    else if (currEval.PlantCount!.Value == 0)
                    {
                        diffPct = 0.0;
                    }
                }

                overlayPoints.Add(new MonthlyFurnaceHeatPointDto
                {
                    Month = thisKey,
                    MonthLabel = thisMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromDate = thisMonth,
                    ToDate = thisMonth.AddMonths(1),
                    HotPixelCount = currEval.PlantCount,
                    ControlHotPixelCount = currEval.ControlCount,
                    UsableDateCount = currEval.UsableDates,
                    ControlUsableDateCount = currEval.ControlUsableDates,
                    ValidPixelRatio = currEval.ValidRatio,
                    ValidPixelPercent = currEval.ValidRatio.HasValue ? Math.Round(currEval.ValidRatio.Value * 100.0, 1) : null,
                    MeanHotPixelB12 = currEval.HasValidData ? currRow?.HeatIntensity : null,
                    HasValidData = currEval.HasValidData,
                    IsMonsoonCloudGap = currEval.IsNoData,
                    IsUnreliable = currEval.IsUnreliable,
                    UnreliableReason = currEval.UnreliableReason,
                    Status = currEval.Status,

                    LastYearMonth = prevKey,
                    LastYearMonthLabel = prevMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    LastYearHotPixelCount = prevEval.PlantCount,
                    LastYearControlHotPixelCount = prevEval.ControlCount,
                    LastYearUsableDateCount = prevEval.UsableDates,
                    LastYearValidPixelRatio = prevEval.ValidRatio,
                    LastYearValidPixelPercent = prevEval.ValidRatio.HasValue ? Math.Round(prevEval.ValidRatio.Value * 100.0, 1) : null,
                    LastYearMeanHotPixelB12 = prevEval.HasValidData ? prevRow?.HeatIntensity : null,
                    LastYearHasValidData = prevEval.HasValidData,
                    LastYearIsUnreliable = prevEval.IsUnreliable,
                    DiffPercent = diffPct
                });
            }

            var signal = ComputeFurnaceHeatSummarySignal(site, overlayPoints);

            return new FurnaceHeatSeriesDto
            {
                SiteId = site.Id,
                SiteName = site.Name,
                CompanySymbol = site.CompanySymbol,
                Sector = NormalizeSector(site.Sector),
                SecondarySignal = "FurnaceHeat",
                PlantCoreBoundingBox = site.GetEffectivePlantCoreBoundingBox(),
                HeatControlBoundingBox = site.GetEffectiveHeatControlBoundingBox(),
                MinValidPixelRatio = minValidRatio,
                B12Threshold = b12Threshold,
                MedianMultiplier = medianMult,
                PairedValidMonths = pairedValidCount,
                TotalMonths = overlayPoints.Count,
                ValidMonths = overlayPoints.Count(p => p.HasValidData),
                SyncStatus = syncStatusOverride ?? new SatelliteSyncStatusDto
                {
                    SiteId = site.Id,
                    State = "Ready",
                    MonthsDone = OverlayTotalWindowMonths,
                    MonthsTotal = OverlayTotalWindowMonths
                },
                ActivitySignal = signal,
                Points = overlayPoints,
                FetchedAtUtc = DateTime.UtcNow
            };
        }

        private static (int? PlantCount, int? ControlCount, int UsableDates, int ControlUsableDates, double? ValidRatio, bool HasValidData, bool IsNoData, bool IsUnreliable, string? UnreliableReason, string Status)
            EvaluateStoredFurnaceHeatRow(SatelliteMonthlyEmission? row)
        {
            if (row == null)
            {
                return (null, null, 0, 0, null, false, true, false, null, "No data (clouds)");
            }

            // Support both new usable-date fields (No2SampleCount/MeanNo2/MeanSo2) and legacy Sentinel2SampleCount rows
            int usableDates = row.No2SampleCount > 0 ? row.No2SampleCount : (row.HasValidSentinel2 ? 2 : 0);
            double plantMean = row.MeanNo2 ?? row.Sentinel2SampleCount;
            double? ctrlMean = row.MeanSo2;
            int ctrlUsable = row.So2SampleCount;
            double? validRatio = row.BuiltUpPercent;

            if (usableDates <= 0)
            {
                return (null, null, 0, ctrlUsable, validRatio, false, true, false, null, "No data (clouds)");
            }

            var (hasValid, isUnreliable, reason, status) = SentinelHubClient.EvaluateFurnaceHeatMonthRule(usableDates, plantMean, ctrlMean);
            int? plantRounded = (int)Math.Round(plantMean);
            int? ctrlRounded = ctrlMean.HasValue ? (int)Math.Round(ctrlMean.Value) : null;

            return (plantRounded, ctrlRounded, usableDates, ctrlUsable, validRatio, hasValid, false, isUnreliable, reason, status);
        }

        private static PlantActivitySignalDto ComputeFurnaceHeatSummarySignal(
            IndustrialSiteConfig site,
            List<MonthlyFurnaceHeatPointDto> overlayPoints)
        {
            var sector = NormalizeSector(site.Sector);
            var pairedValid = overlayPoints
                .Where(p => p.HasValidData && p.LastYearHasValidData &&
                            p.HotPixelCount.HasValue && p.LastYearHotPixelCount.HasValue)
                .ToList();

            var lastThree = pairedValid.TakeLast(3).ToList();
            if (lastThree.Count < 2)
            {
                return new PlantActivitySignalDto
                {
                    Level = "InsufficientData",
                    Sector = sector,
                    Label = "Not enough reliable data to compare",
                    Summary = BuildFurnaceHeatPeriodBreakdown(overlayPoints),
                    BasedOnMonthsText = $"Based on {lastThree.Count} {(lastThree.Count == 1 ? "month" : "months")}",
                    ComparedMonthsCount = lastThree.Count,
                    DataSource = "DatabaseCache"
                };
            }

            double avgThis = Math.Round(lastThree.Average(p => (double)p.HotPixelCount!.Value), 2);
            double avgLast = Math.Round(lastThree.Average(p => (double)p.LastYearHotPixelCount!.Value), 2);
            double diffPct = avgLast > 0
                ? Math.Round(((avgThis - avgLast) / avgLast) * 100.0, 1)
                : (avgThis > 0 ? 100.0 : 0.0);

            string level;
            string label;
            if (Math.Abs(diffPct) <= 20.0)
            {
                level = "Similar";
                label = "Similar to last year";
            }
            else if (diffPct > 20.0)
            {
                level = "Higher";
                label = "Furnace hot spots higher than last year";
            }
            else
            {
                level = "Lower";
                label = "Lower than last year";
            }

            string breakdown = BuildFurnaceHeatPeriodBreakdown(overlayPoints);

            return new PlantActivitySignalDto
            {
                Level = level,
                Sector = sector,
                Label = label,
                Summary = breakdown,
                BasedOnMonthsText = $"Based on {lastThree.Count} months",
                ComparedMonthsCount = lastThree.Count,
                AvgThisYearMicromol = avgThis,
                AvgLastYearMicromol = avgLast,
                DiffPercent = diffPct,
                DataSource = "DatabaseCache"
            };
        }

        private static string BuildFurnaceHeatPeriodBreakdown(List<MonthlyFurnaceHeatPointDto> overlayPoints)
        {
            if (overlayPoints.Count == 0) return string.Empty;

            static string Classify(MonthlyFurnaceHeatPointDto p)
            {
                if (p.IsMonsoonCloudGap) return "no data";
                if (p.IsUnreliable) return "not reliable (dry soil)";
                if (!p.HasValidData || !p.LastYearHasValidData || !p.DiffPercent.HasValue) return "not comparable";
                double d = p.DiffPercent.Value;
                if (Math.Abs(d) <= 20.0) return "about the same";
                int rounded = (int)Math.Round(Math.Abs(d));
                return d > 0 ? $"about {rounded}% higher" : $"about {rounded}% lower";
            }

            var segments = new List<string>();
            int startIdx = 0;
            string currentCat = Classify(overlayPoints[0]);

            for (int i = 1; i <= overlayPoints.Count; i++)
            {
                string nextCat = i < overlayPoints.Count ? Classify(overlayPoints[i]) : string.Empty;
                if (i == overlayPoints.Count || nextCat != currentCat)
                {
                    if (currentCat != "not comparable")
                    {
                        string mStart = overlayPoints[startIdx].MonthLabel.Split(' ')[0];
                        string mEnd = overlayPoints[i - 1].MonthLabel.Split(' ')[0];
                        string span = startIdx == i - 1 ? mStart : $"{mStart}-{mEnd}";
                        segments.Add($"{span} {currentCat}");
                    }
                    if (i < overlayPoints.Count)
                    {
                        startIdx = i;
                        currentCat = nextCat;
                    }
                }
            }

            return string.Join("; ", segments);
        }

        public async Task<MonthlyNo2SeriesDto> GetMonthlyNo2SeriesAsync(
            string? siteId = null,
            int? months = null,
            bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var cacheKey = GetOverlayCacheKey(site.Id);

            if (!refresh && _memoryCache.TryGetValue(cacheKey, out MonthlyNo2SeriesDto? cached) && cached != null)
            {
                // Still check active sync state so client gets live progress if syncing
                if (cached.SyncStatus != null &&
                    !string.Equals(cached.SyncStatus.State, "Ready", StringComparison.OrdinalIgnoreCase) &&
                    _syncManager != null)
                {
                    var liveState = _syncManager.GetCachedSyncState(site.Id);
                    if (liveState != null && !string.Equals(liveState.State, "Syncing", StringComparison.OrdinalIgnoreCase))
                    {
                        _memoryCache.Remove(cacheKey);
                    }
                    else
                    {
                        if (liveState != null) cached.SyncStatus = liveState;
                        return cached;
                    }
                }
                else
                {
                    return cached;
                }
            }

            var (windowStart, endExclusive, months24, _) = GetOverlayWindowBounds();
            var siteKey = GetSiteSeriesKey(site);
            var primaryControl = site.GetPrimaryControlBoundingBox();
            bool hasControl = primaryControl != null;
            var controlKey = GetPrimaryControlSeriesKey(site);

            var siteRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(siteKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var controlRows = _emissionRepository != null && hasControl
                ? await _emissionRepository.GetBySiteRangeAsync(controlKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var syncStatus = ComputeSyncStatusFromRows(site, siteRows, controlRows, months24);

            // IMPORTANT: For a site with missing months (or explicit refresh), automatically start or join a background sync
            // and immediately return whatever DB rows exist + SyncStatus.
            bool needsSync = refresh || !string.Equals(syncStatus.State, "Ready", StringComparison.OrdinalIgnoreCase);
            if (needsSync && _syncManager != null)
            {
                var cachedManagerState = _syncManager.GetCachedSyncState(site.Id);
                if (cachedManagerState != null &&
                    string.Equals(cachedManagerState.State, "Syncing", StringComparison.OrdinalIgnoreCase))
                {
                    syncStatus = cachedManagerState;
                }
                else if (refresh || cachedManagerState == null ||
                         (cachedManagerState.LastError == null && cachedManagerState.CompletedAtUtc == null))
                {
                    syncStatus = await _syncManager.StartSyncAsync(site.Id, refresh, cancellationToken);
                }
                else
                {
                    // Preserve last error so frontend shows error + Retry button instead of tight loop
                    syncStatus.LastError = cachedManagerState.LastError;
                    syncStatus.ElapsedMs = cachedManagerState.ElapsedMs;
                    syncStatus.CopernicusCalls = cachedManagerState.CopernicusCalls;
                    syncStatus.EstimatedProcessingUnits = cachedManagerState.EstimatedProcessingUnits;
                }
            }

            var dto = BuildOverlaySeriesDto(site, siteRows, controlRows, hasControl, syncStatus);

            if (string.Equals(dto.SyncStatus?.State, "Ready", StringComparison.OrdinalIgnoreCase))
            {
                _memoryCache.Set(cacheKey, dto, OverlayCacheDuration);
            }

            return dto;
        }

        public async Task<SatelliteSyncStatusDto> GetSiteSyncStatusAsync(string siteId, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var (windowStart, endExclusive, months24, _) = GetOverlayWindowBounds();
            var siteKey = GetSiteSeriesKey(site);
            var hasControl = site.GetPrimaryControlBoundingBox() != null;
            var controlKey = GetPrimaryControlSeriesKey(site);

            var siteRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(siteKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var controlRows = _emissionRepository != null && hasControl
                ? await _emissionRepository.GetBySiteRangeAsync(controlKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            return ComputeSyncStatusFromRows(site, siteRows, controlRows, months24);
        }

        public async Task<SatelliteSyncStatusDto> SyncSiteAsync(
            string siteId,
            bool forceRefresh = false,
            IProgress<SatelliteSyncProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var sw = Stopwatch.StartNew();
            var metrics = new CopernicusSyncMetrics();
            using var telemetryScope = CopernicusTelemetryContext.BeginScope(metrics);

            var (windowStart, endExclusive, months24, _) = GetOverlayWindowBounds();
            var siteKey = GetSiteSeriesKey(site);
            var controlBbox = site.GetPrimaryControlBoundingBox();
            bool hasControl = controlBbox != null;
            var controlKey = GetPrimaryControlSeriesKey(site);

            var existingSiteRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(siteKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var existingControlRows = _emissionRepository != null && hasControl
                ? await _emissionRepository.GetBySiteRangeAsync(controlKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var existingSiteMonths = existingSiteRows
                .Where(r => r.IsMonthClosed)
                .Select(r => r.Month)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var existingControlMonths = existingControlRows
                .Where(r => r.IsMonthClosed)
                .Select(r => r.Month)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missingSiteRanges = BuildMissingContiguousRanges(months24, m =>
                !forceRefresh && existingSiteMonths.Contains(m.ToString("yyyy-MM", CultureInfo.InvariantCulture)));

            var missingControlRanges = hasControl
                ? BuildMissingContiguousRanges(months24, m =>
                    !forceRefresh && existingControlMonths.Contains(m.ToString("yyyy-MM", CultureInfo.InvariantCulture)))
                : new List<(DateTime From, DateTime To)>();

            int initialDone = ComputeDoneMonthCount(months24, existingSiteRows, existingControlRows, hasControl);
            progress?.Report(new SatelliteSyncProgress(site.Id, initialDone, OverlayTotalWindowMonths, "Fetching Sentinel-5P NO2"));

            var fetchTasks = new List<Task<IReadOnlyList<SatelliteMonthlyEmission>>>();

            foreach (var range in missingSiteRanges)
            {
                var siteConfig = new IndustrialSiteConfig
                {
                    Id = site.Id,
                    Name = site.Name,
                    CompanySymbol = site.CompanySymbol,
                    Sector = site.Sector,
                    BoundingBox = site.BoundingBox
                };

                fetchTasks.Add(FetchAndMapSeriesAsync(siteConfig, siteKey, site.CompanySymbol, range.From, range.To, cancellationToken));
            }

            if (hasControl && controlBbox != null)
            {
                foreach (var range in missingControlRanges)
                {
                    var ctrlConfig = new IndustrialSiteConfig
                    {
                        Id = controlKey,
                        Name = $"{site.Name} (Control)",
                        CompanySymbol = site.CompanySymbol,
                        Sector = site.Sector,
                        BoundingBox = controlBbox
                    };

                    fetchTasks.Add(FetchAndMapSeriesAsync(ctrlConfig, controlKey, site.CompanySymbol, range.From, range.To, cancellationToken));
                }
            }

            if (fetchTasks.Count > 0)
            {
                var allFetched = await Task.WhenAll(fetchTasks);
                var toUpsert = allFetched.SelectMany(x => x).ToList();
                if (_emissionRepository != null && toUpsert.Count > 0)
                {
                    await _emissionRepository.UpsertMonthlyEmissionsAsync(toUpsert, cancellationToken);
                }
            }

            _memoryCache.Remove(GetOverlayCacheKey(site.Id));

            var finalSiteRows = _emissionRepository != null
                ? await _emissionRepository.GetBySiteRangeAsync(siteKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            var finalControlRows = _emissionRepository != null && hasControl
                ? await _emissionRepository.GetBySiteRangeAsync(controlKey, windowStart, endExclusive, cancellationToken)
                : Array.Empty<SatelliteMonthlyEmission>();

            sw.Stop();

            var finalStatus = ComputeSyncStatusFromRows(site, finalSiteRows, finalControlRows, months24);
            finalStatus.ElapsedMs = sw.ElapsedMilliseconds;
            finalStatus.CopernicusCalls = metrics.CallCount;
            finalStatus.EstimatedProcessingUnits = metrics.TotalEstimatedProcessingUnits;

            progress?.Report(new SatelliteSyncProgress(site.Id, finalStatus.MonthsDone, finalStatus.MonthsTotal, finalStatus.State));

            _logger.LogInformation(
                "[SatelliteSync-Summary] Site={SiteId} | State={State} ({Done}/{Total} months) | Calls={Calls} | ElapsedMs={ElapsedMs} | EstPU={PU}",
                site.Id,
                finalStatus.State,
                finalStatus.MonthsDone,
                finalStatus.MonthsTotal,
                metrics.CallCount,
                sw.ElapsedMilliseconds,
                metrics.TotalEstimatedProcessingUnits?.ToString("0.###", CultureInfo.InvariantCulture) ?? "n/a");

            return finalStatus;
        }

        private async Task<IReadOnlyList<SatelliteMonthlyEmission>> FetchAndMapSeriesAsync(
            IndustrialSiteConfig seriesConfig,
            string seriesKey,
            string companySymbol,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken cancellationToken)
        {
            var res = await _sentinelHubClient.GetMonthlyGasStatisticsForRangeAsync(
                seriesConfig, "NO2", fromUtc, toUtc, cancellationToken);

            var nowUtc = DateTime.UtcNow;
            var entities = new List<SatelliteMonthlyEmission>(res.Points.Count);
            foreach (var pt in res.Points)
            {
                if (pt.FromUtc >= toUtc) continue;

                entities.Add(new SatelliteMonthlyEmission
                {
                    SiteId = seriesKey,
                    CompanySymbol = companySymbol,
                    Month = pt.Month,
                    MonthLabel = pt.MonthLabel,
                    FromDateUtc = pt.FromUtc,
                    ToDateUtc = pt.ToUtc,
                    MeanNo2 = pt.MeanNo2,
                    MeanNo2Micromol = pt.MeanNo2.HasValue ? Math.Round(pt.MeanNo2.Value * 1_000_000.0, 4) : null,
                    No2SampleCount = pt.SampleCount,
                    HasValidNo2 = pt.HasValidData,
                    No2Status = pt.Status,
                    IsMonthClosed = true,
                    FetchedAtUtc = nowUtc
                });
            }

            return entities;
        }

        public async Task<SatelliteSiteExportDto> ExportSiteDataAsync(string siteId, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var (windowStart, endExclusive, _, _) = GetOverlayWindowBounds();
            var siteKey = GetSiteSeriesKey(site);
            var controlKey = GetPrimaryControlSeriesKey(site);

            var rows = new List<SatelliteMonthlyEmission>();
            if (_emissionRepository != null)
            {
                rows.AddRange(await _emissionRepository.GetBySiteRangeAsync(siteKey, windowStart, endExclusive, cancellationToken));
                if (site.GetPrimaryControlBoundingBox() != null)
                {
                    rows.AddRange(await _emissionRepository.GetBySiteRangeAsync(controlKey, windowStart, endExclusive, cancellationToken));
                }
            }

            return new SatelliteSiteExportDto
            {
                SiteId = site.Id,
                CompanySymbol = site.CompanySymbol,
                ExportedAtUtc = DateTime.UtcNow,
                Rows = rows.Select(r => new SatelliteSiteExportRowDto
                {
                    SiteId = r.SiteId,
                    CompanySymbol = r.CompanySymbol,
                    Month = r.Month,
                    MonthLabel = r.MonthLabel,
                    FromDateUtc = r.FromDateUtc,
                    ToDateUtc = r.ToDateUtc,
                    MeanNo2 = r.MeanNo2,
                    MeanNo2Micromol = r.MeanNo2Micromol,
                    No2SampleCount = r.No2SampleCount,
                    HasValidNo2 = r.HasValidNo2,
                    No2Status = r.No2Status,
                    IsMonthClosed = r.IsMonthClosed,
                    FetchedAtUtc = r.FetchedAtUtc
                }).ToList()
            };
        }

        public async Task<int> ImportSiteDataAsync(SatelliteSiteExportDto payload, CancellationToken cancellationToken = default)
        {
            if (payload?.Rows == null || payload.Rows.Count == 0 || _emissionRepository == null)
            {
                return 0;
            }

            var entities = payload.Rows.Select(r => new SatelliteMonthlyEmission
            {
                SiteId = r.SiteId,
                CompanySymbol = r.CompanySymbol,
                Month = r.Month,
                MonthLabel = r.MonthLabel,
                FromDateUtc = r.FromDateUtc,
                ToDateUtc = r.ToDateUtc,
                MeanNo2 = r.MeanNo2,
                MeanNo2Micromol = r.MeanNo2Micromol,
                No2SampleCount = r.No2SampleCount,
                HasValidNo2 = r.HasValidNo2,
                No2Status = r.No2Status,
                IsMonthClosed = r.IsMonthClosed,
                FetchedAtUtc = r.FetchedAtUtc == default ? DateTime.UtcNow : r.FetchedAtUtc
            }).ToList();

            await _emissionRepository.UpsertMonthlyEmissionsAsync(entities, cancellationToken);
            if (!string.IsNullOrWhiteSpace(payload.SiteId))
            {
                _memoryCache.Remove(GetOverlayCacheKey(payload.SiteId));
            }
            return entities.Count;
        }

        private SatelliteSyncStatusDto ComputeSyncStatusFromRows(
            IndustrialSiteConfig site,
            IReadOnlyList<SatelliteMonthlyEmission> siteRows,
            IReadOnlyList<SatelliteMonthlyEmission> controlRows,
            List<DateTime> months24)
        {
            bool hasControl = site.GetPrimaryControlBoundingBox() != null;
            var expectedKeys = months24.Select(m => m.ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            int siteDone = siteRows.Count(r => r.IsMonthClosed && expectedKeys.Contains(r.Month));
            int ctrlDone = hasControl ? controlRows.Count(r => r.IsMonthClosed && expectedKeys.Contains(r.Month)) : OverlayTotalWindowMonths;
            int monthsDone = ComputeDoneMonthCount(months24, siteRows, controlRows, hasControl);
            bool ready = monthsDone >= OverlayTotalWindowMonths;

            var progressList = new List<SatelliteSeriesProgressDto>
            {
                new()
                {
                    SeriesKey = GetSiteSeriesKey(site),
                    Label = "Site NO2",
                    MonthsDone = Math.Min(OverlayTotalWindowMonths, siteDone),
                    MonthsTotal = OverlayTotalWindowMonths
                }
            };

            if (hasControl)
            {
                progressList.Add(new SatelliteSeriesProgressDto
                {
                    SeriesKey = GetPrimaryControlSeriesKey(site),
                    Label = "Control Box NO2",
                    MonthsDone = Math.Min(OverlayTotalWindowMonths, ctrlDone),
                    MonthsTotal = OverlayTotalWindowMonths
                });
            }

            return new SatelliteSyncStatusDto
            {
                SiteId = site.Id,
                State = ready ? "Ready" : "Partial",
                MonthsDone = monthsDone,
                MonthsTotal = OverlayTotalWindowMonths,
                SeriesProgress = progressList
            };
        }

        private static int ComputeDoneMonthCount(
            List<DateTime> months24,
            IReadOnlyList<SatelliteMonthlyEmission> siteRows,
            IReadOnlyList<SatelliteMonthlyEmission> controlRows,
            bool hasControl)
        {
            var siteMap = siteRows.Where(r => r.IsMonthClosed).Select(r => r.Month).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ctrlMap = controlRows.Where(r => r.IsMonthClosed).Select(r => r.Month).ToHashSet(StringComparer.OrdinalIgnoreCase);

            int done = 0;
            foreach (var m in months24)
            {
                var key = m.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                if (siteMap.Contains(key) && (!hasControl || ctrlMap.Contains(key)))
                {
                    done++;
                }
            }
            return done;
        }

        private static List<(DateTime From, DateTime To)> BuildMissingContiguousRanges(
            List<DateTime> months24,
            Func<DateTime, bool> isPresent)
        {
            var ranges = new List<(DateTime From, DateTime To)>();
            DateTime? spanStart = null;
            DateTime? prevMonth = null;

            foreach (var month in months24)
            {
                if (!isPresent(month))
                {
                    spanStart ??= month;
                    prevMonth = month;
                }
                else if (spanStart.HasValue && prevMonth.HasValue)
                {
                    ranges.Add((spanStart.Value, prevMonth.Value.AddMonths(1)));
                    spanStart = null;
                    prevMonth = null;
                }
            }

            if (spanStart.HasValue && prevMonth.HasValue)
            {
                ranges.Add((spanStart.Value, prevMonth.Value.AddMonths(1)));
            }

            return ranges;
        }

        private sealed record EvaluatedMonth(
            string Month,
            string MonthLabel,
            DateTime FromUtc,
            DateTime ToUtc,
            double? SiteNo2Micromol,
            double? ControlNo2Micromol,
            double? SiteSignalMicromol,
            int SiteValidDays,
            int ControlValidDays,
            bool HasValidData,
            bool IsUnreliable,
            string? UnreliableReason,
            string Status,
            bool IsMonthClosed,
            DateTime? FetchedAtUtc);

        private MonthlyNo2SeriesDto BuildOverlaySeriesDto(
            IndustrialSiteConfig site,
            IReadOnlyList<SatelliteMonthlyEmission> siteRows,
            IReadOnlyList<SatelliteMonthlyEmission> controlRows,
            bool hasControl,
            SatelliteSyncStatusDto syncStatus)
        {
            var (_, _, months24, thisYearMonths12) = GetOverlayWindowBounds();
            int minValidDays = _settings.MinValidDaysPerMonth > 0 ? _settings.MinValidDaysPerMonth : 8;

            var siteByMonth = siteRows
                .GroupBy(r => r.Month, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.FetchedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

            var controlByMonth = controlRows
                .GroupBy(r => r.Month, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.FetchedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

            // Compute 90th percentile of the control box across the entire 24-month window
            double? controlP90Micromol = null;
            if (hasControl)
            {
                var validControlReadings = months24
                    .Select(m => m.ToString("yyyy-MM", CultureInfo.InvariantCulture))
                    .Where(key => controlByMonth.TryGetValue(key, out var r) &&
                                  r.HasValidNo2 &&
                                  r.No2SampleCount >= minValidDays &&
                                  r.MeanNo2Micromol.HasValue)
                    .Select(key => controlByMonth[key].MeanNo2Micromol!.Value)
                    .OrderBy(v => v)
                    .ToList();

                if (validControlReadings.Count >= 4)
                {
                    controlP90Micromol = Math.Round(ComputePercentile(validControlReadings, 0.90), 4);
                }
            }

            // Evaluate all 24 months uniformly
            var evaluatedByMonth = new Dictionary<string, EvaluatedMonth>(StringComparer.OrdinalIgnoreCase);
            foreach (var mStart in months24)
            {
                var key = mStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var label = mStart.ToString("MMM yyyy", CultureInfo.InvariantCulture);
                var mEnd = mStart.AddMonths(1);

                siteByMonth.TryGetValue(key, out var sRow);
                controlByMonth.TryGetValue(key, out var cRow);

                bool siteValid = sRow != null && sRow.HasValidNo2 && sRow.No2SampleCount >= minValidDays && sRow.MeanNo2Micromol.HasValue;
                bool ctrlValid = !hasControl || (cRow != null && cRow.HasValidNo2 && cRow.No2SampleCount >= minValidDays && cRow.MeanNo2Micromol.HasValue);

                double? siteVal = siteValid ? Math.Round(sRow!.MeanNo2Micromol!.Value, 4) : null;
                double? ctrlVal = hasControl && ctrlValid ? Math.Round(cRow!.MeanNo2Micromol!.Value, 4) : null;

                bool hasValidData = siteValid && ctrlValid;
                double? signal = hasValidData
                    ? Math.Round(siteVal!.Value - (ctrlVal ?? 0.0), 4)
                    : null;

                bool isCtrlSpike = hasValidData && hasControl && controlP90Micromol.HasValue && ctrlVal!.Value > controlP90Micromol.Value;
                bool isNonPositiveSignal = hasValidData && signal!.Value <= 0.0;
                bool isUnreliable = isCtrlSpike || isNonPositiveSignal;

                string? unreliableReason = null;
                if (isCtrlSpike && isNonPositiveSignal)
                {
                    unreliableReason = "Control reading above 90th percentile and signal <= 0";
                }
                else if (isCtrlSpike)
                {
                    unreliableReason = "Control reading above 90th percentile (regional pollution/plume)";
                }
                else if (isNonPositiveSignal)
                {
                    unreliableReason = "Background-corrected signal is zero or negative";
                }

                int siteDays = sRow?.No2SampleCount ?? 0;
                int ctrlDays = cRow?.No2SampleCount ?? 0;
                int effectiveDays = hasControl ? Math.Min(siteDays, ctrlDays) : siteDays;

                string status = hasValidData
                    ? (isUnreliable ? "Reading not reliable" : $"Valid ({effectiveDays} valid days)")
                    : $"No data (clouds) ({effectiveDays}/{minValidDays} valid days)";

                evaluatedByMonth[key] = new EvaluatedMonth(
                    Month: key,
                    MonthLabel: label,
                    FromUtc: mStart,
                    ToUtc: mEnd,
                    SiteNo2Micromol: siteVal,
                    ControlNo2Micromol: ctrlVal,
                    SiteSignalMicromol: signal,
                    SiteValidDays: siteDays,
                    ControlValidDays: ctrlDays,
                    HasValidData: hasValidData,
                    IsUnreliable: isUnreliable,
                    UnreliableReason: unreliableReason,
                    Status: status,
                    IsMonthClosed: sRow?.IsMonthClosed ?? true,
                    FetchedAtUtc: sRow?.FetchedAtUtc);
            }

            // Build the 12-month Overlay series (oldest to newest), pairing each month with 1 year earlier
            var overlayPoints = new List<MonthlyNo2PointDto>(OverlayDisplayMonths);
            int pairedReliableCount = 0;

            foreach (var thisMonth in thisYearMonths12)
            {
                var thisKey = thisMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var prevMonth = thisMonth.AddMonths(-12);
                var prevKey = prevMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);

                var curr = evaluatedByMonth[thisKey];
                var prev = evaluatedByMonth[prevKey];

                bool bothValid = curr.HasValidData && prev.HasValidData;
                bool bothReliable = bothValid && !curr.IsUnreliable && !prev.IsUnreliable;
                if (bothReliable)
                {
                    pairedReliableCount++;
                }

                double? diffPct = bothReliable && prev.SiteSignalMicromol.HasValue && prev.SiteSignalMicromol.Value > 0
                    ? Math.Round(((curr.SiteSignalMicromol!.Value - prev.SiteSignalMicromol.Value) / prev.SiteSignalMicromol.Value) * 100.0, 1)
                    : null;

                overlayPoints.Add(new MonthlyNo2PointDto
                {
                    Month = curr.Month,
                    MonthLabel = curr.MonthLabel,
                    FromDate = curr.FromUtc,
                    ToDate = curr.ToUtc,
                    MeanNo2 = curr.SiteNo2Micromol.HasValue ? curr.SiteNo2Micromol.Value / 1_000_000.0 : null,
                    MeanNo2Micromol = curr.SiteNo2Micromol,
                    ControlNo2Micromol = curr.ControlNo2Micromol,
                    SiteSignalMicromol = curr.SiteSignalMicromol,
                    ValidDaysCount = curr.SiteValidDays,
                    ControlValidDaysCount = curr.ControlValidDays,
                    SampleCount = curr.SiteValidDays,
                    HasValidData = curr.HasValidData,
                    IsMonsoonCloudGap = !curr.HasValidData,
                    IsUnreliable = curr.IsUnreliable,
                    UnreliableReason = curr.UnreliableReason,
                    Status = curr.Status,
                    IsMonthClosed = curr.IsMonthClosed,
                    FetchedAtUtc = curr.FetchedAtUtc,

                    LastYearMonth = prev.Month,
                    LastYearMonthLabel = prev.MonthLabel,
                    LastYearMeanNo2Micromol = prev.SiteNo2Micromol,
                    LastYearControlNo2Micromol = prev.ControlNo2Micromol,
                    LastYearSiteSignalMicromol = prev.SiteSignalMicromol,
                    LastYearValidDaysCount = prev.SiteValidDays,
                    LastYearControlValidDaysCount = prev.ControlValidDays,
                    LastYearHasValidData = prev.HasValidData,
                    LastYearIsUnreliable = prev.IsUnreliable,
                    LastYearUnreliableReason = prev.UnreliableReason,

                    DiffPercent = diffPct
                });
            }

            var activitySignal = ComputeOverlaySummarySignal(site, overlayPoints, syncStatus);

            return new MonthlyNo2SeriesDto
            {
                SiteId = site.Id,
                SiteName = site.Name,
                CompanySymbol = site.CompanySymbol,
                Sector = NormalizeSector(site.Sector),
                BoundingBox = site.BoundingBox,
                ControlBoundingBox = site.GetPrimaryControlBoundingBox(),
                UsesBackgroundSubtraction = hasControl,
                MinValidDaysPerMonth = minValidDays,
                ControlP90Micromol = controlP90Micromol,
                PairedReliableMonths = pairedReliableCount,
                Unit = "mol/m²",
                DisplayUnit = "µmol/m²",
                TotalMonths = overlayPoints.Count,
                ValidMonths = overlayPoints.Count(p => p.HasValidData),
                SyncStatus = syncStatus,
                ActivitySignal = activitySignal,
                Points = overlayPoints,
                FetchedAtUtc = DateTime.UtcNow
            };
        }

        private static PlantActivitySignalDto ComputeOverlaySummarySignal(
            IndustrialSiteConfig site,
            List<MonthlyNo2PointDto> overlayPoints,
            SatelliteSyncStatusDto syncStatus)
        {
            var sector = NormalizeSector(site.Sector);

            var pairedReliable = overlayPoints
                .Where(p => p.HasValidData && !p.IsUnreliable &&
                            p.LastYearHasValidData && !p.LastYearIsUnreliable &&
                            p.SiteSignalMicromol.HasValue && p.LastYearSiteSignalMicromol.HasValue &&
                            p.LastYearSiteSignalMicromol.Value > 0)
                .ToList();

            var lastThreePaired = pairedReliable.TakeLast(3).ToList();
            string breakdownLine = BuildPeriodBreakdownLine(overlayPoints);
            string dataSource = string.Equals(syncStatus.State, "Syncing", StringComparison.OrdinalIgnoreCase)
                ? "Syncing"
                : "DatabaseCache";

            if (lastThreePaired.Count < 2)
            {
                return new PlantActivitySignalDto
                {
                    Level = "InsufficientData",
                    Sector = sector,
                    Label = "Not enough reliable data to compare",
                    Summary = breakdownLine,
                    BasedOnMonthsText = $"Based on {lastThreePaired.Count} {(lastThreePaired.Count == 1 ? "month" : "months")}",
                    ComparedMonthsCount = lastThreePaired.Count,
                    DataSource = dataSource
                };
            }

            double avgThis = Math.Round(lastThreePaired.Average(p => p.SiteSignalMicromol!.Value), 4);
            double avgLast = Math.Round(lastThreePaired.Average(p => p.LastYearSiteSignalMicromol!.Value), 4);
            double diffPct = avgLast > 0
                ? Math.Round(((avgThis - avgLast) / avgLast) * 100.0, 1)
                : 0.0;

            string level;
            string label;
            if (Math.Abs(diffPct) <= 15.0)
            {
                level = "Similar";
                label = "Similar to last year";
            }
            else if (diffPct > 15.0)
            {
                level = "Higher";
                label = "Higher than last year";
            }
            else
            {
                level = "Lower";
                label = "Lower than last year";
            }

            return new PlantActivitySignalDto
            {
                Level = level,
                Sector = sector,
                Label = label,
                Summary = breakdownLine,
                BasedOnMonthsText = $"Based on {lastThreePaired.Count} months",
                ComparedMonthsCount = lastThreePaired.Count,
                AvgThisYearMicromol = avgThis,
                AvgLastYearMicromol = avgLast,
                DiffPercent = diffPct,
                DataSource = dataSource
            };
        }

        private static string BuildPeriodBreakdownLine(List<MonthlyNo2PointDto> points)
        {
            if (points.Count == 0)
            {
                return "No monthly observations available";
            }

            static string ShortMonth(DateTime dt) => dt.ToString("MMM", CultureInfo.InvariantCulture);

            string BucketFor(MonthlyNo2PointDto p)
            {
                if (!p.HasValidData || !p.LastYearHasValidData) return "nodata";
                if (p.IsUnreliable || p.LastYearIsUnreliable || !p.DiffPercent.HasValue) return "unreliable";
                if (Math.Abs(p.DiffPercent.Value) <= 15.0) return "similar";
                return p.DiffPercent.Value > 15.0 ? "higher" : "lower";
            }

            var spans = new List<(DateTime Start, DateTime End, string Bucket, List<MonthlyNo2PointDto> Items)>();
            foreach (var pt in points)
            {
                var bucket = BucketFor(pt);
                if (spans.Count > 0 && spans[^1].Bucket == bucket)
                {
                    var last = spans[^1];
                    last.Items.Add(pt);
                    spans[^1] = (last.Start, pt.FromDate, bucket, last.Items);
                }
                else
                {
                    spans.Add((pt.FromDate, pt.FromDate, bucket, new List<MonthlyNo2PointDto> { pt }));
                }
            }

            // Keep concise summary focused on the most recent distinct segments (up to 4 segments)
            var displaySpans = spans.Count > 4 ? spans.TakeLast(4).ToList() : spans;
            var phrases = new List<string>(displaySpans.Count);

            foreach (var sp in displaySpans)
            {
                string rangeText = sp.Start.Month == sp.End.Month && sp.Start.Year == sp.End.Year
                    ? ShortMonth(sp.Start)
                    : $"{ShortMonth(sp.Start)}-{ShortMonth(sp.End)}";

                switch (sp.Bucket)
                {
                    case "nodata":
                        phrases.Add($"{rangeText} no data");
                        break;
                    case "unreliable":
                        phrases.Add($"{rangeText} unreliable");
                        break;
                    case "similar":
                        phrases.Add($"{rangeText} about the same");
                        break;
                    case "higher":
                    {
                        double avgThis = sp.Items.Average(x => x.SiteSignalMicromol!.Value);
                        double avgLast = sp.Items.Average(x => x.LastYearSiteSignalMicromol!.Value);
                        int pct = avgLast > 0 ? (int)Math.Round(((avgThis - avgLast) / avgLast) * 100.0) : 0;
                        phrases.Add($"{rangeText} about {Math.Max(1, pct)}% higher");
                        break;
                    }
                    case "lower":
                    {
                        double avgThis = sp.Items.Average(x => x.SiteSignalMicromol!.Value);
                        double avgLast = sp.Items.Average(x => x.LastYearSiteSignalMicromol!.Value);
                        int pct = avgLast > 0 ? (int)Math.Round(((avgLast - avgThis) / avgLast) * 100.0) : 0;
                        phrases.Add($"{rangeText} about {Math.Max(1, pct)}% lower");
                        break;
                    }
                }
            }

            return string.Join("; ", phrases);
        }

        private static double ComputePercentile(IReadOnlyList<double> sortedAscending, double percentile)
        {
            if (sortedAscending.Count == 0) return 0;
            if (sortedAscending.Count == 1) return sortedAscending[0];

            double index = percentile * (sortedAscending.Count - 1);
            int lo = (int)Math.Floor(index);
            int hi = (int)Math.Ceiling(index);
            if (lo == hi) return sortedAscending[lo];

            double fraction = index - lo;
            return sortedAscending[lo] + fraction * (sortedAscending[hi] - sortedAscending[lo]);
        }

        private static string GetOverlayCacheKey(string siteId) => $"sat_overlay_v3_{siteId.Trim().ToLowerInvariant()}";

        public async Task<SatelliteActivityDashboardDto> GetSiteActivityDashboardAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var image = await GetRecentSatelliteImageAsync(site.Id, refresh, cancellationToken);

            MonthlyNo2SeriesDto no2Series;
            try
            {
                no2Series = await GetMonthlyNo2SeriesAsync(site.Id, OverlayDisplayMonths, refresh, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[SatelliteDashboard] Could not load Sentinel-5P NO2 overlay for {SiteId}: {Message}", site.Id, ex.Message);
                no2Series = new MonthlyNo2SeriesDto
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    CompanySymbol = site.CompanySymbol,
                    Sector = NormalizeSector(site.Sector),
                    BoundingBox = site.BoundingBox,
                    ControlBoundingBox = site.GetPrimaryControlBoundingBox(),
                    UsesBackgroundSubtraction = site.GetPrimaryControlBoundingBox() != null,
                    Unit = "mol/m²",
                    DisplayUnit = "µmol/m²",
                    SyncStatus = new SatelliteSyncStatusDto
                    {
                        SiteId = site.Id,
                        State = "Partial",
                        MonthsDone = 0,
                        MonthsTotal = OverlayTotalWindowMonths,
                        LastError = ex.Message
                    },
                    ActivitySignal = new PlantActivitySignalDto
                    {
                        Level = "Unavailable",
                        Sector = NormalizeSector(site.Sector),
                        Label = "Not enough reliable data to compare",
                        Summary = ex.Message,
                        BasedOnMonthsText = "Based on 0 months",
                        DataSource = "Unavailable"
                    },
                    FetchedAtUtc = DateTime.UtcNow
                };
            }

            if (refresh)
            {
                _memoryCache.Remove($"sat_det_{site.Id}");
            }

            _memoryCache.TryGetValue($"sat_det_{site.Id}", out SatelliteDetectionResponseDto? cachedDetection);

            return new SatelliteActivityDashboardDto
            {
                Site = MapSiteToDto(site),
                Image = image,
                No2Series = no2Series,
                Detection = cachedDetection,
                FetchedAtUtc = DateTime.UtcNow
            };
        }

        public async Task<SatelliteDetectionResponseDto> GetFacilityDetectionAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var cacheKey = $"sat_det_{site.Id}";

            if (refresh)
            {
                _memoryCache.Remove(cacheKey);
            }
            else if (_memoryCache.TryGetValue(cacheKey, out SatelliteDetectionResponseDto? cachedDet) && cachedDet != null)
            {
                return cachedDet;
            }
            else if (TryLoadDetectionFromDisk(site, out var diskDet) && diskDet != null)
            {
                _memoryCache.Set(cacheKey, diskDet, DetectionCacheDuration);
                return diskDet;
            }

            var gridDto = await TryRunHdTileGridScanAsync(site, cancellationToken);
            if (gridDto != null)
            {
                _memoryCache.Set(cacheKey, gridDto, DetectionCacheDuration);
                PersistDetectionToDisk(site.Id, gridDto);
                return gridDto;
            }

            var (imageBytes, contentType) = await GetRawSatelliteImageAsync(site.Id, false, cancellationToken);
            var detectionResult = await _satelliteDetectionService.DetectFacilitiesAsync(
                site,
                imageBytes,
                contentType,
                cancellationToken);

            var tankObjects = detectionResult.Objects
                .Where(o => string.Equals(o.Category, "tank", StringComparison.OrdinalIgnoreCase))
                .Select(o => new DetectedFacilityObjectDto
                {
                    Id = o.Id,
                    Label = o.Label,
                    Category = o.Category,
                    Confidence = o.Confidence,
                    X = o.X,
                    Y = o.Y,
                    Width = o.Width,
                    Height = o.Height,
                    Description = o.Description
                }).ToList();

            var dto = new SatelliteDetectionResponseDto
            {
                SiteId = site.Id,
                Source = detectionResult.Source,
                Summary = detectionResult.Summary,
                TotalTanks = detectionResult.TotalTanks > 0 ? detectionResult.TotalTanks : tankObjects.Count,
                TotalBuildings = 0,
                TotalUnits = 0,
                Objects = tankObjects,
                AnalyzedAtUtc = DateTime.UtcNow
            };

            _memoryCache.Set(cacheKey, dto, DetectionCacheDuration);
            return dto;
        }

        private sealed record TileSpec(
            int Row,
            int Col,
            double NormX0,
            double NormY0,
            double NormW,
            double NormH,
            double MinLon,
            double MinLat,
            double MaxLon,
            double MaxLat);

        private sealed record ProjectedDetectionCandidate(
            DetectedFacilityObjectDto Box,
            double EdgeMarginPercent);

        private async Task<SatelliteDetectionResponseDto?> TryRunHdTileGridScanAsync(
            IndustrialSiteConfig site,
            CancellationToken cancellationToken)
        {
            if (!_roboflowSettings.EnableHdTileGridScan ||
                _roboflowSettings.TileGridSize <= 1 ||
                _mapboxService == null ||
                !_mapboxService.IsConfigured ||
                site.BoundingBox == null ||
                site.BoundingBox.Length != 4)
            {
                return null;
            }

            var gridSize = Math.Clamp(_roboflowSettings.TileGridSize, 2, 6);
            var overlap = Math.Clamp(_roboflowSettings.TileOverlapFraction, 0.0, 0.35);
            var maxConcurrency = Math.Clamp(_roboflowSettings.TileMaxConcurrency, 1, 6);

            var tiles = BuildMercatorGridTiles(site.BoundingBox, gridSize, overlap);
            using var gate = new SemaphoreSlim(maxConcurrency);
            var tileResults = new (TileSpec Tile, SatelliteDetectionResult? Result, bool FetchEmpty)[tiles.Count];

            await Task.WhenAll(tiles.Select(async (tile, idx) =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    var img = await _mapboxService.GetStaticSatelliteImageForBoundsAsync(
                        tile.MinLon, tile.MinLat, tile.MaxLon, tile.MaxLat, 1024, 1024, cancellationToken);

                    if (img.ImageBytes == null || img.ImageBytes.Length == 0)
                    {
                        tileResults[idx] = (tile, null, true);
                        return;
                    }

                    var det = await _satelliteDetectionService.DetectFacilitiesForTileAsync(
                        site, img.ImageBytes, img.ContentType ?? "image/jpeg", cancellationToken);

                    tileResults[idx] = (tile, det, false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "[HDGridScan] Tile ({Row},{Col}) failed for {SiteId}: {Message}", tile.Row, tile.Col, site.Id, ex.Message);
                    tileResults[idx] = (tile, null, false);
                }
                finally
                {
                    gate.Release();
                }
            }));

            if (tileResults.Any(r => r.FetchEmpty))
            {
                return null;
            }

            var successfulTiles = tileResults.Count(r => r.Result != null);
            if (successfulTiles == 0)
            {
                return null;
            }

            var candidates = new List<ProjectedDetectionCandidate>();
            foreach (var (tile, result, _) in tileResults)
            {
                if (result == null) continue;

                foreach (var obj in result.Objects)
                {
                    if (obj.Width > 85.0 && obj.Height > 85.0) continue;

                    double edgeMargin = Math.Min(
                        Math.Min(obj.X, 100.0 - (obj.X + obj.Width)),
                        Math.Min(obj.Y, 100.0 - (obj.Y + obj.Height)));

                    double gx = Math.Clamp((tile.NormX0 + (obj.X / 100.0) * tile.NormW) * 100.0, 0.0, 100.0);
                    double gy = Math.Clamp((tile.NormY0 + (obj.Y / 100.0) * tile.NormH) * 100.0, 0.0, 100.0);
                    double gw = Math.Clamp((obj.Width / 100.0) * tile.NormW * 100.0, 0.05, 100.0 - gx);
                    double gh = Math.Clamp((obj.Height / 100.0) * tile.NormH * 100.0, 0.05, 100.0 - gy);

                    candidates.Add(new ProjectedDetectionCandidate(
                        new DetectedFacilityObjectDto
                        {
                            Id = obj.Id,
                            Label = obj.Label,
                            Category = obj.Category,
                            Confidence = obj.Confidence,
                            X = Math.Round(gx, 3),
                            Y = Math.Round(gy, 3),
                            Width = Math.Round(gw, 3),
                            Height = Math.Round(gh, 3),
                            Description = obj.Description
                        },
                        edgeMargin));
                }
            }

            var mergedObjects = DeduplicateAndRelabelDetections(candidates)
                .Where(o => string.Equals(o.Category, "tank", StringComparison.OrdinalIgnoreCase))
                .ToList();

            int totalTanks = mergedObjects.Count;
            return new SatelliteDetectionResponseDto
            {
                SiteId = site.Id,
                Source = "RoboflowVision",
                Summary = $"Roboflow HD Grid AI ({gridSize}×{gridSize} zoomed tiles, {successfulTiles}/{tiles.Count} scanned) detected {totalTanks} oil storage tanks across {site.Name}.",
                TotalTanks = totalTanks,
                TotalBuildings = 0,
                TotalUnits = 0,
                Objects = mergedObjects,
                AnalyzedAtUtc = DateTime.UtcNow
            };
        }

        private List<TileSpec> BuildMercatorGridTiles(double[] bbox, int gridSize, double overlapFraction)
        {
            const double degToRad = Math.PI / 180.0;
            const double radToDeg = 180.0 / Math.PI;
            static double MercY(double lat) => Math.Log(Math.Tan(Math.PI / 4.0 + (lat * (Math.PI / 180.0)) / 2.0));
            static double InvMercY(double y) => (2.0 * Math.Atan(Math.Exp(y)) - Math.PI / 2.0) * (180.0 / Math.PI);

            double xMin = bbox[0] * degToRad;
            double xMax = bbox[2] * degToRad;
            double yMin = MercY(bbox[1]);
            double yMax = MercY(bbox[3]);

            int imgW = _mapboxSettings.ImageWidth > 0 ? Math.Min(_mapboxSettings.ImageWidth, 1280) : 1280;
            int imgH = _mapboxSettings.ImageHeight > 0 ? Math.Min(_mapboxSettings.ImageHeight, 1280) : 1280;
            double aspect = imgH > 0 ? (double)imgW / imgH : 1.0;

            double dx = xMax - xMin;
            double dy = yMax - yMin;
            double spanY = Math.Max(dy, dx / aspect);
            double spanX = spanY * aspect;
            double cx = (xMin + xMax) / 2.0;
            double cy = (yMin + yMax) / 2.0;

            double gx0 = cx - spanX / 2.0;
            double gy1 = cy + spanY / 2.0;

            double stepRatio = 1.0 - overlapFraction;
            double normTileW = 1.0 / ((gridSize - 1) * stepRatio + 1.0);
            double normStepX = normTileW * stepRatio;

            var tiles = new List<TileSpec>(gridSize * gridSize);
            for (int row = 0; row < gridSize; row++)
            {
                double ty0 = row * normStepX;
                double ty1 = Math.Min(1.0, ty0 + normTileW);
                double tMaxLat = InvMercY(gy1 - ty0 * spanY);
                double tMinLat = InvMercY(gy1 - ty1 * spanY);

                for (int col = 0; col < gridSize; col++)
                {
                    double tx0 = col * normStepX;
                    double tx1 = Math.Min(1.0, tx0 + normTileW);
                    double tMinLon = (gx0 + tx0 * spanX) * radToDeg;
                    double tMaxLon = (gx0 + tx1 * spanX) * radToDeg;

                    tiles.Add(new TileSpec(
                        row, col,
                        tx0, ty0,
                        tx1 - tx0, ty1 - ty0,
                        tMinLon, tMinLat, tMaxLon, tMaxLat));
                }
            }

            return tiles;
        }

        private static List<DetectedFacilityObjectDto> DeduplicateAndRelabelDetections(List<ProjectedDetectionCandidate> candidates)
        {
            var ordered = candidates
                .OrderByDescending(c => c.EdgeMarginPercent >= 1.5 ? 1 : 0)
                .ThenByDescending(c => c.Box.Confidence)
                .ThenByDescending(c => c.Box.Width * c.Box.Height)
                .ToList();

            var kept = new List<DetectedFacilityObjectDto>();
            foreach (var cand in ordered)
            {
                var box = cand.Box;
                bool isDuplicate = kept.Any(existing =>
                    string.Equals(existing.Category, box.Category, StringComparison.OrdinalIgnoreCase) &&
                    BoxesOverlapSignificantly(existing, box));

                if (!isDuplicate)
                {
                    kept.Add(box);
                }
            }

            return kept
                .Where(o => string.Equals(o.Category, "tank", StringComparison.OrdinalIgnoreCase))
                .OrderBy(o => Math.Round(o.Y / 2.0))
                .ThenBy(o => o.X)
                .Select((t, i) => new DetectedFacilityObjectDto
                {
                    Id = $"tank_{i + 1:D3}",
                    Label = $"Tank {i + 1:D3}",
                    Category = t.Category,
                    Confidence = t.Confidence,
                    X = t.X,
                    Y = t.Y,
                    Width = t.Width,
                    Height = t.Height,
                    Description = t.Description
                })
                .ToList();
        }

        private static bool BoxesOverlapSignificantly(DetectedFacilityObjectDto a, DetectedFacilityObjectDto b)
        {
            double ix1 = Math.Max(a.X, b.X);
            double iy1 = Math.Max(a.Y, b.Y);
            double ix2 = Math.Min(a.X + a.Width, b.X + b.Width);
            double iy2 = Math.Min(a.Y + a.Height, b.Y + b.Height);

            if (ix2 <= ix1 || iy2 <= iy1) return false;

            double interArea = (ix2 - ix1) * (iy2 - iy1);
            double areaA = Math.Max(a.Width * a.Height, 1e-6);
            double areaB = Math.Max(b.Width * b.Height, 1e-6);
            double unionArea = areaA + areaB - interArea;

            double iou = unionArea > 0 ? interArea / unionArea : 0;
            double ioMin = interArea / Math.Min(areaA, areaB);

            return iou >= 0.30 || ioMin >= 0.50;
        }

        private void PersistDetectionToDisk(string siteId, SatelliteDetectionResponseDto dto)
        {
            try
            {
                var path = Path.Combine(GetStorageDirectory(), $"{siteId}_detection_grid_v3.json");
                File.WriteAllText(path, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteStorage] Failed to persist detections for {SiteId}: {Message}", siteId, ex.Message);
            }
        }

        private bool TryLoadDetectionFromDisk(IndustrialSiteConfig site, out SatelliteDetectionResponseDto? dto)
        {
            dto = null;
            try
            {
                var path = Path.Combine(GetStorageDirectory(), $"{site.Id}_detection_grid_v3.json");
                if (!File.Exists(path)) return false;

                var parsed = JsonSerializer.Deserialize<SatelliteDetectionResponseDto>(File.ReadAllText(path));
                if (parsed == null || parsed.Objects == null || parsed.Objects.Count == 0) return false;

                var tankObjects = parsed.Objects
                    .Where(o => string.Equals(o.Category, "tank", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (tankObjects.Count == 0) return false;

                if (tankObjects.Count != parsed.Objects.Count || parsed.TotalUnits > 0)
                {
                    parsed.Objects = tankObjects;
                    parsed.TotalTanks = tankObjects.Count;
                    parsed.TotalUnits = 0;
                    parsed.TotalBuildings = 0;
                    parsed.Summary = $"Roboflow HD Grid AI detected {tankObjects.Count} oil storage tanks across {site.Name}.";
                }

                dto = parsed;
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteStorage] Error loading disk detection cache for {SiteId}: {Message}", site.Id, ex.Message);
                return false;
            }
        }

        private IndustrialSiteConfig ResolveSite(string? siteId)
        {
            var sites = GetSitesInternal();

            if (!string.IsNullOrWhiteSpace(siteId))
            {
                var match = sites.FirstOrDefault(s =>
                    s.Id.Equals(siteId.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    s.CompanySymbol.Equals(siteId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }

            if (!string.IsNullOrWhiteSpace(_settings.DefaultSiteId))
            {
                var defaultMatch = sites.FirstOrDefault(s => s.Id.Equals(_settings.DefaultSiteId, StringComparison.OrdinalIgnoreCase));
                if (defaultMatch != null) return defaultMatch;
            }

            return sites.First();
        }

        private List<IndustrialSiteConfig> GetSitesInternal()
        {
            if (_settings.Sites != null && _settings.Sites.Count > 0)
            {
                return _settings.Sites;
            }

            return new List<IndustrialSiteConfig>
            {
                new IndustrialSiteConfig
                {
                    Id = "ioc-panipat",
                    Name = "IOCL Panipat Refinery",
                    CompanySymbol = "IOC",
                    Sector = "Oil & Gas",
                    Description = "Indian Oil Corporation's largest integrated refinery and petrochemical complex located in Panipat, Haryana, India.",
                    BoundingBox = new double[] { 76.850, 29.455, 76.900, 29.500 },
                    ControlBoundingBox = new double[] { 76.640, 29.455, 76.690, 29.500 },
                    ImageDaysBack = 90,
                    MaxCloudCoverage = 20
                }
            };
        }

        private static string NormalizeSector(string? sector)
            => string.IsNullOrWhiteSpace(sector) ? "Oil & Gas" : sector.Trim();

        private static IndustrialSiteDto MapSiteToDto(IndustrialSiteConfig s)
        {
            return new IndustrialSiteDto
            {
                Id = s.Id,
                Name = s.Name,
                CompanySymbol = s.CompanySymbol,
                Sector = NormalizeSector(s.Sector),
                Description = s.Description,
                BoundingBox = s.BoundingBox,
                PlantCoreBoundingBox = s.GetEffectivePlantCoreBoundingBox(),
                ControlBoundingBox = s.GetPrimaryControlBoundingBox(),
                PortCode = s.PortCode,
                MaritimeZoneBoundingBox = s.MaritimeZoneBoundingBox,
                SecondarySignal = s.HasFurnaceHeatSecondarySignal() ? "FurnaceHeat" : "None",
                CenterLon = s.CenterLon,
                CenterLat = s.CenterLat,
                Zoom = s.Zoom,
                ImageDaysBack = s.ImageDaysBack,
                MaxCloudCoverage = s.MaxCloudCoverage
            };
        }

        public async Task<PortMaritimeTrafficDto> GetPortMaritimeTrafficAsync(
            string? siteId = null,
            bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            var site = ResolveSite(siteId);
            var cacheKey = $"satellite:port-traffic:{site.Id}";

            if (!refresh && _memoryCache.TryGetValue<PortMaritimeTrafficDto>(cacheKey, out var cached) && cached != null)
            {
                return cached;
            }

            // Serve last persisted snapshot from DB on normal loads; only call ShipFinder API when refresh=true.
            if (!refresh)
            {
                return await BuildPortTrafficFromDbAsync(site, cacheKey, cancellationToken);
            }

            if (_shipFinderClient == null)
            {
                return new PortMaritimeTrafficDto
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    PortName = site.Name,
                    PortCode = site.PortCode ?? "INMUN",
                    IsConfigured = false,
                    ErrorMessage = "ShipFinder maritime client is not registered."
                };
            }

            var zoneBox = site.MaritimeZoneBoundingBox != null && site.MaritimeZoneBoundingBox.Length == 4
                ? site.MaritimeZoneBoundingBox
                : site.BoundingBox;

            var keyword = site.Name.Contains("Mundra", StringComparison.OrdinalIgnoreCase)
                ? "mundra"
                : site.Name;

            var raw = await _shipFinderClient.GetPortMaritimeTrafficAsync(
                keyword,
                site.PortCode,
                zoneBox,
                site.AnchorMmsis,
                site.CenterLat,
                site.CenterLon,
                cancellationToken);

            var dto = new PortMaritimeTrafficDto
            {
                SiteId = site.Id,
                SiteName = site.Name,
                PortName = raw.PortName,
                PortCode = raw.PortCode,
                IsConfigured = raw.IsConfigured,
                ErrorMessage = raw.ErrorMessage,
                ExpectedArrivals = raw.ExpectedArrivals.Select(MapVessel).ToList(),
                BerthedVessels = raw.BerthedVessels.Select(MapVessel).ToList(),
                AnchoredVessels = raw.AnchoredVessels.Select(MapVessel).ToList(),
                PassingVessels = raw.PassingVessels.Select(MapVessel).ToList(),
                FetchedAtUtc = raw.FetchedAtUtc
            };

            dto.TotalInbound = dto.ExpectedArrivals.Count;
            dto.TotalBerthed = dto.BerthedVessels.Count;
            dto.TotalAnchored = dto.AnchoredVessels.Count;
            dto.TotalPassing = dto.PassingVessels.Count;

            if (_portSnapshotRepository != null && dto.IsConfigured && string.IsNullOrWhiteSpace(dto.ErrorMessage))
            {
                try
                {
                    var snapshotRows = new List<PortVesselSnapshot>();
                    void AddRows(IEnumerable<PortVesselDto> list, string category)
                    {
                        foreach (var v in list)
                        {
                            snapshotRows.Add(new PortVesselSnapshot
                            {
                                Mmsi = v.Mmsi,
                                Imo = v.Imo,
                                ShipName = v.ShipName,
                                ShipType = v.ShipType,
                                Category = category,
                                Destination = v.Destination,
                                SpeedKnots = v.SpeedKnots
                            });
                        }
                    }

                    AddRows(dto.ExpectedArrivals, "Inbound");
                    AddRows(dto.BerthedVessels, "Berthed");
                    AddRows(dto.AnchoredVessels, "Anchored");
                    AddRows(dto.PassingVessels, "Passing");

                    await _portSnapshotRepository.SaveSnapshotIfDueAsync(
                        site.Id,
                        dto.FetchedAtUtc,
                        snapshotRows,
                        TimeSpan.FromMinutes(5),
                        cancellationToken);

                    var daily = await _portSnapshotRepository.GetDailySummariesAsync(site.Id, 30, cancellationToken);
                    dto.DailySummaries = daily.Select(d => new PortDailySummaryDto
                    {
                        Date = d.Date,
                        DateLabel = d.DateLabel,
                        SnapshotsCount = d.SnapshotsCount,
                        TotalUniqueShips = d.TotalUniqueShips,
                        ArrivedCount = d.ArrivedCount,
                        DepartedCount = d.DepartedCount,
                        UniqueBerthed = d.UniqueBerthed,
                        UniqueAnchored = d.UniqueAnchored,
                        UniqueInbound = d.UniqueInbound,
                        UniquePassing = d.UniquePassing,
                        LastSnapshotUtc = d.LastSnapshotUtc
                    }).ToList();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to persist or load daily port summaries for {SiteId}", site.Id);
                }
            }

            if (dto.IsConfigured && string.IsNullOrWhiteSpace(dto.ErrorMessage))
            {
                _memoryCache.Set(cacheKey, dto, PortTrafficCacheDuration);
            }

            return dto;
        }

        private async Task<PortMaritimeTrafficDto> BuildPortTrafficFromDbAsync(
            IndustrialSiteConfig site,
            string cacheKey,
            CancellationToken cancellationToken)
        {
            var dto = new PortMaritimeTrafficDto
            {
                SiteId = site.Id,
                SiteName = site.Name,
                PortName = site.Name,
                PortCode = site.PortCode ?? "INMUN",
                IsConfigured = true
            };

            if (_portSnapshotRepository == null)
            {
                return dto;
            }

            try
            {
                var (snapshotAtUtc, vessels) = await _portSnapshotRepository.GetLatestSnapshotAsync(site.Id, cancellationToken);
                if (snapshotAtUtc.HasValue)
                {
                    dto.FetchedAtUtc = snapshotAtUtc.Value;
                    foreach (var v in vessels)
                    {
                        var mapped = new PortVesselDto
                        {
                            Mmsi = v.Mmsi,
                            Imo = v.Imo,
                            ShipName = v.ShipName,
                            ShipType = v.ShipType,
                            Status = v.Category,
                            Destination = v.Destination,
                            SpeedKnots = v.SpeedKnots
                        };

                        switch (v.Category)
                        {
                            case "Inbound":
                                dto.ExpectedArrivals.Add(mapped);
                                break;
                            case "Berthed":
                                dto.BerthedVessels.Add(mapped);
                                break;
                            case "Anchored":
                                dto.AnchoredVessels.Add(mapped);
                                break;
                            case "Passing":
                                dto.PassingVessels.Add(mapped);
                                break;
                        }
                    }

                    dto.TotalInbound = dto.ExpectedArrivals.Count;
                    dto.TotalBerthed = dto.BerthedVessels.Count;
                    dto.TotalAnchored = dto.AnchoredVessels.Count;
                    dto.TotalPassing = dto.PassingVessels.Count;
                }

                var daily = await _portSnapshotRepository.GetDailySummariesAsync(site.Id, 30, cancellationToken);
                dto.DailySummaries = daily.Select(d => new PortDailySummaryDto
                {
                    Date = d.Date,
                    DateLabel = d.DateLabel,
                    SnapshotsCount = d.SnapshotsCount,
                    TotalUniqueShips = d.TotalUniqueShips,
                    ArrivedCount = d.ArrivedCount,
                    DepartedCount = d.DepartedCount,
                    UniqueBerthed = d.UniqueBerthed,
                    UniqueAnchored = d.UniqueAnchored,
                    UniqueInbound = d.UniqueInbound,
                    UniquePassing = d.UniquePassing,
                    LastSnapshotUtc = d.LastSnapshotUtc
                }).ToList();

                if (snapshotAtUtc.HasValue)
                {
                    _memoryCache.Set(cacheKey, dto, PortTrafficCacheDuration);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load cached port traffic snapshot from DB for {SiteId}", site.Id);
            }

            return dto;
        }

        private static PortVesselDto MapVessel(ShipFinderVesselRecord v) => new()
        {
            Mmsi = v.Mmsi,
            Imo = v.Imo,
            ShipName = v.ShipName,
            ShipType = v.ShipType,
            Flag = v.Flag,
            Status = v.Status,
            Destination = v.Destination,
            Eta = v.Eta,
            ArrivalTime = v.ArrivalTime,
            BerthName = v.BerthName,
            Longitude = v.Longitude,
            Latitude = v.Latitude,
            SpeedKnots = v.SpeedKnots,
            Course = v.Course,
            Heading = v.Heading,
            Draught = v.Draught,
            Dwt = v.Dwt,
            LastUpdatedUtc = v.LastUpdatedUtc
        };
    }
}
