using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using StockLens_BusinessLayer.Services;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using StockLens_Infrastructure.ExternalServices.Mapbox;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace StockLens_UnitTests
{
    public class SatelliteOptimizationTests
    {
        private static (DateTime WindowStart, DateTime EndExclusive, List<DateTime> Months24) Get24MonthWindow()
        {
            var now = DateTime.UtcNow;
            var endExclusive = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var windowStart = endExclusive.AddMonths(-24);
            var months = Enumerable.Range(0, 24).Select(i => windowStart.AddMonths(i)).ToList();
            return (windowStart, endExclusive, months);
        }

        private static SentinelHubSettings BuildTestSettings() => new()
        {
            ClientId = "test-id",
            ClientSecret = "test-secret",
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

        private static SatelliteMonthlyEmission MakeRow(
            string seriesKey,
            DateTime monthStart,
            double micromol,
            int validDays = 14) => new()
        {
            SiteId = seriesKey,
            CompanySymbol = "RELIANCE",
            Month = monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            MonthLabel = monthStart.ToString("MMM yyyy", CultureInfo.InvariantCulture),
            FromDateUtc = monthStart,
            ToDateUtc = monthStart.AddMonths(1),
            MeanNo2 = micromol / 1_000_000.0,
            MeanNo2Micromol = micromol,
            No2SampleCount = validDays,
            HasValidNo2 = validDays >= 8,
            No2Status = validDays >= 8 ? $"Valid ({validDays} valid days)" : $"No data ({validDays}/8 valid days)",
            IsMonthClosed = true,
            FetchedAtUtc = DateTime.UtcNow
        };

        [Fact]
        public async Task OverlayWindow_ReadsOnlyLast24CompleteMonths_AndMatchesSameCalendarMonthOneYearEarlier()
        {
            var (windowStart, endExclusive, months24) = Get24MonthWindow();
            var settings = BuildTestSettings();

            var dbRows = new List<SatelliteMonthlyEmission>();
            for (int i = 0; i < 24; i++)
            {
                double ctrl = 40.0;
                // First 12 months (reference year): 100 -> signal = 60
                // Last 12 months (this year): 118 -> signal = 78 (+30% YoY)
                double site = i < 12 ? 100.0 : 118.0;
                dbRows.Add(MakeRow("reliance-jamnagar", months24[i], site, 15));
                dbRows.Add(MakeRow("reliance-jamnagar__control", months24[i], ctrl, 15));
            }

            var repoMock = new Mock<ISatelliteEmissionRepository>();
            repoMock
                .Setup(r => r.GetBySiteRangeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, DateTime from, DateTime to, CancellationToken _) =>
                    dbRows.Where(x => x.SiteId == key && x.FromDateUtc >= from && x.FromDateUtc < to).ToList());

            var clientMock = new Mock<ISentinelHubClient>(MockBehavior.Strict);
            var service = new SatelliteDataService(
                clientMock.Object,
                Mock.Of<ISatelliteDetectionService>(),
                Mock.Of<IMapboxStaticMapService>(),
                repoMock.Object,
                null,
                Options.Create(settings),
                Options.Create(new MapboxSettings()),
                Options.Create(new RoboflowSettings()),
                new MemoryCache(new MemoryCacheOptions()),
                NullLogger<SatelliteDataService>.Instance);

            var result = await service.GetMonthlyNo2SeriesAsync("reliance-jamnagar");

            // Assert exact 24-month range query bounds
            repoMock.Verify(r => r.GetBySiteRangeAsync("reliance-jamnagar", windowStart, endExclusive, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            repoMock.Verify(r => r.GetBySiteRangeAsync("reliance-jamnagar__control", windowStart, endExclusive, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
            repoMock.Verify(r => r.GetBySiteRangeAsync("reliance-jamnagar__control_2", It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);

            result.SyncStatus!.State.Should().Be("Ready");
            result.SyncStatus.MonthsDone.Should().Be(24);
            result.SyncStatus.MonthsTotal.Should().Be(24);
            result.Points.Should().HaveCount(12);
            result.Points[0].Month.Should().Be(months24[12].ToString("yyyy-MM", CultureInfo.InvariantCulture));
            result.Points[0].LastYearMonth.Should().Be(months24[0].ToString("yyyy-MM", CultureInfo.InvariantCulture));
            result.Points[0].SiteSignalMicromol.Should().BeApproximately(78.0, 0.01);
            result.Points[0].LastYearSiteSignalMicromol.Should().BeApproximately(60.0, 0.01);
            result.Points[0].DiffPercent.Should().BeApproximately(30.0, 0.1);

            result.ActivitySignal!.Level.Should().Be("Higher");
            result.ActivitySignal.Label.Should().Be("Higher than last year");
            result.ActivitySignal.BasedOnMonthsText.Should().Be("Based on 3 months");
            result.ActivitySignal.ComparedMonthsCount.Should().Be(3);
            clientMock.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SyncSiteAsync_FetchesOnlySiteNo2AndSinglePrimaryControl_Across24Months()
        {
            var (windowStart, endExclusive, _) = Get24MonthWindow();
            var settings = BuildTestSettings();
            var stored = new ConcurrentDictionary<string, SatelliteMonthlyEmission>();

            var repoMock = new Mock<ISatelliteEmissionRepository>();
            repoMock
                .Setup(r => r.GetBySiteRangeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, DateTime from, DateTime to, CancellationToken _) =>
                    stored.Values.Where(x => x.SiteId == key && x.FromDateUtc >= from && x.FromDateUtc < to).OrderBy(x => x.FromDateUtc).ToList());

            repoMock
                .Setup(r => r.UpsertMonthlyEmissionsAsync(It.IsAny<IEnumerable<SatelliteMonthlyEmission>>(), It.IsAny<CancellationToken>()))
                .Callback<IEnumerable<SatelliteMonthlyEmission>, CancellationToken>((items, _) =>
                {
                    foreach (var item in items)
                    {
                        stored[$"{item.SiteId}|{item.Month}"] = item;
                    }
                })
                .Returns(Task.CompletedTask);

            var fetchedSeries = new ConcurrentBag<(string SeriesId, string Gas, DateTime From, DateTime To)>();
            var clientMock = new Mock<ISentinelHubClient>();
            clientMock
                .Setup(c => c.GetMonthlyGasStatisticsForRangeAsync(
                    It.IsAny<IndustrialSiteConfig>(),
                    It.IsAny<string>(),
                    It.IsAny<DateTime>(),
                    It.IsAny<DateTime>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((IndustrialSiteConfig site, string gas, DateTime from, DateTime to, CancellationToken _) =>
                {
                    fetchedSeries.Add((site.Id, gas, from, to));
                    var pts = new List<StatisticalDataPoint>();
                    for (var m = from; m < to; m = m.AddMonths(1))
                    {
                        pts.Add(new StatisticalDataPoint(
                            m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                            m.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                            m,
                            m.AddMonths(1),
                            0.00010,
                            14,
                            true,
                            "Valid (14 valid days)"));
                    }
                    return new StatisticalSeriesResponse(site.Id, site.Name, "mol/m²", pts.Count, pts.Count, pts);
                });

            var service = new SatelliteDataService(
                clientMock.Object,
                Mock.Of<ISatelliteDetectionService>(),
                Mock.Of<IMapboxStaticMapService>(),
                repoMock.Object,
                null,
                Options.Create(settings),
                Options.Create(new MapboxSettings()),
                Options.Create(new RoboflowSettings()),
                new MemoryCache(new MemoryCacheOptions()),
                NullLogger<SatelliteDataService>.Instance);

            var status = await service.SyncSiteAsync("reliance-jamnagar");

            status.State.Should().Be("Ready");
            status.MonthsDone.Should().Be(24);
            status.MonthsTotal.Should().Be(24);
            fetchedSeries.Should().HaveCount(2);
            fetchedSeries.Select(f => f.SeriesId).Should().BeEquivalentTo(new[] { "reliance-jamnagar", "reliance-jamnagar__control" });
            fetchedSeries.Should().OnlyContain(f => f.Gas == "NO2" && f.From == windowStart && f.To == endExclusive);
            stored.Should().HaveCount(48);
        }

        [Fact]
        public async Task SummaryComparison_ValidInBothYearsRule_RequiresTwoMonthsValidAndReliableInBothYears()
        {
            var (_, _, months24) = Get24MonthWindow();
            var settings = BuildTestSettings();
            var dbRows = new List<SatelliteMonthlyEmission>();

            for (int i = 0; i < 24; i++)
            {
                // Reference year: only month index 0 has >=8 valid days; indices 1..11 have cloud gaps (<8 days)
                int refDays = i == 0 ? 15 : 4;
                dbRows.Add(MakeRow("reliance-jamnagar", months24[i], 100.0, i < 12 ? refDays : 15));
                dbRows.Add(MakeRow("reliance-jamnagar__control", months24[i], 40.0, i < 12 ? refDays : 15));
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

            var result = await service.GetMonthlyNo2SeriesAsync("reliance-jamnagar");

            result.PairedReliableMonths.Should().Be(1);
            result.ActivitySignal!.Level.Should().Be("InsufficientData");
            result.ActivitySignal.Label.Should().Be("Not enough reliable data to compare");
            result.ActivitySignal.BasedOnMonthsText.Should().Be("Based on 1 month");
            result.Points[0].IsMonsoonCloudGap.Should().BeFalse();
            result.Points[1].LastYearHasValidData.Should().BeFalse();
            result.Points[1].DiffPercent.Should().BeNull();
        }

        [Fact]
        public async Task UnreliableFlag_MarksControlAbove24MonthP90OrNonPositiveSignal_AndExcludesFromSummary()
        {
            var (_, _, months24) = Get24MonthWindow();
            var settings = BuildTestSettings();
            var dbRows = new List<SatelliteMonthlyEmission>();

            for (int i = 0; i < 24; i++)
            {
                // Baseline months: control ~ 40, site ~ 100 (signal = 60)
                // Month 23 (latest month): control spikes to 140 (> 24-month P90!), site = 200 -> signal 60 but unreliable!
                // Month 22 (second latest): control = 80, site = 75 -> signal = -5 (<= 0, unreliable!)
                // Wait: P90 of twenty-two 40s + 80 + 140 => 90th percentile = 40; BOTH 80 & 140 exceed P90!
                // Let's keep month 21 & 20 & 19 clean at control = 40, site = 100 (diff = 0% -> Similar to last year!)
                double ctrl = i == 23 ? 140.0 : 40.0;
                double site = i == 23 ? 200.0 : (i == 22 ? 35.0 : 100.0); // i==22 has signal = -5 <= 0
                dbRows.Add(MakeRow("reliance-jamnagar", months24[i], site, 15));
                dbRows.Add(MakeRow("reliance-jamnagar__control", months24[i], ctrl, 15));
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

            var result = await service.GetMonthlyNo2SeriesAsync("reliance-jamnagar");

            result.ControlP90Micromol.Should().BeApproximately(40.0, 0.1);
            // Index 11 = month 23 (control spike above 24m P90)
            result.Points[11].IsUnreliable.Should().BeTrue();
            result.Points[11].UnreliableReason.Should().Contain("90th percentile");
            result.Points[11].DiffPercent.Should().BeNull();
            // Index 10 = month 22 (non-positive signal)
            result.Points[10].SiteSignalMicromol.Should().Be(-5.0);
            result.Points[10].IsUnreliable.Should().BeTrue();
            result.Points[10].UnreliableReason.Should().Contain("zero or negative");
            result.Points[10].DiffPercent.Should().BeNull();
            // Last 3 paired reliable months come from indices 7, 8, 9 (all 60 vs 60 => 0% => Similar)
            result.ActivitySignal!.Level.Should().Be("Similar");
            result.ActivitySignal.Label.Should().Be("Similar to last year");
            result.ActivitySignal.BasedOnMonthsText.Should().Be("Based on 3 months");
        }

        [Fact]
        public async Task GetMonthlyNo2SeriesAsync_WhenMonthsMissing_AutoStartsBackgroundSyncAndReturnsPartialPlusSyncStatus()
        {
            var (_, _, months24) = Get24MonthWindow();
            var settings = BuildTestSettings();
            var stored = new ConcurrentDictionary<string, SatelliteMonthlyEmission>();
            // Seed only 10 of 24 months in DB initially
            for (int i = 0; i < 10; i++)
            {
                var r1 = MakeRow("reliance-jamnagar", months24[i], 100.0, 14);
                var r2 = MakeRow("reliance-jamnagar__control", months24[i], 40.0, 14);
                stored[$"{r1.SiteId}|{r1.Month}"] = r1;
                stored[$"{r2.SiteId}|{r2.Month}"] = r2;
            }

            var repoMock = new Mock<ISatelliteEmissionRepository>();
            repoMock
                .Setup(r => r.GetBySiteRangeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, DateTime from, DateTime to, CancellationToken _) =>
                    stored.Values.Where(x => x.SiteId == key && x.FromDateUtc >= from && x.FromDateUtc < to).OrderBy(x => x.FromDateUtc).ToList());
            repoMock
                .Setup(r => r.UpsertMonthlyEmissionsAsync(It.IsAny<IEnumerable<SatelliteMonthlyEmission>>(), It.IsAny<CancellationToken>()))
                .Callback<IEnumerable<SatelliteMonthlyEmission>, CancellationToken>((items, _) =>
                {
                    foreach (var item in items) stored[$"{item.SiteId}|{item.Month}"] = item;
                })
                .Returns(Task.CompletedTask);

            var syncStartedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSyncTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var clientMock = new Mock<ISentinelHubClient>();
            clientMock
                .Setup(c => c.GetMonthlyGasStatisticsForRangeAsync(
                    It.IsAny<IndustrialSiteConfig>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .Returns(async (IndustrialSiteConfig site, string _, DateTime from, DateTime to, CancellationToken _) =>
                {
                    syncStartedTcs.TrySetResult();
                    await releaseSyncTcs.Task;
                    var pts = new List<StatisticalDataPoint>();
                    for (var m = from; m < to; m = m.AddMonths(1))
                    {
                        pts.Add(new StatisticalDataPoint(
                            m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                            m.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                            m,
                            m.AddMonths(1),
                            0.00010,
                            14,
                            true,
                            "Valid"));
                    }
                    return new StatisticalSeriesResponse(site.Id, site.Name, "mol/m²", pts.Count, pts.Count, pts);
                });

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMemoryCache();
            services.AddSingleton(Options.Create(settings));
            services.AddSingleton(Options.Create(new MapboxSettings()));
            services.AddSingleton(Options.Create(new RoboflowSettings()));
            services.AddSingleton(repoMock.Object);
            services.AddSingleton(clientMock.Object);
            services.AddSingleton(Mock.Of<ISatelliteDetectionService>());
            services.AddSingleton(Mock.Of<IMapboxStaticMapService>());
            services.AddSingleton<ISatelliteSyncManager, SatelliteSyncManager>();
            services.AddScoped<ISatelliteDataService, SatelliteDataService>();

            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var satService = scope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
            var syncManager = provider.GetRequiredService<ISatelliteSyncManager>();

            // First call should auto-start background sync and return immediately with Syncing status + 10/24 done
            var initialSeries = await satService.GetMonthlyNo2SeriesAsync("reliance-jamnagar");

            initialSeries.SyncStatus.Should().NotBeNull();
            initialSeries.SyncStatus!.State.Should().Be("Syncing");
            initialSeries.SyncStatus.MonthsDone.Should().Be(10);
            initialSeries.SyncStatus.MonthsTotal.Should().Be(24);
            initialSeries.Points.Should().HaveCount(12);

            // Second call joins existing Syncing job instead of launching duplicate sync
            var joinedSeries = await satService.GetMonthlyNo2SeriesAsync("reliance-jamnagar");
            joinedSeries.SyncStatus!.State.Should().Be("Syncing");

            await syncStartedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            releaseSyncTcs.SetResult();

            // Wait for background sync to finish and transition to Ready
            SatelliteSyncStatusDto? pollStatus = null;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                pollStatus = await syncManager.GetSyncStatusAsync("reliance-jamnagar");
                if (pollStatus.State == "Ready") break;
                await Task.Delay(50);
            }

            pollStatus.Should().NotBeNull();
            pollStatus!.State.Should().Be("Ready");
            pollStatus.MonthsDone.Should().Be(24);
            pollStatus.MonthsTotal.Should().Be(24);
            stored.Should().HaveCount(48);
        }

        [Fact]
        public async Task ExportAndImportSiteData_RoundTripsSiteAndControlRowsWithoutCallingCopernicus()
        {
            var (_, _, months24) = Get24MonthWindow();
            var settings = BuildTestSettings();
            var sourceRows = new List<SatelliteMonthlyEmission>
            {
                MakeRow("reliance-jamnagar", months24[0], 110.0, 12),
                MakeRow("reliance-jamnagar__control", months24[0], 35.0, 12)
            };

            var importedRows = new List<SatelliteMonthlyEmission>();
            var repoMock = new Mock<ISatelliteEmissionRepository>();
            repoMock
                .Setup(r => r.GetBySiteRangeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, DateTime _, DateTime _, CancellationToken _) =>
                    sourceRows.Where(x => x.SiteId == key).ToList());
            repoMock
                .Setup(r => r.UpsertMonthlyEmissionsAsync(It.IsAny<IEnumerable<SatelliteMonthlyEmission>>(), It.IsAny<CancellationToken>()))
                .Callback<IEnumerable<SatelliteMonthlyEmission>, CancellationToken>((items, _) => importedRows.AddRange(items))
                .Returns(Task.CompletedTask);

            var clientMock = new Mock<ISentinelHubClient>(MockBehavior.Strict);
            var service = new SatelliteDataService(
                clientMock.Object,
                Mock.Of<ISatelliteDetectionService>(),
                Mock.Of<IMapboxStaticMapService>(),
                repoMock.Object,
                null,
                Options.Create(settings),
                Options.Create(new MapboxSettings()),
                Options.Create(new RoboflowSettings()),
                new MemoryCache(new MemoryCacheOptions()),
                NullLogger<SatelliteDataService>.Instance);

            var exported = await service.ExportSiteDataAsync("reliance-jamnagar");
            exported.Rows.Should().HaveCount(2);

            var count = await service.ImportSiteDataAsync(exported);
            count.Should().Be(2);
            importedRows.Should().HaveCount(2);
            clientMock.VerifyNoOtherCalls();
        }

        [Fact]
        public void FurnaceHeat_HotPixelThreshold_RequiresBothB12FloorAnd15xMedian()
        {
            // Scene A: 10 total pixels (8 valid -> 80% valid >= 50%), median = 0.20 (1.5x = 0.30 < 0.50 floor)
            // Only pixels > 0.50 qualify (0.55 and 0.75 => count = 2, mean = 0.65)
            var sceneLowMedian = new[] { 0.15, 0.18, 0.20, 0.20, 0.22, 0.45, 0.55, 0.75 };
            var resA = SentinelHubClient.EvaluateHotPixelsFromSamples(sceneLowMedian, totalPixels: 10);
            resA.HasValidData.Should().BeTrue();
            resA.ValidPixelRatio.Should().BeApproximately(0.80, 0.001);
            resA.HotPixelCount.Should().Be(2);
            resA.MeanHotPixelB12.Should().BeApproximately(0.65, 0.001);

            // Scene B: High bright-soil median = 0.40 (1.5x = 0.60 > 0.50 floor)
            // Pixel at 0.55 exceeds 0.50 floor but does NOT exceed 0.60 (1.5x median); only 0.70 and 0.80 qualify!
            var sceneHighMedian = new[] { 0.35, 0.38, 0.40, 0.40, 0.42, 0.55, 0.70, 0.80 };
            var resB = SentinelHubClient.EvaluateHotPixelsFromSamples(sceneHighMedian, totalPixels: 10);
            resB.HasValidData.Should().BeTrue();
            resB.SceneMedianB12.Should().BeApproximately(0.41, 0.001);
            resB.HotPixelCount.Should().Be(2);
            resB.MeanHotPixelB12.Should().BeApproximately(0.75, 0.001);
        }

        [Fact]
        public void FurnaceHeat_ValidPixelRule_RejectsMonthBelow50PercentValidPixels()
        {
            // Only 4 valid pixels out of 10 => 40% < 50% required -> HasValidData = false
            var sparsePixels = new[] { 0.20, 0.25, 0.70, 0.85 };
            var res = SentinelHubClient.EvaluateHotPixelsFromSamples(sparsePixels, totalPixels: 10);
            res.HasValidData.Should().BeFalse();
            res.ValidPixelRatio.Should().BeApproximately(0.40, 0.001);
            res.HotPixelCount.Should().Be(0);

            // Also verify Statistical API JSON parser marks < 50% valid pixels as "No data"
            var json = @"{
              ""data"": [{
                ""interval"": { ""from"": ""2026-07-01T00:00:00Z"", ""to"": ""2026-08-01T00:00:00Z"" },
                ""outputs"": {
                  ""output_b12"": { ""bands"": { ""B0"": { ""stats"": { ""sampleCount"": 100, ""noDataCount"": 65, ""percentiles"": { ""50.0"": 0.22 } } } } },
                  ""output_hot"": { ""bands"": { ""B0"": { ""stats"": { ""sampleCount"": 100, ""noDataCount"": 95, ""mean"": 0.65 } } } }
                }
              }]
            }";
            var parsed = SentinelHubClient.ParseFurnaceHeatResponse(json);
            parsed.Should().HaveCount(1);
            parsed[0].HasValidData.Should().BeFalse();
            parsed[0].ValidPixelRatio.Should().BeApproximately(0.35, 0.001);
            parsed[0].Status.Should().StartWith("No data");
        }

        [Fact]
        public async Task FurnaceHeat_OverlayAndSecondarySignal_FetchesMissingMonthsOnlyForSteelSites()
        {
            var (_, _, months24) = Get24MonthWindow();
            var settings = new SentinelHubSettings
            {
                ClientId = "id",
                ClientSecret = "secret",
                MinFurnaceHeatValidPixelRatio = 0.50,
                FurnaceHeatB12Threshold = 0.50,
                FurnaceHeatMedianMultiplier = 1.5,
                Sites = new List<IndustrialSiteConfig>
                {
                    BuildTestSettings().Sites[0], // SecondarySignal = "None"
                    new()
                    {
                        Id = "tata-steel-kalinganagar",
                        Name = "Tata Steel Kalinganagar",
                        CompanySymbol = "TATASTEEL",
                        Sector = "Steel/Metals",
                        SecondarySignal = "FurnaceHeat",
                        BoundingBox = new[] { 85.955, 20.965, 86.025, 21.025 },
                        PlantCoreBoundingBox = new[] { 85.992, 20.968, 86.022, 21.002 }
                    }
                }
            };

            // Seed 21 closed months in DB for tata-steel-kalinganagar__furnace_heat (indices 0..20); leave 21..23 missing
            var stored = new ConcurrentDictionary<string, SatelliteMonthlyEmission>();
            for (int i = 0; i < 21; i++)
            {
                int hotCount = i < 12 ? 20 : 30;
                int usableDates = i == 15 ? 1 : 4; // index 15 (month 3 of thisYear) has only 1 usable date -> Not reliable
                double validRatio = 0.85;
                var m = months24[i];
                stored[$"tata-steel-kalinganagar__furnace_heat|{m:yyyy-MM}"] = new SatelliteMonthlyEmission
                {
                    SiteId = "tata-steel-kalinganagar__furnace_heat",
                    CompanySymbol = "TATASTEEL",
                    Month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    MonthLabel = m.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromDateUtc = m,
                    ToDateUtc = m.AddMonths(1),
                    No2SampleCount = usableDates,
                    MeanNo2 = hotCount,
                    MeanSo2 = 2.0,
                    So2SampleCount = 5,
                    Sentinel2SampleCount = hotCount,
                    BuiltUpPercent = validRatio,
                    HeatIntensity = 0.65,
                    HasValidSentinel2 = usableDates >= 2,
                    IsMonthClosed = true,
                    FetchedAtUtc = DateTime.UtcNow
                };
            }

            var repoMock = new Mock<ISatelliteEmissionRepository>();
            repoMock
                .Setup(r => r.GetBySiteRangeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, DateTime from, DateTime to, CancellationToken _) =>
                    stored.Values.Where(x => x.SiteId == key && x.FromDateUtc >= from && x.FromDateUtc < to).OrderBy(x => x.FromDateUtc).ToList());
            repoMock
                .Setup(r => r.UpsertMonthlyEmissionsAsync(It.IsAny<IEnumerable<SatelliteMonthlyEmission>>(), It.IsAny<CancellationToken>()))
                .Callback<IEnumerable<SatelliteMonthlyEmission>, CancellationToken>((items, _) =>
                {
                    foreach (var item in items) stored[$"{item.SiteId}|{item.Month}"] = item;
                })
                .Returns(Task.CompletedTask);

            var requestedRanges = new List<(DateTime From, DateTime To)>();
            var clientMock = new Mock<ISentinelHubClient>();
            clientMock
                .Setup(c => c.GetMonthlyFurnaceHeatForRangeAsync(
                    It.IsAny<IndustrialSiteConfig>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IndustrialSiteConfig site, DateTime from, DateTime to, CancellationToken _) =>
                {
                    requestedRanges.Add((from, to));
                    var pts = new List<FurnaceHeatDataPoint>();
                    for (var m = from; m < to; m = m.AddMonths(1))
                    {
                        pts.Add(new FurnaceHeatDataPoint(
                            m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                            m.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                            m,
                            m.AddMonths(1),
                            30,
                            0.90,
                            true,
                            0.20,
                            0.68,
                            "Valid",
                            UsableDateCount: 4,
                            PlantMeanHotPixels: 30,
                            ControlMeanHotPixels: 3,
                            ControlUsableDateCount: 5,
                            IsUnreliable: false,
                            UnreliableReason: null));
                    }
                    return new FurnaceHeatSeriesResponse(site.Id, site.Name, pts.Count, pts.Count, pts);
                });

            var service = new SatelliteDataService(
                clientMock.Object,
                Mock.Of<ISatelliteDetectionService>(),
                Mock.Of<IMapboxStaticMapService>(),
                repoMock.Object,
                null,
                Options.Create(settings),
                Options.Create(new MapboxSettings()),
                Options.Create(new RoboflowSettings()),
                new MemoryCache(new MemoryCacheOptions()),
                NullLogger<SatelliteDataService>.Instance);

            // 1. Oil & Gas site has SecondarySignal = None and makes ZERO Copernicus furnace heat calls
            var oilRes = await service.GetMonthlyFurnaceHeatSeriesAsync("reliance-jamnagar");
            oilRes.SecondarySignal.Should().Be("None");
            oilRes.Points.Should().BeEmpty();
            requestedRanges.Should().BeEmpty();

            // 2. Steel site skips the 21 cached months and fetches ONLY months 21..23
            var steelRes = await service.GetMonthlyFurnaceHeatSeriesAsync("tata-steel-kalinganagar");
            requestedRanges.Should().HaveCount(1);
            requestedRanges[0].From.Should().Be(months24[21]);
            requestedRanges[0].To.Should().Be(months24[23].AddMonths(1));

            steelRes.Points.Should().HaveCount(12);
            steelRes.Points[3].HasValidData.Should().BeFalse(); // 1 usable date -> Not reliable
            steelRes.Points[3].IsUnreliable.Should().BeTrue();
            steelRes.Points[3].DiffPercent.Should().BeNull();
            steelRes.Points[11].HotPixelCount.Should().Be(30);
            steelRes.Points[11].LastYearHotPixelCount.Should().Be(20);
            steelRes.Points[11].DiffPercent.Should().BeApproximately(50.0, 0.1);
            steelRes.ActivitySignal!.Level.Should().Be("Higher");
            steelRes.ActivitySignal.Label.Should().Be("Furnace hot spots higher than last year");
            steelRes.ActivitySignal.BasedOnMonthsText.Should().Be("Based on 3 months");
        }

        [Fact]
        public void FurnaceHeat_MonthRules_EnforcesNoDataOneDayAndControlComparison()
        {
            // 0 usable dates => No data
            var noData = SentinelHubClient.EvaluateFurnaceHeatMonthRule(0, 25.0, 2.0);
            noData.HasValidData.Should().BeFalse();
            noData.IsUnreliable.Should().BeFalse();
            noData.Status.Should().Contain("No data");

            // Exactly 1 usable date => Not reliable
            var oneDay = SentinelHubClient.EvaluateFurnaceHeatMonthRule(1, 25.0, 2.0);
            oneDay.HasValidData.Should().BeFalse();
            oneDay.IsUnreliable.Should().BeTrue();
            oneDay.Status.Should().Contain("Not reliable");

            // Control mean >= Plant mean => Not reliable (e.g. dry soil in spring)
            var ctrlHigh = SentinelHubClient.EvaluateFurnaceHeatMonthRule(4, 25.0, 25.0);
            ctrlHigh.HasValidData.Should().BeFalse();
            ctrlHigh.IsUnreliable.Should().BeTrue();
            ctrlHigh.UnreliableReason.Should().Contain("dry soil");

            var ctrlHigher = SentinelHubClient.EvaluateFurnaceHeatMonthRule(4, 25.0, 40.0);
            ctrlHigher.HasValidData.Should().BeFalse();
            ctrlHigher.IsUnreliable.Should().BeTrue();

            // >= 2 usable dates and Plant > Control => Valid
            var valid = SentinelHubClient.EvaluateFurnaceHeatMonthRule(4, 25.0, 5.0);
            valid.HasValidData.Should().BeTrue();
            valid.IsUnreliable.Should().BeFalse();
        }

        [Fact]
        public void FurnaceHeat_ThresholdConfig_RespectsPerSiteAndGlobalSettings()
        {
            var globalSettings = new SentinelHubSettings
            {
                FurnaceHeatB12Threshold = 0.55,
                MinFurnaceHeatValidPixelRatio = 0.60
            };

            var defaultSite = new IndustrialSiteConfig { Id = "site-a" };
            defaultSite.GetEffectiveHotPixelB12Threshold(globalSettings).Should().Be(0.55);
            defaultSite.GetEffectiveMinValidPixelRatio(globalSettings).Should().Be(0.60);

            var overrideSite = new IndustrialSiteConfig
            {
                Id = "site-b",
                HotPixelB12Threshold = 0.45,
                MinValidPixelRatio = 0.50,
                PlantCoreBoundingBox = new[] { 85.992, 20.968, 86.022, 21.002 },
                HeatControlBoundingBox = new[] { 86.145, 20.900, 86.175, 20.934 }
            };
            overrideSite.GetEffectiveHotPixelB12Threshold(globalSettings).Should().Be(0.45);
            overrideSite.GetEffectiveMinValidPixelRatio(globalSettings).Should().Be(0.50);
            overrideSite.GetEffectiveHeatControlBoundingBox().Should().Equal(new[] { 86.145, 20.900, 86.175, 20.934 });
        }

        [Fact]
        public void FurnaceHeat_OverlayMonthMatching_PairsSameCalendarMonthOneYearEarlierAnd20PercentBand()
        {
            var (_, _, months24) = Get24MonthWindow();
            var site = new IndustrialSiteConfig
            {
                Id = "tata-steel-kalinganagar",
                Name = "Tata Steel Kalinganagar",
                CompanySymbol = "TATASTEEL",
                Sector = "Steel/Metals",
                SecondarySignal = "FurnaceHeat",
                BoundingBox = new[] { 85.955, 20.965, 86.025, 21.025 },
                PlantCoreBoundingBox = new[] { 85.992, 20.968, 86.022, 21.002 },
                HeatControlBoundingBox = new[] { 86.145, 20.900, 86.175, 20.934 }
            };

            // Seed all 24 months: last 3 months are +10% (22 vs 20) -> within +-20% -> "Similar to last year"
            var rows = new List<SatelliteMonthlyEmission>();
            for (int i = 0; i < 24; i++)
            {
                var m = months24[i];
                double plantMean = i < 12 ? 20.0 : 22.0;
                rows.Add(new SatelliteMonthlyEmission
                {
                    SiteId = "tata-steel-kalinganagar__furnace_heat",
                    CompanySymbol = "TATASTEEL",
                    Month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    MonthLabel = m.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    FromDateUtc = m,
                    ToDateUtc = m.AddMonths(1),
                    No2SampleCount = 4,
                    MeanNo2 = plantMean,
                    MeanSo2 = 2.0,
                    So2SampleCount = 6,
                    Sentinel2SampleCount = (int)plantMean,
                    BuiltUpPercent = 0.90,
                    HasValidSentinel2 = true,
                    IsMonthClosed = true,
                    FetchedAtUtc = DateTime.UtcNow
                });
            }

            var dto = SatelliteDataService.BuildFurnaceHeatOverlayDto(site, rows, 0.50, 0.50, 1.5);
            dto.Points.Should().HaveCount(12);
            dto.Points[0].Month.Should().Be(months24[12].ToString("yyyy-MM", CultureInfo.InvariantCulture));
            dto.Points[0].LastYearMonth.Should().Be(months24[0].ToString("yyyy-MM", CultureInfo.InvariantCulture));
            dto.Points[0].ControlHotPixelCount.Should().Be(2);
            dto.Points[0].UsableDateCount.Should().Be(4);
            dto.ActivitySignal!.Level.Should().Be("Similar");
            dto.ActivitySignal.Label.Should().Be("Similar to last year");
            dto.ActivitySignal.BasedOnMonthsText.Should().Be("Based on 3 months");
        }
    }
}
