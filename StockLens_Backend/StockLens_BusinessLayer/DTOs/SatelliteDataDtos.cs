using System;
using System.Collections.Generic;

namespace StockLens_BusinessLayer.DTOs
{
    public class IndustrialSiteDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string CompanySymbol { get; set; } = string.Empty;
        public string Sector { get; set; } = "Oil & Gas";
        public string Description { get; set; } = string.Empty;
        public double[] BoundingBox { get; set; } = Array.Empty<double>();
        public double[]? PlantCoreBoundingBox { get; set; }
        public double[]? ControlBoundingBox { get; set; }
        public string? PortCode { get; set; }
        public double[]? MaritimeZoneBoundingBox { get; set; }
        public string SecondarySignal { get; set; } = "None";
        public double? CenterLon { get; set; }
        public double? CenterLat { get; set; }
        public double? Zoom { get; set; }
        public int ImageDaysBack { get; set; } = 90;
        public int MaxCloudCoverage { get; set; } = 20;
    }

    public class SatelliteImageDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string ImageDataUrl { get; set; } = string.Empty;
        public string ContentType { get; set; } = "image/png";
        public string SensorType { get; set; } = "Sentinel-2 L2A (10m)";
        public string AcquiredFrom { get; set; } = string.Empty;
        public string AcquiredTo { get; set; } = string.Empty;
        public int CloudCoverage { get; set; } = 20;
        public double[] BoundingBox { get; set; } = Array.Empty<double>();
        public int Width { get; set; } = 512;
        public int Height { get; set; } = 512;
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class SatelliteSeriesProgressDto
    {
        public string SeriesKey { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int MonthsDone { get; set; }
        public int MonthsTotal { get; set; }
    }

    public class SatelliteSyncStatusDto
    {
        public string SiteId { get; set; } = string.Empty;
        /// <summary>
        /// "Ready" | "Syncing" | "Partial"
        /// </summary>
        public string State { get; set; } = "Ready";
        public int MonthsDone { get; set; }
        public int MonthsTotal { get; set; }
        public long? ElapsedMs { get; set; }
        public int? CopernicusCalls { get; set; }
        public double? EstimatedProcessingUnits { get; set; }
        public string? LastError { get; set; }
        public DateTime? StartedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public List<SatelliteSeriesProgressDto> SeriesProgress { get; set; } = new();
    }

    public class MonthlyNo2PointDto
    {
        // This-year (most recent 12 complete months) fields
        public string Month { get; set; } = string.Empty;
        public string MonthLabel { get; set; } = string.Empty;
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public double? MeanNo2 { get; set; }
        public double? MeanNo2Micromol { get; set; }
        public double? ControlNo2Micromol { get; set; }
        public double? SiteSignalMicromol { get; set; }
        public int ValidDaysCount { get; set; }
        public int ControlValidDaysCount { get; set; }
        public int SampleCount { get; set; }
        public bool HasValidData { get; set; }
        public bool IsMonsoonCloudGap { get; set; }
        public bool IsUnreliable { get; set; }
        public string? UnreliableReason { get; set; }
        public string Status { get; set; } = string.Empty;
        public bool IsMonthClosed { get; set; }
        public DateTime? FetchedAtUtc { get; set; }

        // Paired reference year (same calendar month 1 year earlier) fields
        public string? LastYearMonth { get; set; }
        public string? LastYearMonthLabel { get; set; }
        public double? LastYearMeanNo2Micromol { get; set; }
        public double? LastYearControlNo2Micromol { get; set; }
        public double? LastYearSiteSignalMicromol { get; set; }
        public int LastYearValidDaysCount { get; set; }
        public int LastYearControlValidDaysCount { get; set; }
        public bool LastYearHasValidData { get; set; }
        public bool LastYearIsUnreliable { get; set; }
        public string? LastYearUnreliableReason { get; set; }

        /// <summary>
        /// Percentage difference between this year and last year when BOTH years have valid, reliable signal.
        /// </summary>
        public double? DiffPercent { get; set; }
    }

    public class PlantActivitySignalDto
    {
        /// <summary>
        /// "Higher" | "Similar" | "Lower" | "InsufficientData" | "Unavailable"
        /// </summary>
        public string Level { get; set; } = "InsufficientData";
        public string Sector { get; set; } = "Oil & Gas";
        /// <summary>
        /// "Higher than last year" | "Similar to last year" | "Lower than last year" | "Not enough reliable data to compare"
        /// </summary>
        public string Label { get; set; } = "Not enough reliable data to compare";
        /// <summary>
        /// Plain-English period breakdown e.g. "Dec-Mar about 20% higher; Apr-Jun about the same; Jul-Aug no data".
        /// </summary>
        public string Summary { get; set; } = string.Empty;
        /// <summary>
        /// e.g. "Based on 3 months"
        /// </summary>
        public string BasedOnMonthsText { get; set; } = "Based on 0 months";
        public int ComparedMonthsCount { get; set; }
        public double? AvgThisYearMicromol { get; set; }
        public double? AvgLastYearMicromol { get; set; }
        public double? DiffPercent { get; set; }
        public string DataSource { get; set; } = "DatabaseCache";
    }

    public class MonthlyNo2SeriesDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string CompanySymbol { get; set; } = string.Empty;
        public string Sector { get; set; } = "Oil & Gas";
        public double[] BoundingBox { get; set; } = Array.Empty<double>();
        public double[]? ControlBoundingBox { get; set; }
        public bool UsesBackgroundSubtraction { get; set; }
        public int MinValidDaysPerMonth { get; set; } = 8;
        public double? ControlP90Micromol { get; set; }
        public int PairedReliableMonths { get; set; }
        public string Unit { get; set; } = "mol/m²";
        public string DisplayUnit { get; set; } = "µmol/m²";
        public int TotalMonths { get; set; }
        public int ValidMonths { get; set; }
        public SatelliteSyncStatusDto? SyncStatus { get; set; }
        public PlantActivitySignalDto? ActivitySignal { get; set; }
        public List<MonthlyNo2PointDto> Points { get; set; } = new();
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class MonthlyFurnaceHeatPointDto
    {
        public string Month { get; set; } = string.Empty;
        public string MonthLabel { get; set; } = string.Empty;
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public int? HotPixelCount { get; set; }
        public int? ControlHotPixelCount { get; set; }
        public int UsableDateCount { get; set; }
        public int ControlUsableDateCount { get; set; }
        public double? ValidPixelRatio { get; set; }
        public double? ValidPixelPercent { get; set; }
        public double? MeanHotPixelB12 { get; set; }
        public bool HasValidData { get; set; }
        public bool IsMonsoonCloudGap { get; set; }
        public bool IsUnreliable { get; set; }
        public string? UnreliableReason { get; set; }
        public string Status { get; set; } = string.Empty;

        public string? LastYearMonth { get; set; }
        public string? LastYearMonthLabel { get; set; }
        public int? LastYearHotPixelCount { get; set; }
        public int? LastYearControlHotPixelCount { get; set; }
        public int LastYearUsableDateCount { get; set; }
        public double? LastYearValidPixelRatio { get; set; }
        public double? LastYearValidPixelPercent { get; set; }
        public double? LastYearMeanHotPixelB12 { get; set; }
        public bool LastYearHasValidData { get; set; }
        public bool LastYearIsUnreliable { get; set; }
        public double? DiffPercent { get; set; }
    }

    public class FurnaceHeatSeriesDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string CompanySymbol { get; set; } = string.Empty;
        public string Sector { get; set; } = "Steel/Metals";
        public string SecondarySignal { get; set; } = "None";
        public double[] PlantCoreBoundingBox { get; set; } = Array.Empty<double>();
        public double[]? HeatControlBoundingBox { get; set; }
        public double MinValidPixelRatio { get; set; } = 0.50;
        public double B12Threshold { get; set; } = 0.50;
        public double MedianMultiplier { get; set; } = 1.5;
        public int PairedValidMonths { get; set; }
        public int TotalMonths { get; set; }
        public int ValidMonths { get; set; }
        public SatelliteSyncStatusDto? SyncStatus { get; set; }
        public PlantActivitySignalDto? ActivitySignal { get; set; }
        public List<MonthlyFurnaceHeatPointDto> Points { get; set; } = new();
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class DetectedFacilityObjectDto
    {
        public string Id { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty; // "tank"
        public double Confidence { get; set; } = 0.95;
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public string? Description { get; set; }
    }

    public class SatelliteDetectionResponseDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string Source { get; set; } = "RoboflowVision";
        public string Summary { get; set; } = string.Empty;
        public int TotalTanks { get; set; }
        public int TotalBuildings { get; set; }
        public int TotalUnits { get; set; }
        public List<DetectedFacilityObjectDto> Objects { get; set; } = new();
        public DateTime AnalyzedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class SatelliteActivityDashboardDto
    {
        public IndustrialSiteDto Site { get; set; } = new();
        public SatelliteImageDto? Image { get; set; }
        public MonthlyNo2SeriesDto? No2Series { get; set; }
        public SatelliteDetectionResponseDto? Detection { get; set; }
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class SatelliteSiteExportRowDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string CompanySymbol { get; set; } = string.Empty;
        public string Month { get; set; } = string.Empty;
        public string MonthLabel { get; set; } = string.Empty;
        public DateTime FromDateUtc { get; set; }
        public DateTime ToDateUtc { get; set; }
        public double? MeanNo2 { get; set; }
        public double? MeanNo2Micromol { get; set; }
        public int No2SampleCount { get; set; }
        public bool HasValidNo2 { get; set; }
        public string No2Status { get; set; } = string.Empty;
        public bool IsMonthClosed { get; set; }
        public DateTime FetchedAtUtc { get; set; }
    }

    public class SatelliteSiteExportDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string CompanySymbol { get; set; } = string.Empty;
        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
        public List<SatelliteSiteExportRowDto> Rows { get; set; } = new();
    }

    public class PortVesselDto
    {
        public string Mmsi { get; set; } = string.Empty;
        public string Imo { get; set; } = string.Empty;
        public string ShipName { get; set; } = string.Empty;
        public string ShipType { get; set; } = string.Empty;
        public string Flag { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string Eta { get; set; } = string.Empty;
        public string ArrivalTime { get; set; } = string.Empty;
        public string BerthName { get; set; } = string.Empty;
        public double? Longitude { get; set; }
        public double? Latitude { get; set; }
        public double? SpeedKnots { get; set; }
        public double? Course { get; set; }
        public double? Heading { get; set; }
        public double? Draught { get; set; }
        public double? Dwt { get; set; }
        public string LastUpdatedUtc { get; set; } = string.Empty;
    }

    public class PortMaritimeTrafficDto
    {
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string PortName { get; set; } = string.Empty;
        public string PortCode { get; set; } = string.Empty;
        public bool IsConfigured { get; set; }
        public string? ErrorMessage { get; set; }
        public int TotalInbound { get; set; }
        public int TotalBerthed { get; set; }
        public int TotalAnchored { get; set; }
        public int TotalPassing { get; set; }
        public List<PortVesselDto> ExpectedArrivals { get; set; } = new();
        public List<PortVesselDto> BerthedVessels { get; set; } = new();
        public List<PortVesselDto> AnchoredVessels { get; set; } = new();
        public List<PortVesselDto> PassingVessels { get; set; } = new();
        public List<PortDailySummaryDto> DailySummaries { get; set; } = new();
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class PortDailySummaryDto
    {
        public string Date { get; set; } = string.Empty;
        public string DateLabel { get; set; } = string.Empty;
        public int SnapshotsCount { get; set; }
        public int TotalUniqueShips { get; set; }
        public int ArrivedCount { get; set; }
        public int DepartedCount { get; set; }
        public int UniqueBerthed { get; set; }
        public int UniqueAnchored { get; set; }
        public int UniqueInbound { get; set; }
        public int UniquePassing { get; set; }
        public DateTime? LastSnapshotUtc { get; set; }
    }
}
