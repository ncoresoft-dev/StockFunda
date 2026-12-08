using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using StockLens_Infrastructure.ExternalServices.Mapbox;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_API.Controllers
{
    [ApiController]
    [Route("api/satellite")]
    [Produces("application/json")]
    public class SatelliteDataController : ControllerBase
    {
        private readonly ISatelliteDataService _satelliteDataService;
        private readonly ISatelliteSyncManager _syncManager;
        private readonly MapboxSettings _mapboxSettings;
        private readonly ILogger<SatelliteDataController> _logger;

        public SatelliteDataController(
            ISatelliteDataService satelliteDataService,
            ISatelliteSyncManager syncManager,
            IOptions<MapboxSettings> mapboxSettings,
            ILogger<SatelliteDataController> logger)
        {
            _satelliteDataService = satelliteDataService;
            _syncManager = syncManager;
            _mapboxSettings = mapboxSettings.Value;
            _logger = logger;
        }

        /// <summary>
        /// Returns public client configuration (such as the Mapbox public access token) for the interactive satellite map.
        /// </summary>
        [HttpGet("config")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        public IActionResult GetClientConfig()
        {
            return Ok(new
            {
                mapboxToken = (_mapboxSettings.AccessToken ?? string.Empty).Trim()
            });
        }

        /// <summary>
        /// Retrieves the list of monitored industrial sites, optionally filtered by sector.
        /// </summary>
        [HttpGet("sites")]
        [ProducesResponseType(typeof(IReadOnlyList<IndustrialSiteDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetSites(
            [FromQuery] string? sector = null,
            CancellationToken cancellationToken = default)
        {
            var sites = await _satelliteDataService.GetConfiguredSitesAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(sector))
            {
                var filter = sector.Trim();
                sites = sites
                    .Where(s => string.Equals(s.Sector, filter, StringComparison.OrdinalIgnoreCase) ||
                                s.Sector.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            return Ok(sites);
        }

        /// <summary>
        /// Retrieves complete satellite dashboard payload (site details, recent image, and 24-month NO2 overlay series).
        /// Automatically starts or joins background sync when months are missing.
        /// </summary>
        [HttpGet("activity")]
        [ProducesResponseType(typeof(SatelliteActivityDashboardDto), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetSiteActivity(
            [FromQuery] string? siteId = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await _satelliteDataService.GetSiteActivityDashboardAsync(siteId, refresh, cancellationToken);
                return Ok(result);
            }
            catch (SentinelHubAuthException ex)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { error = "CopernicusAuthenticationFailed", message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { error = "CopernicusCredentialsMissing", message = ex.Message });
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "CopernicusRateLimitExceeded", message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error fetching satellite activity");
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    error = "InternalError",
                    message = "An unexpected error occurred while processing satellite data: " + ex.Message
                });
            }
        }

        [HttpGet("image")]
        [ProducesResponseType(typeof(SatelliteImageDto), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetRecentImage(
            [FromQuery] string? siteId = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var imageDto = await _satelliteDataService.GetRecentSatelliteImageAsync(siteId, refresh, cancellationToken);
                return Ok(imageDto);
            }
            catch (InvalidOperationException ex)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { error = "MapboxTokenMissing", message = ex.Message });
            }
            catch (HttpRequestException ex)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new { error = "MapboxApiError", message = ex.Message });
            }
            catch (Exception ex)
            {
                return StatusCode(StatusCodes.Status500InternalServerError, new { error = "InternalError", message = ex.Message });
            }
        }

        [HttpGet("image/raw")]
        [Produces("image/png", "image/jpeg")]
        public async Task<IActionResult> GetRawImage(
            [FromQuery] string? siteId = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var (bytes, contentType) = await _satelliteDataService.GetRawSatelliteImageAsync(siteId, refresh, cancellationToken);
                return File(bytes, contentType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to stream raw satellite image");
                return StatusCode(StatusCodes.Status502BadGateway, new { error = "Failed to stream image", message = ex.Message });
            }
        }

        /// <summary>
        /// Retrieves the 12-month NO2 YoY Overlay series built from the 24-month window in SQL Server.
        /// Automatically starts or joins background sync when months are missing.
        /// </summary>
        [HttpGet("no2-series")]
        [ProducesResponseType(typeof(MonthlyNo2SeriesDto), StatusCodes.Status200OK)]
        public Task<IActionResult> GetNo2Series(
            [FromQuery] string? siteId = null,
            [FromQuery] int? months = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            return ExecuteCopernicusSeriesAsync(() =>
                _satelliteDataService.GetMonthlyNo2SeriesAsync(siteId, months, refresh, cancellationToken));
        }

        /// <summary>
        /// Retrieves the 12-month Sentinel-2 L2A SWIR B12 Furnace Heat overlay series for Steel/Metals sites.
        /// Fetches missing months in 12-month chunks (up to 3 in parallel) and caches closed months in SQL Server.
        /// </summary>
        [HttpGet("furnace-heat-series")]
        [ProducesResponseType(typeof(FurnaceHeatSeriesDto), StatusCodes.Status200OK)]
        public Task<IActionResult> GetFurnaceHeatSeries(
            [FromQuery] string? siteId = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            return ExecuteCopernicusSeriesAsync(() =>
                _satelliteDataService.GetMonthlyFurnaceHeatSeriesAsync(siteId, refresh, cancellationToken));
        }

        private async Task<IActionResult> ExecuteCopernicusSeriesAsync<T>(Func<Task<T>> action)
        {
            try
            {
                var series = await action();
                return Ok(series);
            }
            catch (SentinelHubAuthException ex)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { error = "CopernicusAuthenticationFailed", message = ex.Message });
            }
            catch (SentinelHubStatisticalException ex)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new { error = "SentinelHubStatisticalError", message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { error = "CopernicusCredentialsMissing", message = ex.Message });
            }
            catch (Exception ex)
            {
                return StatusCode(StatusCodes.Status500InternalServerError, new { error = "InternalError", message = ex.Message });
            }
        }
        /// </summary>
        [HttpPost("sites/{siteId}/sync")]
        [ProducesResponseType(typeof(SatelliteSyncStatusDto), StatusCodes.Status202Accepted)]
        public async Task<IActionResult> StartSiteSync(
            string siteId,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            var status = await _syncManager.StartSyncAsync(siteId, refresh, cancellationToken);
            return Accepted(status);
        }

        /// <summary>
        /// Returns live background sync progress and state (Ready, Syncing, Partial) for a site.
        /// </summary>
        [HttpGet("sync-status")]
        [ProducesResponseType(typeof(SatelliteSyncStatusDto), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetSyncStatus(
            [FromQuery] string siteId = "reliance-jamnagar",
            CancellationToken cancellationToken = default)
        {
            var status = await _syncManager.GetSyncStatusAsync(siteId, cancellationToken);
            return Ok(status);
        }

        [HttpGet("sites/{siteId}/export")]
        [ProducesResponseType(typeof(SatelliteSiteExportDto), StatusCodes.Status200OK)]
        public async Task<IActionResult> ExportSiteData(
            string siteId,
            CancellationToken cancellationToken = default)
        {
            var export = await _satelliteDataService.ExportSiteDataAsync(siteId, cancellationToken);
            return Ok(export);
        }

        [HttpPost("sites/import")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        public async Task<IActionResult> ImportSiteData(
            [FromBody] SatelliteSiteExportDto payload,
            CancellationToken cancellationToken = default)
        {
            var count = await _satelliteDataService.ImportSiteDataAsync(payload, cancellationToken);
            return Ok(new { importedRows = count, siteId = payload.SiteId });
        }

        [HttpGet("detection")]
        [ProducesResponseType(typeof(SatelliteDetectionResponseDto), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetFacilityDetection(
            [FromQuery] string? siteId = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await _satelliteDataService.GetFacilityDetectionAsync(siteId, refresh, cancellationToken);
                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to perform facility object detection for site {SiteId}", siteId);
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    error = "DetectionFailed",
                    message = $"Facility object detection failed: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// Retrieves live maritime vessel traffic (inbound arrivals, berthed, anchored, and zone-passing ships) for port sites via ShipFinder AIS.
        /// </summary>
        [HttpGet("port-traffic")]
        [ProducesResponseType(typeof(PortMaritimeTrafficDto), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetPortTraffic(
            [FromQuery] string? siteId = null,
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await _satelliteDataService.GetPortMaritimeTrafficAsync(siteId, refresh, cancellationToken);
                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch port maritime traffic for site {SiteId}", siteId);
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    error = "PortTrafficFailed",
                    message = $"Failed to fetch port maritime traffic: {ex.Message}"
                });
            }
        }
    }
}
