using System;

namespace StockLens_DataLayer.Entities
{
    /// <summary>
    /// Cached monthly Sentinel-5P atmospheric emission readings (NO2 &amp; SO2) for a monitored industrial site.
    /// Closed past months are persisted permanently to avoid re-consuming Copernicus Processing Units.
    /// </summary>
    public class SatelliteMonthlyEmission
    {
        public int Id { get; set; }

        /// <summary>
        /// Configured industrial site identifier (e.g., "reliance-jamnagar").
        /// </summary>
        public string SiteId { get; set; } = string.Empty;

        /// <summary>
        /// Stock ticker symbol associated with the facility (e.g., "RELIANCE").
        /// </summary>
        public string CompanySymbol { get; set; } = string.Empty;

        /// <summary>
        /// Year-month key in ISO format (e.g., "2026-10").
        /// </summary>
        public string Month { get; set; } = string.Empty;

        /// <summary>
        /// Human-readable month label (e.g., "Oct 2026").
        /// </summary>
        public string MonthLabel { get; set; } = string.Empty;

        public DateTime FromDateUtc { get; set; }
        public DateTime ToDateUtc { get; set; }

        // Sentinel-5P NO2 (Tropospheric column density)
        public double? MeanNo2 { get; set; }
        public double? MeanNo2Micromol { get; set; }
        public int No2SampleCount { get; set; }
        public bool HasValidNo2 { get; set; }
        public string No2Status { get; set; } = string.Empty;

        // Sentinel-5P SO2 (Total column density)
        public double? MeanSo2 { get; set; }
        public double? MeanSo2Micromol { get; set; }
        public int So2SampleCount { get; set; }
        public bool HasValidSo2 { get; set; }
        public string So2Status { get; set; } = string.Empty;

        // Sentinel-1 GRD C-Band SAR (All-weather / Monsoon-proof radar backscatter in dB)
        public double? MeanRadarVvDb { get; set; }
        public int RadarSampleCount { get; set; }
        public bool HasValidRadar { get; set; }

        // Sentinel-2 L2A Surface Analytics (Capex Built-Up Footprint % & SWIR Flare/Furnace Heat)
        public double? BuiltUpPercent { get; set; }
        public double? HeatIntensity { get; set; }
        public int Sentinel2SampleCount { get; set; }
        public bool HasValidSentinel2 { get; set; }

        /// <summary>
        /// True when the calendar month had ended before FetchedAtUtc, meaning the monthly aggregate is final.
        /// </summary>
        public bool IsMonthClosed { get; set; }

        /// <summary>
        /// UTC timestamp when this row was last fetched/updated from Copernicus CDSE.
        /// </summary>
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
