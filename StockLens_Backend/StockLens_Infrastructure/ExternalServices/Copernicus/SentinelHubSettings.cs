using System;
using System.Collections.Generic;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public class SentinelHubSettings
    {
        public const string SectionName = "SentinelHub";

        public string TokenUrl { get; set; } = "https://identity.dataspace.copernicus.eu/auth/realms/CDSE/protocol/openid-connect/token";
        public string BaseUrl { get; set; } = "https://sh.dataspace.copernicus.eu";
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public int TimeoutSeconds { get; set; } = 120;
        public string DefaultSiteId { get; set; } = "reliance-jamnagar";

        /// <summary>
        /// Minimum valid daily observations (qa_value > 0.75) required in a calendar month for NO2 to count as valid.
        /// </summary>
        public int MinValidDaysPerMonth { get; set; } = 8;

        /// <summary>
        /// Minimum fraction (0..1) of SCL cloud/shadow/water-free pixels required in PlantCoreBoundingBox for a monthly FurnaceHeat reading to be valid (default 0.50).
        /// </summary>
        public double MinFurnaceHeatValidPixelRatio { get; set; } = 0.50;

        /// <summary>
        /// Minimum Sentinel-2 L2A B12 reflectance threshold for a pixel to qualify as a furnace/thermal hot pixel (default 0.50).
        /// </summary>
        public double FurnaceHeatB12Threshold { get; set; } = 0.50;

        /// <summary>
        /// Multiplier over the monthly valid-pixel scene median B12 in PlantCoreBoundingBox required alongside B12 threshold (default 1.5).
        /// </summary>
        public double FurnaceHeatMedianMultiplier { get; set; } = 1.5;

        /// <summary>
        /// Configurable list of monitored industrial sites.
        /// </summary>
        public List<IndustrialSiteConfig> Sites { get; set; } = new();
    }

    public class IndustrialSiteConfig
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string CompanySymbol { get; set; } = string.Empty;
        public string Sector { get; set; } = "Oil & Gas";
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Bounding box coordinates in WGS84 (CRS84): [minLon, minLat, maxLon, maxLat].
        /// </summary>
        public double[] BoundingBox { get; set; } = Array.Empty<double>();

        /// <summary>
        /// Tight bounding box tightly enclosing the core industrial furnaces/plant units inside BoundingBox.
        /// Used for secondary Sentinel-2 FurnaceHeat pixel counts when SecondarySignal = "FurnaceHeat".
        /// </summary>
        public double[]? PlantCoreBoundingBox { get; set; }

        /// <summary>
        /// Primary background/control bounding box (~15-20 km away with no major industry) in WGS84: [minLon, minLat, maxLon, maxLat].
        /// Used to subtract regional background NO2 from the site signal.
        /// </summary>
        public double[]? ControlBoundingBox { get; set; }

        /// <summary>
        /// Background/control bounding box of the same size as PlantCoreBoundingBox for FurnaceHeat comparison.
        /// </summary>
        public double[]? HeatControlBoundingBox { get; set; }

        /// <summary>
        /// UN/LOCODE or 5-digit port code for port/logistics sites (e.g. "INMUN" for Adani Mundra Port).
        /// </summary>
        public string? PortCode { get; set; }

        /// <summary>
        /// Optional wider maritime zone bounding box [minLon, minLat, maxLon, maxLat] for AIS VesselsInZone queries.
        /// </summary>
        public double[]? MaritimeZoneBoundingBox { get; set; }

        /// <summary>
        /// Optional list of anchor vessel MMSIs (e.g. permanently stationed port tugs) for ShipFinder VesselsNearby queries.
        /// </summary>
        public string[]? AnchorMmsis { get; set; }

        /// <summary>
        /// Secondary experimental signal for this site: "None" | "FurnaceHeat" (default "None").
        /// </summary>
        public string SecondarySignal { get; set; } = "None";

        /// <summary>
        /// Optional per-site B12 reflectance threshold for FurnaceHeat hot pixels (defaults to global setting or 0.5).
        /// </summary>
        public double? HotPixelB12Threshold { get; set; }

        /// <summary>
        /// Optional per-site minimum SCL-valid pixel ratio (0..1) for a usable Sentinel-2 date (defaults to global setting or 0.5).
        /// </summary>
        public double? MinValidPixelRatio { get; set; }

        public double[]? GetPrimaryControlBoundingBox()
        {
            return ControlBoundingBox != null && ControlBoundingBox.Length == 4
                ? ControlBoundingBox
                : null;
        }

        public double[] GetEffectivePlantCoreBoundingBox()
        {
            return PlantCoreBoundingBox != null && PlantCoreBoundingBox.Length == 4
                ? PlantCoreBoundingBox
                : BoundingBox;
        }

        public double[]? GetEffectiveHeatControlBoundingBox()
        {
            if (HeatControlBoundingBox != null && HeatControlBoundingBox.Length == 4)
                return HeatControlBoundingBox;
            return GetPrimaryControlBoundingBox();
        }

        public double GetEffectiveHotPixelB12Threshold(SentinelHubSettings settings)
        {
            if (HotPixelB12Threshold.HasValue && HotPixelB12Threshold.Value > 0)
                return HotPixelB12Threshold.Value;
            return settings.FurnaceHeatB12Threshold > 0 ? settings.FurnaceHeatB12Threshold : 0.50;
        }

        public double GetEffectiveMinValidPixelRatio(SentinelHubSettings settings)
        {
            if (MinValidPixelRatio.HasValue && MinValidPixelRatio.Value > 0)
                return MinValidPixelRatio.Value;
            return settings.MinFurnaceHeatValidPixelRatio > 0 ? settings.MinFurnaceHeatValidPixelRatio : 0.50;
        }

        public bool HasFurnaceHeatSecondarySignal()
            => string.Equals(SecondarySignal?.Trim(), "FurnaceHeat", StringComparison.OrdinalIgnoreCase);

        public double? CenterLon { get; set; }
        public double? CenterLat { get; set; }
        public double? Zoom { get; set; }
        public int ImageDaysBack { get; set; } = 90;
        public int MaxCloudCoverage { get; set; } = 20;
        public int ImageWidth { get; set; } = 512;
        public int ImageHeight { get; set; } = 512;
    }
}
