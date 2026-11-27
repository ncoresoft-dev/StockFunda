// DEV ONLY – feasibility investigation artefact.
// Route: GET /api/satellite/dev/furnace-feasibility
// Enabled only when ASPNETCORE_ENVIRONMENT=Development.

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_API.Controllers
{
    /// <summary>
    /// DEV-ONLY: Sentinel-2 L2A SWIR hot-pixel feasibility investigation for Tata Steel Kalinganagar.
    /// Enabled only in Development.
    /// </summary>
    [ApiController]
    [Route("api/satellite/dev")]
    [Produces("application/json")]
    [ApiExplorerSettings(GroupName = "dev")]
    public class DevFurnaceFeasibilityController : ControllerBase
    {
        private readonly ISentinelHubClient _sentinel;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<DevFurnaceFeasibilityController> _logger;

        // Default tight PlantCoreBoundingBox: [85.992, 20.968, 86.022, 21.002]
        // Tata Steel Kalinganagar sits in the right-centre of [85.955, 20.965, 86.025, 21.025]
        // (plant centroid ~20.9704°N, 86.0152°E). This 0.030° lon x 0.034° lat (~3.1 x 3.8 km)
        // box isolates the blast furnaces, sinter plant, SMS, and coke ovens while excluding
        // surrounding township, hills, and forest to the west/north.
        private static readonly double[] DefaultPlantBox = { 85.992, 20.968, 86.022, 21.002 };

        // Default ControlBoundingBox of identical size (0.030° x 0.034°): [86.145, 20.900, 86.175, 20.934]
        // Located ~17 km east-southeast of the plant over rural agricultural land (paddy fields / scrub),
        // away from heavy industry and major water bodies.
        private static readonly double[] DefaultControlBox = { 86.145, 20.900, 86.175, 20.934 };

        public DevFurnaceFeasibilityController(
            ISentinelHubClient sentinel,
            IWebHostEnvironment env,
            ILogger<DevFurnaceFeasibilityController> logger)
        {
            _sentinel = sentinel;
            _env = env;
            _logger = logger;
        }

        [HttpGet("furnace-feasibility")]
        [ProducesResponseType(typeof(FeasibilityResult), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> RunFeasibility(
            [FromQuery] double? plantMinLon = null,
            [FromQuery] double? plantMinLat = null,
            [FromQuery] double? plantMaxLon = null,
            [FromQuery] double? plantMaxLat = null,
            [FromQuery] double? controlMinLon = null,
            [FromQuery] double? controlMinLat = null,
            [FromQuery] double? controlMaxLon = null,
            [FromQuery] double? controlMaxLat = null,
            CancellationToken cancellationToken = default)
        {
            if (!_env.IsDevelopment())
            {
                _logger.LogWarning("[DevFurnaceFeasibility] Access attempted outside Development environment.");
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { error = "This endpoint is only available in the Development environment." });
            }

            if (_sentinel is not SentinelHubClient concreteClient)
            {
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { error = "ISentinelHubClient is not backed by SentinelHubClient." });
            }

            double[] plantBox = ResolveBox(plantMinLon, plantMinLat, plantMaxLon, plantMaxLat, DefaultPlantBox);
            double[] controlBox = ResolveBox(controlMinLon, controlMinLat, controlMaxLon, controlMaxLat, DefaultControlBox);

            if (plantBox.Length != 4 || controlBox.Length != 4)
            {
                return BadRequest(new { error = "Each bbox must provide either all 4 query params (MinLon, MinLat, MaxLon, MaxLat) or none to use defaults." });
            }

            var outputFolder = Path.Combine(_env.ContentRootPath, "dev_furnace_feasibility");

            _logger.LogInformation(
                "[DevFurnaceFeasibility] Starting feasibility check. Plant=[{P}] Control=[{C}] OutputFolder={F}",
                string.Join(",", plantBox), string.Join(",", controlBox), outputFolder);

            try
            {
                var result = await concreteClient.RunFurnaceFeasibilityAsync(
                    plantBox,
                    controlBox,
                    outputFolder,
                    cancellationToken);

                _logger.LogInformation(
                    "[DevFurnaceFeasibility] Completed. Verdict={V} Calls={C} Elapsed={E}s",
                    result.Verdict, result.CopernicusCallCount, result.TotalElapsedSeconds);
                _logger.LogInformation("[DevFurnaceFeasibility] Report:\n{R}", result.ShortReport);

                return Ok(result);
            }
            catch (SentinelHubAuthException ex)
            {
                _logger.LogError(ex, "[DevFurnaceFeasibility] Copernicus authentication failed.");
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { error = "Copernicus authentication failed.", detail = ex.Message });
            }
            catch (SentinelHubStatisticalException ex)
            {
                _logger.LogError(ex, "[DevFurnaceFeasibility] Copernicus Statistical API error.");
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { error = "Copernicus Statistical API error.", detail = ex.Message });
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "[DevFurnaceFeasibility] Unexpected error.");
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { error = "Unexpected error during feasibility run.", detail = ex.Message });
            }
        }

        private static double[] ResolveBox(
            double? minLon, double? minLat, double? maxLon, double? maxLat,
            double[] defaultBox)
        {
            int provided = (minLon.HasValue ? 1 : 0) + (minLat.HasValue ? 1 : 0) +
                           (maxLon.HasValue ? 1 : 0) + (maxLat.HasValue ? 1 : 0);
            if (provided == 0) return defaultBox;
            if (provided == 4) return new[] { minLon!.Value, minLat!.Value, maxLon!.Value, maxLat!.Value };
            return Array.Empty<double>();
        }
    }
}
