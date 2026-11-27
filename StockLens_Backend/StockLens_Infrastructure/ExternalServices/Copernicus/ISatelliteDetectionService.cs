using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public interface ISatelliteDetectionService
    {
        Task<SatelliteDetectionResult> DetectFacilitiesAsync(
            IndustrialSiteConfig site,
            byte[] imageBytes,
            string contentType,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Runs AI object detection on an individual zoomed map tile without falling back to full-site GIS survey coordinates.
        /// Returns null only if inference fails or Roboflow is unconfigured; returns empty Objects list when a tile legitimately has no structures.
        /// </summary>
        Task<SatelliteDetectionResult?> DetectFacilitiesForTileAsync(
            IndustrialSiteConfig site,
            byte[] imageBytes,
            string contentType,
            CancellationToken cancellationToken = default);
    }

    public record SatelliteDetectionResult(
        string SiteId,
        string Source, // "GeminiVision" | "GeoSurveyGIS"
        string Summary,
        int TotalTanks,
        int TotalBuildings,
        int TotalUnits,
        List<FacilityDetectedObject> Objects
    );

    public record FacilityDetectedObject(
        string Id,
        string Label,
        string Category, // "tank" | "building" | "unit" | "berth" | "flare"
        double Confidence,
        double X,      // Left percentage (0 to 100)
        double Y,      // Top percentage (0 to 100)
        double Width,  // Width percentage (0 to 100)
        double Height, // Height percentage (0 to 100)
        string? Description
    );
}
