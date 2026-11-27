using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using System;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.Mapbox
{
    public class MapboxStaticMapService : IMapboxStaticMapService
    {
        private readonly HttpClient _httpClient;
        private readonly MapboxSettings _settings;
        private readonly ILogger<MapboxStaticMapService> _logger;

        public MapboxStaticMapService(
            HttpClient httpClient,
            IOptions<MapboxSettings> settings,
            ILogger<MapboxStaticMapService> logger)
        {
            _httpClient = httpClient;
            _settings = settings.Value;
            _logger = logger;
        }

        public bool IsConfigured => _settings.IsConfigured;

        public async Task<(byte[] ImageBytes, string ContentType, int Width, int Height)> GetStaticSatelliteImageAsync(
            IndustrialSiteConfig site,
            CancellationToken cancellationToken = default)
        {
            if (!_settings.IsConfigured)
            {
                throw new InvalidOperationException(
                    "Mapbox AccessToken is not configured in appsettings.json. Please set 'Mapbox:AccessToken'.");
            }

            var width = _settings.ImageWidth > 0 ? Math.Min(_settings.ImageWidth, 1280) : 1280;
            var height = _settings.ImageHeight > 0 ? Math.Min(_settings.ImageHeight, 1280) : 1280;
            var baseUrl = string.IsNullOrWhiteSpace(_settings.BaseUrl)
                ? "https://api.mapbox.com/styles/v1/mapbox/satellite-v9/static"
                : _settings.BaseUrl.TrimEnd('/');

            string requestUrl;

            // Method 1: Bounding box [minLon, minLat, maxLon, maxLat] with @2x Retina clarity
            if (site.BoundingBox != null && site.BoundingBox.Length == 4)
            {
                requestUrl = BuildBoundingBoxRequestUrl(baseUrl, site.BoundingBox[0], site.BoundingBox[1], site.BoundingBox[2], site.BoundingBox[3], width, height);
                _logger.LogInformation("[Mapbox] Requesting high-res satellite image by BoundingBox for {SiteId} ({Width}x{Height}@2x)", site.Id, width, height);
            }
            // Method 2: Explicit Center Lat/Long + Zoom (if BoundingBox is not configured)
            else if (site.CenterLon.HasValue && site.CenterLat.HasValue && site.Zoom.HasValue && site.Zoom.Value > 0)
            {
                var cLon = site.CenterLon.Value.ToString("F6", CultureInfo.InvariantCulture);
                var cLat = site.CenterLat.Value.ToString("F6", CultureInfo.InvariantCulture);
                var zoom = site.Zoom.Value.ToString("F1", CultureInfo.InvariantCulture);

                requestUrl = $"{baseUrl}/{cLon},{cLat},{zoom},0/{width}x{height}@2x?access_token={_settings.AccessToken.Trim()}";
                _logger.LogInformation("[Mapbox] Requesting satellite map by Center+Zoom for {SiteId} (Center: {Lon},{Lat}, Zoom: {Zoom}, Dimensions: {Width}x{Height}@2x)",
                    site.Id, cLon, cLat, zoom, width, height);
            }
            else
            {
                // Fallback default coordinates: Reliance Jamnagar Refinery full AOI
                requestUrl = BuildBoundingBoxRequestUrl(baseUrl, 69.820, 22.300, 69.910, 22.390, width, height);
                _logger.LogInformation("[Mapbox] Requesting high-res satellite image by default full BoundingBox for {SiteId} ({Width}x{Height}@2x)", site.Id, width, height);
            }

            return await DownloadStaticImageAsync(requestUrl, site.Id, width, height, cancellationToken);
        }

        public async Task<(byte[] ImageBytes, string ContentType, int Width, int Height)> GetStaticSatelliteImageForBoundsAsync(
            double minLon,
            double minLat,
            double maxLon,
            double maxLat,
            int width = 1024,
            int height = 1024,
            CancellationToken cancellationToken = default)
        {
            if (!_settings.IsConfigured)
            {
                throw new InvalidOperationException(
                    "Mapbox AccessToken is not configured in appsettings.json. Please set 'Mapbox:AccessToken'.");
            }

            var safeW = width > 0 ? Math.Min(width, 1280) : 1024;
            var safeH = height > 0 ? Math.Min(height, 1280) : 1024;
            var baseUrl = string.IsNullOrWhiteSpace(_settings.BaseUrl)
                ? "https://api.mapbox.com/styles/v1/mapbox/satellite-v9/static"
                : _settings.BaseUrl.TrimEnd('/');

            var requestUrl = BuildBoundingBoxRequestUrl(baseUrl, minLon, minLat, maxLon, maxLat, safeW, safeH);
            return await DownloadStaticImageAsync(requestUrl, $"tile_{minLon:F4}_{minLat:F4}", safeW, safeH, cancellationToken);
        }

        private string BuildBoundingBoxRequestUrl(string baseUrl, double minLon, double minLat, double maxLon, double maxLat, int width, int height)
        {
            var sMinLon = minLon.ToString("F6", CultureInfo.InvariantCulture);
            var sMinLat = minLat.ToString("F6", CultureInfo.InvariantCulture);
            var sMaxLon = maxLon.ToString("F6", CultureInfo.InvariantCulture);
            var sMaxLat = maxLat.ToString("F6", CultureInfo.InvariantCulture);
            return $"{baseUrl}/[{sMinLon},{sMinLat},{sMaxLon},{sMaxLat}]/{width}x{height}@2x?access_token={_settings.AccessToken.Trim()}";
        }

        private async Task<(byte[] ImageBytes, string ContentType, int Width, int Height)> DownloadStaticImageAsync(
            string requestUrl,
            string label,
            int width,
            int height,
            CancellationToken cancellationToken)
        {
            using var response = await _httpClient.GetAsync(requestUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("[Mapbox] Static Map request failed ({StatusCode}): {Error}", response.StatusCode, err);
                throw new HttpRequestException($"Mapbox Static API returned {response.StatusCode}: {err}", null, response.StatusCode);
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);

            _logger.LogInformation("[Mapbox] Downloaded high-res satellite image for {Label}: {Bytes} bytes ({Width}x{Height}@2x, {ContentType})",
                label, bytes.Length, width, height, contentType);

            return (bytes, contentType, width, height);
        }
    }
}
