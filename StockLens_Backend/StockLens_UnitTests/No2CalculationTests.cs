using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockLens_BusinessLayer.Interfaces;
using StockLens_BusinessLayer.Services;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using StockLens_Infrastructure.ExternalServices.Mapbox;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace StockLens_UnitTests
{
    public class No2CalculationTests
    {
        // 1. Raw mol/mÂ² to Âµmol/mÂ² conversion
        [Fact]
        public void MolToMicromol_ConvertsAtFullPrecision()
        {
            double rawMol = 0.00012138456;
            double micromol = No2CalculationEngine.MolToMicromol(rawMol);
            micromol.Should().BeApproximately(121.38456, 1e-9);
        }

        // 2. Site minus Control calculation (without premature rounding)
        [Fact]
        public void MonthlyAggregateFallback_SubtractsUnroundedValuesBeforeFinalRounding()
        {
            // 121.38004 - 55.02004 = 66.3600 (vs rounded 121.38 - 55.02)
            var result = No2CalculationEngine.ComputeMonthlyAggregateFallback(
                rawSiteNo2Micromol: 121.38444,
                rawControlNo2Micromol: 55.02449,
                siteValid: true,
                controlValid: true,
                hasControl: true,
                siteValidDays: 14,
                controlValidDays: 14,
                minValidDays: 8);

            result.HasValidData.Should().BeTrue();
            result.IsDailyMatched.Should().BeFalse();
            result.MatchedValidDays.Should().BeNull();
            result.SiteSignalMicromol.Should().BeApproximately(66.3600, 0.0001);
        }

        // 3 & 4. Daily matched Site-Control calculation & Monthly average of matched daily signals
        [Fact]
        public void DailyMatchedCalculation_ComputesAverageOfMatchedDailySignals()
        {
            var baseDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            var siteObs = Enumerable.Range(0, 10).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), (100.0 + d) / 1_000_000.0, true)).ToList();
            var ctrlObs = Enumerable.Range(0, 10).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), (40.0 + d * 0.5) / 1_000_000.0, true)).ToList();

            var result = No2CalculationEngine.ComputeMonthlyFromDailyObservations(siteObs, ctrlObs, hasControl: true, minValidDays: 8);

            // Daily signals: 60.0 + 0.5*d for d=0..9 -> average = 60.0 + 0.5*4.5 = 62.25
            result.IsDailyMatched.Should().BeTrue();
            result.MatchedValidDays.Should().Be(10);
            result.SiteValidDays.Should().Be(10);
            result.ControlValidDays.Should().Be(10);
            result.HasValidData.Should().BeTrue();
            result.SiteSignalMicromol.Should().BeApproximately(62.25, 0.0001);
            result.SignalClassification.Should().Be("Positive Enhancement");
        }

        // 5. Different Site and Control observation dates (e.g. June 2026: Site 22d, Control 14d, only 6 overlap)
        [Fact]
        public void DailyMatchedCalculation_UsesActualOverlappingDates_NotMinDayCount()
        {
            var baseDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            // Site valid days: June 1..22 (22 days)
            var siteObs = Enumerable.Range(0, 22).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), 100.0 / 1_000_000.0, true)).ToList();
            // Control valid days: June 17..30 (14 days) -> only June 17..22 (6 days) overlap!
            var ctrlObs = Enumerable.Range(16, 14).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), 40.0 / 1_000_000.0, true)).ToList();

            var result = No2CalculationEngine.ComputeMonthlyFromDailyObservations(siteObs, ctrlObs, hasControl: true, minValidDays: 8);

            result.SiteValidDays.Should().Be(22);
            result.ControlValidDays.Should().Be(14);
            result.MatchedValidDays.Should().Be(6); // NOT Math.Min(22, 14) = 14!
            result.HasValidData.Should().BeFalse(); // 6 < 8 minValidDays
            result.SiteSignalMicromol.Should().BeNull();
        }

        // 6. Duplicate observation dates
        [Fact]
        public void DailyMatchedCalculation_DeduplicatesSameUtcDates()
        {
            var baseDate = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
            var siteObs = new List<DailyGasObservation>();
            var ctrlObs = new List<DailyGasObservation>();

            for (int d = 0; d < 8; d++)
            {
                // Duplicate entries on the same UTC date (e.g., 06:00 and 12:00)
                siteObs.Add(new DailyGasObservation(baseDate.AddDays(d).AddHours(6), 90.0 / 1_000_000.0, true));
                siteObs.Add(new DailyGasObservation(baseDate.AddDays(d).AddHours(12), 110.0 / 1_000_000.0, true)); // avg = 100
                ctrlObs.Add(new DailyGasObservation(baseDate.AddDays(d), 40.0 / 1_000_000.0, true));
            }

            var result = No2CalculationEngine.ComputeMonthlyFromDailyObservations(siteObs, ctrlObs, hasControl: true, minValidDays: 8);

            result.SiteValidDays.Should().Be(8);
            result.MatchedValidDays.Should().Be(8);
            result.HasValidData.Should().BeTrue();
            result.SiteSignalMicromol.Should().BeApproximately(60.0, 0.0001);
        }

        // 7. Missing Site observations
        [Fact]
        public void DailyMatchedCalculation_MissingSiteObservations_ReturnsNullNotZero()
        {
            var baseDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
            var siteObs = Array.Empty<DailyGasObservation>();
            var ctrlObs = Enumerable.Range(0, 12).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), 45.0 / 1_000_000.0, true)).ToList();

            var result = No2CalculationEngine.ComputeMonthlyFromDailyObservations(siteObs, ctrlObs, hasControl: true, minValidDays: 8);

            result.HasValidData.Should().BeFalse();
            result.SiteNo2Micromol.Should().BeNull();
            result.SiteSignalMicromol.Should().BeNull();
            result.SiteValidDays.Should().Be(0);
            result.MatchedValidDays.Should().Be(0);
        }

        // 8. Missing Control observations
        [Fact]
        public void DailyMatchedCalculation_MissingControlObservations_ReturnsNullSignalWhenControlConfigured()
        {
            var baseDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
            var siteObs = Enumerable.Range(0, 12).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), 100.0 / 1_000_000.0, true)).ToList();
            var ctrlObs = Array.Empty<DailyGasObservation>();

            var result = No2CalculationEngine.ComputeMonthlyFromDailyObservations(siteObs, ctrlObs, hasControl: true, minValidDays: 8);

            result.HasValidData.Should().BeFalse();
            result.SiteNo2Micromol.Should().BeApproximately(100.0, 0.0001);
            result.ControlNo2Micromol.Should().BeNull();
            result.SiteSignalMicromol.Should().BeNull();
            result.MatchedValidDays.Should().Be(0);
        }

        // 9. Negative background-adjusted signal
        [Fact]
        public void DailyMatchedCalculation_NegativeSignal_IsValidNegativeAnomaly()
        {
            var baseDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
            var siteObs = Enumerable.Range(0, 10).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), 40.0 / 1_000_000.0, true)).ToList();
            var ctrlObs = Enumerable.Range(0, 10).Select(d =>
                new DailyGasObservation(baseDate.AddDays(d), 55.0 / 1_000_000.0, true)).ToList();

            var result = No2CalculationEngine.ComputeMonthlyFromDailyObservations(siteObs, ctrlObs, hasControl: true, minValidDays: 8);

            result.HasValidData.Should().BeTrue();
            result.SiteSignalMicromol.Should().BeApproximately(-15.0, 0.0001);
            result.SignalClassification.Should().Be("Negative Anomaly");
        }

        // 10. Zero previous-year signal
        [Fact]
        public void ComputeYoYPercent_ZeroPreviousSignal_ReturnsNull()
        {
            var yoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: 30.0,
                previousSignal: 0.0,
                currentValidAndReliable: true,
                previousValidAndReliable: true,
                currentCoverageDays: 14,
                previousCoverageDays: 14);

            yoy.Should().BeNull();
        }

        // 11. Negative previous-year signal
        [Fact]
        public void ComputeYoYPercent_NegativePreviousSignal_ReturnsNull()
        {
            var yoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: 30.0,
                previousSignal: -15.0,
                currentValidAndReliable: true,
                previousValidAndReliable: true,
                currentCoverageDays: 14,
                previousCoverageDays: 14);

            yoy.Should().BeNull();
        }

        // 12. Valid year-over-year percentage (matches regression math)
        [Theory]
        [InlineData(66.36, 67.63, -1.9)]
        [InlineData(28.98, 48.23, -39.9)]
        [InlineData(41.90, 18.97, 120.9)] // (41.90 - 18.97)/18.97*100 = 120.875 -> 120.9
        public void ComputeYoYPercent_ValidSignals_ReturnsAccuratePercentage(
            double currentSignal, double previousSignal, double expectedPct)
        {
            var yoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: currentSignal,
                previousSignal: previousSignal,
                currentValidAndReliable: true,
                previousValidAndReliable: true,
                currentCoverageDays: 15,
                previousCoverageDays: 14);

            yoy.Should().BeApproximately(expectedPct, 0.1);
        }

        // 13. Unreliable monthly observations
        [Fact]
        public void ComputeYoYPercent_UnreliableObservation_ReturnsNull()
        {
            var yoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: 60.0,
                previousSignal: 50.0,
                currentValidAndReliable: false,
                previousValidAndReliable: true,
                currentCoverageDays: 14,
                previousCoverageDays: 14);

            yoy.Should().BeNull();
        }

        // 14. Different observation coverage between comparison periods
        [Fact]
        public void ComputeYoYPercent_SignificantlyDifferentCoverage_ReturnsNull()
        {
            // 8 days vs 24 days => coverage ratio 0.333 < 0.5
            var yoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: 60.0,
                previousSignal: 50.0,
                currentValidAndReliable: true,
                previousValidAndReliable: true,
                currentCoverageDays: 8,
                previousCoverageDays: 24);

            yoy.Should().BeNull();
        }

        [Fact]
        public async Task ServiceIntegration_RetainsAll12Months_EvenWhenSomeMonthsHaveNoData()
        {
            var now = DateTime.UtcNow;
            var endExclusive = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var windowStart = endExclusive.AddMonths(-24);
            var months24 = Enumerable.Range(0, 24).Select(i => windowStart.AddMonths(i)).ToList();

            var settings = new SentinelHubSettings
            {
                DefaultSiteId = "reliance-jamnagar",
                MinValidDaysPerMonth = 8,
                Sites = new List<IndustrialSiteConfig>
                {
                    new()
                    {
                        Id = "reliance-jamnagar",
                        Name = "Reliance Jamnagar Refinery",
                        CompanySymbol = "RELIANCE",
                        Sector = "Oil & Gas",
                        BoundingBox = new[] { 69.820, 22.300, 69.910, 22.390 },
                        ControlBoundingBox = new[] { 69.820, 22.140, 69.910, 22.230 }
                    }
                }
            };

            // Seed 24 months but make month 18 a monsoon cloud gap (0 valid days)
            var dbRows = new List<SatelliteMonthlyEmission>();
            for (int i = 0; i < 24; i++)
            {
                bool isGap = i == 18;
                dbRows.Add(new SatelliteMonthlyEmission
                {
                    SiteId = "reliance-jamnagar",
                    CompanySymbol = "RELIANCE",
                    Month = months24[i].ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    MonthLabel = months24[i].ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromDateUtc = months24[i],
                    ToDateUtc = months24[i].AddMonths(1),
                    MeanNo2 = isGap ? null : 0.00010,
                    MeanNo2Micromol = isGap ? null : 100.0,
                    No2SampleCount = isGap ? 0 : 14,
                    HasValidNo2 = !isGap,
                    IsMonthClosed = true,
                    FetchedAtUtc = DateTime.UtcNow
                });
                dbRows.Add(new SatelliteMonthlyEmission
                {
                    SiteId = "reliance-jamnagar__control",
                    CompanySymbol = "RELIANCE",
                    Month = months24[i].ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    MonthLabel = months24[i].ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromDateUtc = months24[i],
                    ToDateUtc = months24[i].AddMonths(1),
                    MeanNo2 = isGap ? null : 0.00004,
                    MeanNo2Micromol = isGap ? null : 40.0,
                    No2SampleCount = isGap ? 0 : 14,
                    HasValidNo2 = !isGap,
                    IsMonthClosed = true,
                    FetchedAtUtc = DateTime.UtcNow
                });
            }

            var repoMock = new Mock<ISatelliteEmissionRepository>();
            repoMock
                .Setup(r => r.GetBySiteRangeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, DateTime from, DateTime to, CancellationToken _) =>
                    dbRows.Where(x => x.SiteId == key && x.FromDateUtc >= from && x.FromDateUtc < to).ToList());

            var service = new SatelliteDataService(
                Mock.Of<ISentinelHubClient>(),
                Mock.Of<ISatelliteDetectionService>(),
                Mock.Of<IMapboxStaticMapService>(),
                repoMock.Object,
                null,
                Options.Create(settings),
                Options.Create(new MapboxSettings()),
                Options.Create(new RoboflowSettings()),
                new MemoryCache(new MemoryCacheOptions()),
                NullLogger<SatelliteDataService>.Instance);

            var series = await service.GetMonthlyNo2SeriesAsync("reliance-jamnagar");

            series.Points.Should().HaveCount(12);
            series.Points[6].HasValidData.Should().BeFalse(); // 18 - 12 = index 6
            series.Points[6].SiteSignalMicromol.Should().BeNull();
            series.Points[6].DiffPercent.Should().BeNull();
        }

        [Fact]
        public void FullPrecision_ExplainsDisplayRoundingDifferencesWithoutPrematureRounding()
        {
            // January 2026 pattern: 90.276 (displays 90.28) - 61.294 (displays 61.29) = 28.982 (displays 28.98, vs 28.99)
            var jan = No2CalculationEngine.ComputeMonthlyAggregateFallback(
                rawSiteNo2Micromol: 90.276,
                rawControlNo2Micromol: 61.294,
                siteValid: true,
                controlValid: true,
                hasControl: true,
                siteValidDays: 14,
                controlValidDays: 14,
                minValidDays: 8);
            Math.Round(jan.SiteNo2Micromol!.Value, 2).Should().Be(90.28);
            Math.Round(jan.ControlNo2Micromol!.Value, 2).Should().Be(61.29);
            Math.Round(jan.SiteSignalMicromol!.Value, 2).Should().Be(28.98);

            // April 2026 pattern: 54.604 (displays 54.60) - 34.716 (displays 34.72) = 19.888 (displays 19.89, vs 19.88)
            var apr = No2CalculationEngine.ComputeMonthlyAggregateFallback(
                rawSiteNo2Micromol: 54.604,
                rawControlNo2Micromol: 34.716,
                siteValid: true,
                controlValid: true,
                hasControl: true,
                siteValidDays: 14,
                controlValidDays: 14,
                minValidDays: 8);
            Math.Round(apr.SiteNo2Micromol!.Value, 2).Should().Be(54.60);
            Math.Round(apr.ControlNo2Micromol!.Value, 2).Should().Be(34.72);
            Math.Round(apr.SiteSignalMicromol!.Value, 2).Should().Be(19.89);

            // December 2025 pattern: (92.604 - 12.914) / 12.914 * 100 = 617.08% -> +617.1% (vs +617.27% from rounded 92.60/12.91)
            var decYoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: 92.604,
                previousSignal: 12.914,
                currentValidAndReliable: true,
                previousValidAndReliable: true,
                currentCoverageDays: 14,
                previousCoverageDays: 14);
            decYoy.Should().Be(617.1);
        }

        [Fact]
        public void ComputeYoYPercent_MismatchedAggregationMethodology_ReturnsNull()
        {
            var yoy = No2CalculationEngine.ComputeYoYPercent(
                currentSignal: 60.0,
                previousSignal: 50.0,
                currentValidAndReliable: true,
                previousValidAndReliable: true,
                currentCoverageDays: 14,
                previousCoverageDays: 14,
                sameMethodology: false);

            yoy.Should().BeNull();
        }
    }
}
