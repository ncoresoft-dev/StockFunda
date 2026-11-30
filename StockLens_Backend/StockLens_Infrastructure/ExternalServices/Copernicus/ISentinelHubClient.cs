using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public sealed class CopernicusCallMetric
    {
        public string Operation { get; init; } = string.Empty;
        public string SiteId { get; init; } = string.Empty;
        public string Range { get; init; } = string.Empty;
        public int StatusCode { get; init; }
        public long ElapsedMs { get; init; }
        public double? ProcessingUnits { get; init; }
    }

    public sealed class CopernicusSyncMetrics
    {
        private readonly object _lock = new();
        private readonly List<CopernicusCallMetric> _calls = new();

        public int CallCount
        {
            get { lock (_lock) return _calls.Count; }
        }

        public double? TotalEstimatedProcessingUnits
        {
            get
            {
                lock (_lock)
                {
                    double sum = 0;
                    bool any = false;
                    foreach (var c in _calls)
                    {
                        if (c.ProcessingUnits.HasValue)
                        {
                            sum += c.ProcessingUnits.Value;
                            any = true;
                        }
                    }
                    return any ? Math.Round(sum, 4) : null;
                }
            }
        }

        public void Record(CopernicusCallMetric metric)
        {
            lock (_lock)
            {
                _calls.Add(metric);
            }
        }
    }

    public static class CopernicusTelemetryContext
    {
        private static readonly AsyncLocal<CopernicusSyncMetrics?> CurrentMetrics = new();

        public static CopernicusSyncMetrics? Current => CurrentMetrics.Value;

        public static IDisposable BeginScope(CopernicusSyncMetrics metrics)
        {
            var previous = CurrentMetrics.Value;
            CurrentMetrics.Value = metrics;
            return new ScopeHandle(previous);
        }

        private sealed class ScopeHandle : IDisposable
        {
            private readonly CopernicusSyncMetrics? _previous;
            public ScopeHandle(CopernicusSyncMetrics? previous) => _previous = previous;
            public void Dispose() => CurrentMetrics.Value = _previous;
        }
    }

    public class SentinelHubException : Exception
    {
        public SentinelHubException(string message, Exception? innerException = null) : base(message, innerException) { }
    }

    public class SentinelHubAuthException : SentinelHubException
    {
        public SentinelHubAuthException(string message, Exception? innerException = null) : base(message, innerException) { }
    }

    public class SentinelHubImageException : SentinelHubException
    {
        public SentinelHubImageException(string message, Exception? innerException = null) : base(message, innerException) { }
    }

    public class SentinelHubStatisticalException : SentinelHubException
    {
        public SentinelHubStatisticalException(string message, Exception? innerException = null) : base(message, innerException) { }
    }

    public class SentinelHubUnauthorizedException : SentinelHubException
    {
        public SentinelHubUnauthorizedException(string message) : base(message) { }
    }

    public record RawSatelliteImageResponse(
        byte[] ImageBytes,
        string ContentType,
        string FromDateIso,
        string ToDateIso,
        int Width,
        int Height
    );

    public record DailyGasObservation(
        DateTime DateUtc,
        double? MeanValue,
        bool IsValidDay,
        bool HasAcquisition = true
    );

    public record StatisticalDataPoint(
        string Month,
        string MonthLabel,
        DateTime FromUtc,
        DateTime ToUtc,
        double? MeanNo2,
        int SampleCount,
        bool HasValidData,
        string Status,
        IReadOnlyList<DailyGasObservation>? DailyObservations = null,
        int TotalAcquisitionDays = 0
    );

    public record StatisticalSeriesResponse(
        string SiteId,
        string SiteName,
        string Unit,
        int TotalMonths,
        int ValidMonths,
        IReadOnlyList<StatisticalDataPoint> Points
    );

    public record FurnaceHeatDataPoint(
        string Month,
        string MonthLabel,
        DateTime FromUtc,
        DateTime ToUtc,
        int HotPixelCount,
        double ValidPixelRatio,
        bool HasValidData,
        double? SceneMedianB12,
        double? MeanHotPixelB12,
        string Status,
        int UsableDateCount = 0,
        double PlantMeanHotPixels = 0,
        double? ControlMeanHotPixels = null,
        int ControlUsableDateCount = 0,
        bool IsUnreliable = false,
        string? UnreliableReason = null
    );

    public record FurnaceHeatSeriesResponse(
        string SiteId,
        string SiteName,
        int TotalMonths,
        int ValidMonths,
        IReadOnlyList<FurnaceHeatDataPoint> Points
    );

    public interface ISentinelHubClient
    {
        Task<string> GetAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
        Task<RawSatelliteImageResponse> GetProcessImageAsync(IndustrialSiteConfig site, CancellationToken cancellationToken = default);

        /// <summary>
        /// Fetches daily (P1D, qa_value > 0.75) Sentinel-5P gas statistics aggregated to calendar months over an explicit UTC range.
        /// </summary>
        Task<StatisticalSeriesResponse> GetMonthlyGasStatisticsForRangeAsync(
            IndustrialSiteConfig site,
            string gasBand,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Fetches monthly Sentinel-2 L2A SWIR B12 furnace heat hot-pixel statistics inside PlantCoreBoundingBox over an explicit UTC range.
        /// </summary>
        Task<FurnaceHeatSeriesResponse> GetMonthlyFurnaceHeatForRangeAsync(
            IndustrialSiteConfig site,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new FurnaceHeatSeriesResponse(site.Id, site.Name, 0, 0, Array.Empty<FurnaceHeatDataPoint>()));
    }
}
