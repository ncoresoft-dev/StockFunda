// DEV ONLY – feasibility investigation artefact.
// Delete this file and DevFurnaceFeasibilityController.cs (and the feasibility method in SentinelHubClient.cs) to remove completely.

using System;
using System.Collections.Generic;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public sealed class FeasibilityDayRow
    {
        public string Date { get; init; } = string.Empty; // "yyyy-MM-dd"
        public string Box { get; init; } = string.Empty; // "plant" | "control"
        public int SampleCount { get; init; }
        public int NoDataCount { get; init; }
        public int TotalValidPixels { get; init; }
        public double ValidPixelRatio { get; init; }
        public double? B12Mean { get; init; }
        public double? B12Max { get; init; }
        public double? B12P50 { get; init; }
        public double? B12P90 { get; init; }
        public double? B12P99 { get; init; }
        public double? B11Mean { get; init; }
        public double? B11Max { get; init; }
        public double? B11P50 { get; init; }
        public double? B11P90 { get; init; }
        public double? B11P99 { get; init; }
        public int HotAbove03 { get; set; }
        public int HotAbove04 { get; set; }
        public int HotAbove05 { get; set; }
        public int HotAbove1p5Median { get; set; }
    }

    public sealed class FeasibilityImageRecord
    {
        public string Date { get; init; } = string.Empty;
        public string Box { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public bool Saved { get; init; }
        public string? Error { get; init; }
    }

    public sealed class FeasibilityMonthSummary
    {
        public string Month { get; init; } = string.Empty; // "yyyy-MM"
        public int UsableDatesPlant { get; init; }
        public int UsableDatesControl { get; init; }
        public double? PlantAvgHot03 { get; init; }
        public double? ControlAvgHot03 { get; init; }
        public double? PlantAvgHot1p5Median { get; init; }
        public double? ControlAvgHot1p5Median { get; init; }
        public bool PlantAboveControl { get; init; }
    }

    public sealed class FeasibilityResult
    {
        public double[] PlantBox { get; init; } = Array.Empty<double>();
        public string PlantBoxReasoning { get; init; } = string.Empty;
        public double[] ControlBox { get; init; } = Array.Empty<double>();
        public string ControlBoxReasoning { get; init; } = string.Empty;
        public string FromDate { get; init; } = string.Empty;
        public string ToDate { get; init; } = string.Empty;

        public IReadOnlyList<FeasibilityDayRow> Rows { get; init; } = Array.Empty<FeasibilityDayRow>();
        public IReadOnlyList<FeasibilityMonthSummary> MonthlySummary { get; init; } = Array.Empty<FeasibilityMonthSummary>();
        public IReadOnlyList<FeasibilityImageRecord> Images { get; init; } = Array.Empty<FeasibilityImageRecord>();

        public string Verdict { get; init; } = string.Empty;
        public string VerdictExplanation { get; init; } = string.Empty;
        public string ShortReport { get; init; } = string.Empty;

        public int CopernicusCallCount { get; init; }
        public double TotalElapsedSeconds { get; init; }
        public string CsvFileName { get; init; } = string.Empty;
    }
}
