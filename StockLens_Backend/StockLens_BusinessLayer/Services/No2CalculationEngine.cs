using StockLens_Infrastructure.ExternalServices.Copernicus;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StockLens_BusinessLayer.Services
{
    /// <summary>
    /// Pure, full-precision mathematical calculation engine for Sentinel-5P NO2
    /// unit conversion, daily Site-Control date matching, background subtraction,
    /// signal classification, and year-over-year comparison.
    /// </summary>
    public static class No2CalculationEngine
    {
        public const double MolToMicromolFactor = 1_000_000.0;
        public const double MinBaselineSignalForYoY = 1.0; // µmol/m²
        public const double MinYoYCoverageRatio = 0.5;

        public sealed record MonthlyNo2CalculationResult(
            double? SiteNo2Micromol,
            double? ControlNo2Micromol,
            double? SiteSignalMicromol,
            double? RawSiteSignalMicromol,
            int SiteValidDays,
            int ControlValidDays,
            int? MatchedValidDays,
            bool IsDailyMatched,
            bool HasValidData,
            string? SignalClassification,
            string Status);

        /// <summary>
        /// Converts raw tropospheric NO2 column density from mol/m² to µmol/m² at full precision.
        /// </summary>
        public static double MolToMicromol(double molPerSquareMeter) => molPerSquareMeter * MolToMicromolFactor;

        /// <summary>
        /// Converts µmol/m² back to mol/m² at full precision.
        /// </summary>
        public static double MicromolToMol(double micromolPerSquareMeter) => micromolPerSquareMeter / MolToMicromolFactor;

        /// <summary>
        /// Deduplicates daily observations by UTC calendar date, preserving valid QA-filtered values
        /// and averaging any duplicate valid readings on the same date without premature rounding.
        /// </summary>
        public static Dictionary<DateTime, double> DeduplicateValidDailyObservations(
            IEnumerable<DailyGasObservation>? observations)
        {
            var result = new Dictionary<DateTime, double>();
            if (observations == null) return result;

            foreach (var grp in observations.GroupBy(o => o.DateUtc.Date))
            {
                var validValues = grp
                    .Where(o => o.IsValidDay &&
                                o.MeanValue.HasValue &&
                                !double.IsNaN(o.MeanValue.Value) &&
                                !double.IsInfinity(o.MeanValue.Value))
                    .Select(o => o.MeanValue!.Value)
                    .ToList();

                if (validValues.Count > 0)
                {
                    result[grp.Key] = validValues.Average();
                }
            }

            return result;
        }

        /// <summary>
        /// Computes monthly NO2 metrics by matching Site and Control observations on their exact
        /// UTC observation dates. Intermediate daily values are kept at full double precision and
        /// rounded only on final monthly output.
        /// </summary>
        public static MonthlyNo2CalculationResult ComputeMonthlyFromDailyObservations(
            IEnumerable<DailyGasObservation>? siteObservations,
            IEnumerable<DailyGasObservation>? controlObservations,
            bool hasControl,
            int minValidDays)
        {
            var siteByDate = DeduplicateValidDailyObservations(siteObservations);
            var ctrlByDate = hasControl
                ? DeduplicateValidDailyObservations(controlObservations)
                : new Dictionary<DateTime, double>();

            int siteValidDays = siteByDate.Count;
            int ctrlValidDays = ctrlByDate.Count;

            double? siteNo2Micromol = siteValidDays >= minValidDays
                ? Math.Round(siteByDate.Values.Select(MolToMicromol).Average(), 4)
                : null;

            double? ctrlNo2Micromol = hasControl && ctrlValidDays >= minValidDays
                ? Math.Round(ctrlByDate.Values.Select(MolToMicromol).Average(), 4)
                : null;

            if (!hasControl)
            {
                double? rawSiteAvg = siteValidDays >= minValidDays
                    ? siteByDate.Values.Select(MolToMicromol).Average()
                    : null;
                bool hasValid = rawSiteAvg.HasValue;
                string? classification = hasValid ? ClassifySignal(rawSiteAvg) : null;
                string status = hasValid
                    ? $"Valid ({siteValidDays} valid days)"
                    : BuildInsufficientDaysStatus(siteObservations, siteValidDays, minValidDays);

                return new MonthlyNo2CalculationResult(
                    SiteNo2Micromol: siteNo2Micromol,
                    ControlNo2Micromol: null,
                    SiteSignalMicromol: siteNo2Micromol,
                    RawSiteSignalMicromol: rawSiteAvg,
                    SiteValidDays: siteValidDays,
                    ControlValidDays: 0,
                    MatchedValidDays: siteValidDays,
                    IsDailyMatched: true,
                    HasValidData: hasValid,
                    SignalClassification: classification,
                    Status: status);
            }

            // Inner join on exact UTC observation date: DailySignal = DailySiteNO2 - DailyControlNO2
            var matchedSignals = new List<double>();
            foreach (var kvp in siteByDate)
            {
                if (ctrlByDate.TryGetValue(kvp.Key, out var ctrlMol))
                {
                    double dailySiteMicromol = MolToMicromol(kvp.Value);
                    double dailyCtrlMicromol = MolToMicromol(ctrlMol);
                    matchedSignals.Add(dailySiteMicromol - dailyCtrlMicromol);
                }
            }

            int matchedDays = matchedSignals.Count;
            bool hasValidMatched = matchedDays >= minValidDays;
            double? rawMonthlySignal = hasValidMatched ? matchedSignals.Average() : null;
            double? monthlySignal = rawMonthlySignal.HasValue
                ? Math.Round(rawMonthlySignal.Value, 4)
                : null;

            string matchedStatus = hasValidMatched
                ? $"Valid ({matchedDays} matched days; Site {siteValidDays}d, Control {ctrlValidDays}d)"
                : (siteValidDays == 0 && ctrlValidDays == 0
                    ? BuildInsufficientDaysStatus(siteObservations, 0, minValidDays)
                    : $"Insufficient matched days ({matchedDays}/{minValidDays} matched; Site {siteValidDays}d, Control {ctrlValidDays}d)");

            return new MonthlyNo2CalculationResult(
                SiteNo2Micromol: siteNo2Micromol,
                ControlNo2Micromol: ctrlNo2Micromol,
                SiteSignalMicromol: monthlySignal,
                RawSiteSignalMicromol: rawMonthlySignal,
                SiteValidDays: siteValidDays,
                ControlValidDays: ctrlValidDays,
                MatchedValidDays: matchedDays,
                IsDailyMatched: true,
                HasValidData: hasValidMatched,
                SignalClassification: hasValidMatched ? ClassifySignal(rawMonthlySignal) : null,
                Status: matchedStatus);
        }

        /// <summary>
        /// Fallback calculation when only pre-aggregated monthly rows are available in cache.
        /// Performs subtraction at full available precision without claiming daily date matching.
        /// </summary>
        public static MonthlyNo2CalculationResult ComputeMonthlyAggregateFallback(
            double? rawSiteNo2Micromol,
            double? rawControlNo2Micromol,
            bool siteValid,
            bool controlValid,
            bool hasControl,
            int siteValidDays,
            int controlValidDays,
            int minValidDays)
        {
            double? siteOutput = siteValid && rawSiteNo2Micromol.HasValue
                ? Math.Round(rawSiteNo2Micromol.Value, 4)
                : null;
            double? ctrlOutput = hasControl && controlValid && rawControlNo2Micromol.HasValue
                ? Math.Round(rawControlNo2Micromol.Value, 4)
                : null;

            bool hasValidData = siteValid && rawSiteNo2Micromol.HasValue &&
                                (!hasControl || (controlValid && rawControlNo2Micromol.HasValue));

            // Subtract unrounded values first, then round only the final monthly signal
            double? rawSignal = hasValidData
                ? rawSiteNo2Micromol!.Value - (hasControl ? rawControlNo2Micromol!.Value : 0.0)
                : null;
            double? signal = rawSignal.HasValue
                ? Math.Round(rawSignal.Value, 4)
                : null;

            string status = hasValidData
                ? (hasControl
                    ? $"Valid (monthly aggregate fallback; Site {siteValidDays}d, Control {controlValidDays}d)"
                    : $"Valid ({siteValidDays} valid days)")
                : $"No data (clouds) (Site {siteValidDays}/{minValidDays}d" +
                  (hasControl ? $", Control {controlValidDays}/{minValidDays}d)" : ")");

            return new MonthlyNo2CalculationResult(
                SiteNo2Micromol: siteOutput,
                ControlNo2Micromol: ctrlOutput,
                SiteSignalMicromol: signal,
                RawSiteSignalMicromol: rawSignal,
                SiteValidDays: siteValidDays,
                ControlValidDays: controlValidDays,
                MatchedValidDays: null,
                IsDailyMatched: false,
                HasValidData: hasValidData,
                SignalClassification: hasValidData ? ClassifySignal(rawSignal) : null,
                Status: status);
        }

        /// <summary>
        /// Distinguishes signal direction/magnitude from data quality.
        /// Negative signals are valid Negative Anomalies, not unreliable data.
        /// </summary>
        public static string? ClassifySignal(double? signalMicromol)
        {
            if (!signalMicromol.HasValue) return null;
            if (signalMicromol.Value > 0.0) return "Positive Enhancement";
            if (signalMicromol.Value < 0.0) return "Negative Anomaly";
            return "No Enhancement";
        }

        /// <summary>
        /// Calculates year-over-year percentage change only when both periods are valid and reliable,
        /// the baseline signal is positive and sufficiently above zero, and observation coverage
        /// is comparable between the two periods.
        /// </summary>
        public static double? ComputeYoYPercent(
            double? currentSignal,
            double? previousSignal,
            bool currentValidAndReliable,
            bool previousValidAndReliable,
            int currentCoverageDays,
            int previousCoverageDays,
            bool sameMethodology = true,
            double minPositiveBaselineMicromol = MinBaselineSignalForYoY,
            double minCoverageRatio = MinYoYCoverageRatio)
        {
            if (!sameMethodology)
                return null;

            if (!currentValidAndReliable || !previousValidAndReliable)
                return null;

            if (!currentSignal.HasValue || !previousSignal.HasValue)
                return null;

            if (previousSignal.Value < minPositiveBaselineMicromol)
                return null;

            if (currentCoverageDays > 0 && previousCoverageDays > 0)
            {
                double ratio = Math.Min(currentCoverageDays, previousCoverageDays) /
                               (double)Math.Max(currentCoverageDays, previousCoverageDays);
                if (ratio < minCoverageRatio)
                    return null;
            }

            return Math.Round(((currentSignal.Value - previousSignal.Value) / previousSignal.Value) * 100.0, 1);
        }

        private static string BuildInsufficientDaysStatus(
            IEnumerable<DailyGasObservation>? observations,
            int validDays,
            int minValidDays)
        {
            bool hasAnyAcquisition = observations != null && observations.Any(o => o.HasAcquisition);
            if (!hasAnyAcquisition)
                return "No satellite acquisitions";
            if (validDays == 0)
                return "No valid daily observations (cloud/QA)";
            return $"No data (clouds) ({validDays}/{minValidDays} valid days)";
        }
    }
}
