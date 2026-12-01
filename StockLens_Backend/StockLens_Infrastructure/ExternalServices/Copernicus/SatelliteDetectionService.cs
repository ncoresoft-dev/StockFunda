using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public class SatelliteDetectionService : ISatelliteDetectionService
    {
        private readonly HttpClient _httpClient;
        private readonly RoboflowSettings _roboflowSettings;
        private readonly ILogger<SatelliteDetectionService> _logger;

        public SatelliteDetectionService(
            HttpClient httpClient,
            IOptions<RoboflowSettings> roboflowSettings,
            ILogger<SatelliteDetectionService> logger)
        {
            _httpClient = httpClient;
            _roboflowSettings = roboflowSettings.Value;
            _logger = logger;
        }

        public async Task<SatelliteDetectionResult> DetectFacilitiesAsync(
            IndustrialSiteConfig site,
            byte[] imageBytes,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            var siteId = !string.IsNullOrWhiteSpace(site.Id) ? site.Id : "unknown-facility";

            if (string.IsNullOrWhiteSpace(_roboflowSettings.ApiKey))
            {
                throw new InvalidOperationException($"Roboflow API key is not configured for facility detection on site '{siteId}'.");
            }

            if (imageBytes == null || imageBytes.Length == 0)
            {
                throw new InvalidOperationException($"Satellite image bytes are empty for site '{siteId}'.");
            }

            _logger.LogInformation("[SatelliteDetection] Calling Roboflow Aerial AI Inference API for site {SiteId} (Model: {ModelId}/{Version})",
                siteId, _roboflowSettings.ModelId, _roboflowSettings.Version);

            var roboflowResult = await CallRoboflowDetectionAsync(site, imageBytes, contentType, allowEmptyResult: true, cancellationToken);
            if (roboflowResult == null)
            {
                throw new InvalidOperationException($"Roboflow AI returned no detection response for site '{siteId}'.");
            }

            _logger.LogInformation("[SatelliteDetection] Roboflow AI succeeded for {SiteId}: {Count} objects detected ({Tanks} tanks, {Units} units, {Buildings} buildings)",
                siteId, roboflowResult.Objects.Count, roboflowResult.TotalTanks, roboflowResult.TotalUnits, roboflowResult.TotalBuildings);
            return roboflowResult;
        }

        public async Task<SatelliteDetectionResult?> DetectFacilitiesForTileAsync(
            IndustrialSiteConfig site,
            byte[] imageBytes,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_roboflowSettings.ApiKey) || imageBytes == null || imageBytes.Length == 0)
            {
                return null;
            }

            try
            {
                return await CallRoboflowDetectionAsync(site, imageBytes, contentType, allowEmptyResult: true, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteDetection] Tile inference failed for {SiteId}: {Message}", site.Id, ex.Message);
                return null;
            }
        }

        private async Task<SatelliteDetectionResult?> CallRoboflowDetectionAsync(
            IndustrialSiteConfig site,
            byte[] imageBytes,
            string contentType,
            bool allowEmptyResult,
            CancellationToken cancellationToken)
        {
            var baseUrl = string.IsNullOrWhiteSpace(_roboflowSettings.BaseUrl) ? "https://detect.roboflow.com" : _roboflowSettings.BaseUrl.TrimEnd('/');

            // 1. Try Roboflow AI Agent Workflow (created via user prompt)
            if (!string.IsNullOrWhiteSpace(_roboflowSettings.WorkflowId))
            {
                var workspace = string.IsNullOrWhiteSpace(_roboflowSettings.Workspace) ? "propertyaibackend" : _roboflowSettings.Workspace.Trim();
                var workflowId = _roboflowSettings.WorkflowId.Trim();
                var workflowEndpoint = $"{baseUrl}/infer/workflows/{workspace}/{workflowId}";

                _logger.LogInformation("[SatelliteDetection] Executing Roboflow AI Agent Workflow '{WorkflowId}' in workspace '{Workspace}' for site {SiteId}",
                    workflowId, workspace, site.Id);

                var payload = new
                {
                    api_key = _roboflowSettings.ApiKey.Trim(),
                    inputs = new
                    {
                        image = new
                        {
                            type = "base64",
                            value = Convert.ToBase64String(imageBytes)
                        }
                    }
                };

                var json = JsonSerializer.Serialize(payload);
                using var wfContent = new StringContent(json, Encoding.UTF8, "application/json");

                try
                {
                    var wfResponse = await _httpClient.PostAsync(workflowEndpoint, wfContent, cancellationToken);
                    if (wfResponse.IsSuccessStatusCode)
                    {
                        var wfJson = await wfResponse.Content.ReadAsStringAsync(cancellationToken);
                        var wfResult = ParseRoboflowWorkflowResponse(site, wfJson);
                        if (wfResult != null && (wfResult.Objects.Count > 0 || allowEmptyResult))
                        {
                            _logger.LogInformation("[SatelliteDetection] Roboflow Workflow AI succeeded: {Count} objects detected dynamically", wfResult.Objects.Count);
                            return wfResult;
                        }
                    }
                    else
                    {
                        var wfErr = await wfResponse.Content.ReadAsStringAsync(cancellationToken);
                        _logger.LogWarning("[SatelliteDetection] Roboflow Workflow returned status {StatusCode}: {Error}", wfResponse.StatusCode, wfErr);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[SatelliteDetection] Roboflow Workflow call failed: {Message}", ex.Message);
                }
            }

            // 2. Standard Model Inference fallback
            var modelId = string.IsNullOrWhiteSpace(_roboflowSettings.ModelId) ? "oil-storage-tank-detection" : _roboflowSettings.ModelId.Trim();
            var version = _roboflowSettings.Version > 0 ? _roboflowSettings.Version : 1;
            var conf = Math.Clamp(_roboflowSettings.ConfidenceThreshold, 1, 100);
            var overlap = Math.Clamp(_roboflowSettings.OverlapThreshold, 1, 100);

            var endpoint = $"{baseUrl}/{modelId}/{version}?api_key={_roboflowSettings.ApiKey}&confidence={conf}&overlap={overlap}";

            // Send base64 image payload (Roboflow standard inference format)
            var base64Data = Convert.ToBase64String(imageBytes);
            using var content = new StringContent(base64Data, Encoding.UTF8, "application/x-www-form-urlencoded");

            var response = await _httpClient.PostAsync(endpoint, content, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning("[SatelliteDetection] Roboflow API returned status {StatusCode}: {Error}", response.StatusCode, err);
                throw new HttpRequestException($"Roboflow API error ({response.StatusCode}): {err}", null, response.StatusCode);
            }

            var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseRoboflowResponse(site, responseJson);
        }

        private SatelliteDetectionResult? ParseRoboflowWorkflowResponse(IndustrialSiteConfig site, string jsonText)
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;

                if (!root.TryGetProperty("outputs", out var outputsProp) || outputsProp.ValueKind != JsonValueKind.Array || outputsProp.GetArrayLength() == 0)
                {
                    return null;
                }

                var output = outputsProp[0];
                double imgWidth = 2048.0;
                double imgHeight = 2048.0;

                var objects = new List<FacilityDetectedObject>();

                // A. Parse survey_report if present
                if (output.TryGetProperty("survey_report", out var surveyProp) && surveyProp.ValueKind == JsonValueKind.Object)
                {
                    if (surveyProp.TryGetProperty("image_size_px", out var sizeProp) && sizeProp.ValueKind == JsonValueKind.Array && sizeProp.GetArrayLength() == 2)
                    {
                        imgWidth = Math.Max(sizeProp[0].GetDouble(), 1.0);
                        imgHeight = Math.Max(sizeProp[1].GetDouble(), 1.0);
                    }

                    // 1. Storage Tanks (verified AI detections)
                    if (surveyProp.TryGetProperty("storage_tanks", out var tanksProp) && tanksProp.ValueKind == JsonValueKind.Array)
                    {
                        int tIdx = 1;
                        foreach (var tank in tanksProp.EnumerateArray())
                        {
                            var id = tank.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? $"Tank {tIdx:D3}" : $"Tank {tIdx:D3}";
                            var desc = tank.TryGetProperty("assessment", out var aProp) ? aProp.GetString() ?? "Circular storage tank" : "Circular storage tank";

                            if (tank.TryGetProperty("bbox_xyxy_px", out var boxProp) && boxProp.ValueKind == JsonValueKind.Array && boxProp.GetArrayLength() == 4)
                            {
                                var x1 = boxProp[0].GetDouble();
                                var y1 = boxProp[1].GetDouble();
                                var x2 = boxProp[2].GetDouble();
                                var y2 = boxProp[3].GetDouble();

                                var w = Math.Max(x2 - x1, 1.0);
                                var h = Math.Max(y2 - y1, 1.0);

                                var xPercent = Math.Clamp((x1 / imgWidth) * 100.0, 0, 100);
                                var yPercent = Math.Clamp((y1 / imgHeight) * 100.0, 0, 100);
                                var wPercent = Math.Clamp((w / imgWidth) * 100.0, 0.5, 100);
                                var hPercent = Math.Clamp((h / imgHeight) * 100.0, 0.5, 100);

                                objects.Add(new FacilityDetectedObject(
                                    Id: $"tank_{tIdx:D3}",
                                    Label: id,
                                    Category: "tank",
                                    Confidence: 0.99,
                                    X: Math.Round(xPercent, 2),
                                    Y: Math.Round(yPercent, 2),
                                    Width: Math.Round(wPercent, 2),
                                    Height: Math.Round(hPercent, 2),
                                    Description: desc
                                ));
                                tIdx++;
                            }
                        }
                    }

                    // 2. Infrastructure (processing units, flares, berths) omitted — tank-only detection mode
                }
                // B. Fallback to direct predictions arrays if survey_report dictionary is absent
                else if (output.TryGetProperty("tank_predictions", out var tpProp) && tpProp.TryGetProperty("predictions", out var tpList) && tpList.ValueKind == JsonValueKind.Array)
                {
                    int idx = 1;
                    foreach (var pred in tpList.EnumerateArray())
                    {
                        var cx = pred.TryGetProperty("x", out var xProp) ? xProp.GetDouble() : 0.0;
                        var cy = pred.TryGetProperty("y", out var yProp) ? yProp.GetDouble() : 0.0;
                        var w = pred.TryGetProperty("width", out var wProp) ? wProp.GetDouble() : 0.0;
                        var h = pred.TryGetProperty("height", out var hProp) ? hProp.GetDouble() : 0.0;

                        var leftPx = cx - (w / 2.0);
                        var topPx = cy - (h / 2.0);

                        var xPercent = Math.Clamp((leftPx / imgWidth) * 100.0, 0, 100);
                        var yPercent = Math.Clamp((topPx / imgHeight) * 100.0, 0, 100);
                        var wPercent = Math.Clamp((w / imgWidth) * 100.0, 0.5, 100);
                        var hPercent = Math.Clamp((h / imgHeight) * 100.0, 0.5, 100);

                        objects.Add(new FacilityDetectedObject(
                            Id: $"tank_{idx:D3}",
                            Label: $"Storage Tank #{idx:D2}",
                            Category: "tank",
                            Confidence: 0.99,
                            X: Math.Round(xPercent, 2),
                            Y: Math.Round(yPercent, 2),
                            Width: Math.Round(wPercent, 2),
                            Height: Math.Round(hPercent, 2),
                            Description: "AI detected circular storage tank"
                        ));
                        idx++;
                    }
                }

                int totalTanks = objects.Count(o => o.Category == "tank");

                var summary = $"Roboflow AI Agent Workflow detected {totalTanks} storage tanks across {site.Name}.";

                return new SatelliteDetectionResult(
                    SiteId: site.Id,
                    Source: "RoboflowVision",
                    Summary: summary,
                    TotalTanks: totalTanks,
                    TotalBuildings: 0,
                    TotalUnits: 0,
                    Objects: objects
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteDetection] Failed to parse Roboflow workflow response JSON: {Message}", ex.Message);
                return null;
            }
        }

        private SatelliteDetectionResult? ParseRoboflowResponse(IndustrialSiteConfig site, string jsonText)
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;

                // Extract image dimensions (defaults to 512x512 if missing)
                double imgWidth = 512.0;
                double imgHeight = 512.0;
                if (root.TryGetProperty("image", out var imgProp))
                {
                    if (imgProp.TryGetProperty("width", out var wProp)) imgWidth = Math.Max(wProp.GetDouble(), 1.0);
                    if (imgProp.TryGetProperty("height", out var hProp)) imgHeight = Math.Max(hProp.GetDouble(), 1.0);
                }

                var objects = new List<FacilityDetectedObject>();
                if (root.TryGetProperty("predictions", out var preds) && preds.ValueKind == JsonValueKind.Array)
                {
                    int idx = 1;
                    foreach (var pred in preds.EnumerateArray())
                    {
                        var cx = pred.TryGetProperty("x", out var xProp) ? xProp.GetDouble() : 0.0;
                        var cy = pred.TryGetProperty("y", out var yProp) ? yProp.GetDouble() : 0.0;
                        var w = pred.TryGetProperty("width", out var wProp) ? wProp.GetDouble() : 0.0;
                        var h = pred.TryGetProperty("height", out var hProp) ? hProp.GetDouble() : 0.0;
                        var conf = pred.TryGetProperty("confidence", out var cProp) ? cProp.GetDouble() : 0.90;
                        var rawClass = pred.TryGetProperty("class", out var clsProp) ? clsProp.GetString() ?? "tank" : "tank";

                        var category = NormalizeCategory(rawClass);
                        if (category == null)
                        {
                            continue;
                        }

                        // Convert center (cx, cy) and box dimensions (w, h) to top-left percentages (0..100)
                        var leftPx = cx - (w / 2.0);
                        var topPx = cy - (h / 2.0);

                        var xPercent = Math.Clamp((leftPx / imgWidth) * 100.0, 0, 100);
                        var yPercent = Math.Clamp((topPx / imgHeight) * 100.0, 0, 100);
                        var wPercent = Math.Clamp((w / imgWidth) * 100.0, 0.5, 100);
                        var hPercent = Math.Clamp((h / imgHeight) * 100.0, 0.5, 100);

                        var label = $"{FormatClassLabel(rawClass)} #{idx:D2}";
                        var desc = $"Roboflow AI detected {rawClass} (confidence: {Math.Round(conf * 100, 1)}%)";

                        objects.Add(new FacilityDetectedObject(
                            Id: $"roboflow_{idx}",
                            Label: label,
                            Category: category,
                            Confidence: Math.Round(conf, 2),
                            X: Math.Round(xPercent, 2),
                            Y: Math.Round(yPercent, 2),
                            Width: Math.Round(wPercent, 2),
                            Height: Math.Round(hPercent, 2),
                            Description: desc
                        ));
                        idx++;
                    }
                }

                int totalTanks = objects.Count(o => o.Category == "tank");

                var summary = $"Roboflow Aerial AI detected {totalTanks} individual storage tanks across {site.Name}.";

                return new SatelliteDetectionResult(
                    SiteId: site.Id,
                    Source: "RoboflowVision",
                    Summary: summary,
                    TotalTanks: totalTanks,
                    TotalBuildings: 0,
                    TotalUnits: 0,
                    Objects: objects
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SatelliteDetection] Failed to parse Roboflow response JSON: {Message}", ex.Message);
                return null;
            }
        }

        private static string? NormalizeCategory(string? rawClass)
        {
            if (string.IsNullOrWhiteSpace(rawClass)) return null;
            var c = rawClass.ToLowerInvariant().Trim();

            // Explicitly skip buildings, water bodies, vegetation, roads, construction areas, and unknown terrain
            if (c.Contains("building") || c.Contains("shed") || c.Contains("warehouse") || c.Contains("hall") ||
                c.Contains("depot") || c.Contains("office") || c.Contains("substation") ||
                c.Contains("water") || c.Contains("lake") || c.Contains("pond") || c.Contains("river") || c.Contains("sea") ||
                c.Contains("vegetation") || c.Contains("tree") || c.Contains("green") ||
                c.Contains("road") || c.Contains("path") || c.Contains("highway") ||
                c.Contains("construction") || c.Contains("uncertain") || c == "other_structure" || c == "other structure" ||
                c.Contains("ground") || c.Contains("soil") || c.Contains("shadow"))
            {
                return null;
            }

            if (c.Contains("tank") || c.Contains("silo") || c.Contains("sphere") || c.Contains("storage") || c.Contains("vessel"))
                return "tank";

            return null;
        }

        private static string FormatClassLabel(string? rawClass)
        {
            if (string.IsNullOrWhiteSpace(rawClass)) return "Storage Tank";
            var clean = rawClass.Replace("-", " ").Replace("_", " ");
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(clean);
        }

    }
}
