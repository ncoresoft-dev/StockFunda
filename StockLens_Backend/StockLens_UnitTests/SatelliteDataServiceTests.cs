using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Services;
using StockLens_DataLayer.Entities;
using StockLens_Infrastructure.ExternalServices.Copernicus;
using StockLens_Infrastructure.ExternalServices.Mapbox;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace StockLens_UnitTests
{
    public class SatelliteDataServiceTests
    {
        private readonly Mock<ISentinelHubClient> _clientMock;
        private readonly Mock<ISatelliteDetectionService> _detectionMock;
        private readonly Mock<IMapboxStaticMapService> _mapboxMock;
        private readonly IMemoryCache _memoryCache;
        private readonly SentinelHubSettings _settings;
        private readonly MapboxSettings _mapboxSettings;

        public SatelliteDataServiceTests()
        {
            _clientMock = new Mock<ISentinelHubClient>();
            _detectionMock = new Mock<ISatelliteDetectionService>();
            _mapboxMock = new Mock<IMapboxStaticMapService>();
            _mapboxMock.Setup(m => m.IsConfigured).Returns(true);
            _memoryCache = new MemoryCache(new MemoryCacheOptions());
            _mapboxSettings = new MapboxSettings
            {
                AccessToken = "pk.test_token_123",
                ImageWidth = 1024,
                ImageHeight = 1024
            };
            _settings = new SentinelHubSettings
            {
                ClientId = "test_client_id",
                ClientSecret = "test_client_secret",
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
                        Description = "Jamnagar petroleum refinery complex",
                        BoundingBox = new[] { 69.820, 22.300, 69.910, 22.390 },
                        ControlBoundingBox = new[] { 69.820, 22.140, 69.910, 22.230 },
                        CenterLon = 69.865,
                        CenterLat = 22.349,
                        Zoom = 16.0,
                        ImageDaysBack = 90,
                        MaxCloudCoverage = 20
                    }
                }
            };
        }

        private SatelliteDataService CreateService(IMemoryCache? cache = null)
        {
            return new SatelliteDataService(
                _clientMock.Object,
                _detectionMock.Object,
                _mapboxMock.Object,
                Options.Create(_settings),
                Options.Create(_mapboxSettings),
                cache ?? _memoryCache,
                NullLogger<SatelliteDataService>.Instance);
        }

        [Fact]
        public async Task GetConfiguredSitesAsync_ReturnsConfiguredSitesWithSingleControlAndSector()
        {
            var service = CreateService();

            var sites = await service.GetConfiguredSitesAsync();

            sites.Should().HaveCount(1);
            sites[0].Id.Should().Be("reliance-jamnagar");
            sites[0].CompanySymbol.Should().Be("RELIANCE");
            sites[0].Sector.Should().Be("Oil & Gas");
            sites[0].BoundingBox.Should().HaveCount(4);
            sites[0].ControlBoundingBox.Should().HaveCount(4);
        }

        [Fact]
        public async Task GetRecentSatelliteImageAsync_ReturnsValidDataUrlAndMetadata()
        {
            var dummyBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
            _mapboxMock
                .Setup(m => m.GetStaticSatelliteImageAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((dummyBytes, "image/jpeg", 1024, 1024));

            var service = CreateService();
            var result = await service.GetRecentSatelliteImageAsync("reliance-jamnagar", refresh: true);

            result.Should().NotBeNull();
            result.SiteId.Should().Be("reliance-jamnagar");
            result.ContentType.Should().Be("image/jpeg");
            result.Width.Should().Be(1024);
            result.Height.Should().Be(1024);
            result.ImageDataUrl.Should().StartWith("data:image/jpeg;base64,");
        }

        [Fact]
        public async Task GetSiteActivityDashboardAsync_WhenMapboxImageFails_ThrowsException()
        {
            _mapboxMock
                .Setup(m => m.GetStaticSatelliteImageAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("Simulated Mapbox API error", null, HttpStatusCode.BadGateway));

            var service = CreateService();
            var act = async () => await service.GetSiteActivityDashboardAsync("reliance-jamnagar", refresh: true);
            await act.Should().ThrowAsync<HttpRequestException>().WithMessage("*Mapbox*");
        }

        [Fact]
        public async Task GetRecentSatelliteImageAsync_WhenCachedOnDisk_DoesNotCallMapboxApi()
        {
            var dummyBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
            _mapboxMock
                .Setup(m => m.GetStaticSatelliteImageAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((dummyBytes, "image/jpeg", 1024, 1024));

            var service = CreateService();
            var img1 = await service.GetRecentSatelliteImageAsync("reliance-jamnagar", refresh: true);
            img1.Should().NotBeNull();

            var service2 = CreateService(new MemoryCache(new MemoryCacheOptions()));
            var img2 = await service2.GetRecentSatelliteImageAsync("reliance-jamnagar", refresh: false);

            img2.Should().NotBeNull();
            _mapboxMock.Verify(m => m.GetStaticSatelliteImageAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task GetSiteActivityDashboardAsync_WhenBothSucceed_Returns12MonthOverlayDashboard()
        {
            var dummyBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
            _mapboxMock
                .Setup(m => m.GetStaticSatelliteImageAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((dummyBytes, "image/jpeg", 1024, 1024));

            var service = CreateService();
            var result = await service.GetSiteActivityDashboardAsync("reliance-jamnagar");

            result.Should().NotBeNull();
            result.Site.Id.Should().Be("reliance-jamnagar");
            result.Image.Should().NotBeNull();
            result.Image!.Width.Should().Be(1024);
            result.No2Series.Should().NotBeNull();
            result.No2Series!.Points.Should().HaveCount(12);
        }

        [Fact]
        public async Task GetFacilityDetectionAsync_ReturnsDetectionResult()
        {
            var dummyBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
            _mapboxMock
                .Setup(m => m.GetStaticSatelliteImageAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((dummyBytes, "image/jpeg", 1024, 1024));

            var detectionResult = new SatelliteDetectionResult(
                SiteId: "reliance-jamnagar",
                Source: "RoboflowVision",
                Summary: "Detected 30 storage tanks.",
                TotalTanks: 30,
                TotalBuildings: 0,
                TotalUnits: 0,
                Objects: new List<FacilityDetectedObject>
                {
                    new("det_1", "Crude Storage Tank #1", "tank", 0.95, 30.5, 40.2, 5.0, 5.0, "North tank farm")
                });

            _detectionMock
                .Setup(d => d.DetectFacilitiesAsync(It.IsAny<IndustrialSiteConfig>(), It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(detectionResult);

            var service = CreateService();
            var result = await service.GetFacilityDetectionAsync("reliance-jamnagar");

            result.Should().NotBeNull();
            result.TotalTanks.Should().Be(30);
            result.Objects.Should().HaveCount(1);
            result.Objects[0].Category.Should().Be("tank");
        }

        [Fact]
        public async Task GetFacilityDetectionAsync_RunsHdTileGridScan_AndDeduplicatesOverlappingTanks()
        {
            var storageCachePath = Path.Combine(AppContext.BaseDirectory, "SatelliteStorage", "reliance-jamnagar_detection_grid_v3.json");
            if (File.Exists(storageCachePath)) File.Delete(storageCachePath);

            try
            {
                var dummyBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
                _mapboxMock
                    .Setup(m => m.GetStaticSatelliteImageForBoundsAsync(
                        It.IsAny<double>(), It.IsAny<double>(), It.IsAny<double>(), It.IsAny<double>(),
                        It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((dummyBytes, "image/jpeg", 1024, 1024));

                int callIndex = 0;
                _detectionMock
                    .Setup(d => d.DetectFacilitiesForTileAsync(
                        It.IsAny<IndustrialSiteConfig>(), It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(() =>
                    {
                        int idx = Interlocked.Increment(ref callIndex) - 1;
                        if (idx == 0)
                            return new SatelliteDetectionResult("reliance-jamnagar", "RoboflowVision", "", 1, 0, 0,
                                new List<FacilityDetectedObject> { new("t0", "Tank 001", "tank", 0.92, 89.0, 20.0, 6.0, 6.0, "Edge tank") });
                        if (idx == 1)
                            return new SatelliteDetectionResult("reliance-jamnagar", "RoboflowVision", "", 1, 0, 0,
                                new List<FacilityDetectedObject> { new("t1", "Tank 001", "tank", 0.99, 1.0, 20.0, 6.0, 6.0, "Same tank") });
                        if (idx == 3)
                            return new SatelliteDetectionResult("reliance-jamnagar", "RoboflowVision", "", 1, 0, 0,
                                new List<FacilityDetectedObject> { new("t3", "Tank 001", "tank", 0.97, 50.0, 50.0, 5.0, 5.0, "Unique SE tank") });
                        return new SatelliteDetectionResult("reliance-jamnagar", "RoboflowVision", "", 0, 0, 0, new List<FacilityDetectedObject>());
                    });

                var roboflowOpts = Options.Create(new RoboflowSettings
                {
                    ApiKey = "test_key",
                    EnableHdTileGridScan = true,
                    TileGridSize = 2,
                    TileOverlapFraction = 0.12,
                    TileMaxConcurrency = 1
                });

                var service = new SatelliteDataService(
                    _clientMock.Object,
                    _detectionMock.Object,
                    _mapboxMock.Object,
                    null,
                    Options.Create(_settings),
                    Options.Create(_mapboxSettings),
                    roboflowOpts,
                    _memoryCache,
                    NullLogger<SatelliteDataService>.Instance);

                var result = await service.GetFacilityDetectionAsync("reliance-jamnagar", refresh: true);

                result.Should().NotBeNull();
                result.TotalTanks.Should().Be(2);
                result.Objects.Should().HaveCount(2);
                result.Objects[0].Label.Should().Be("Tank 001");
                result.Objects[1].Label.Should().Be("Tank 002");
            }
            finally
            {
                if (File.Exists(storageCachePath)) File.Delete(storageCachePath);
            }
        }

        [Fact]
        public async Task DetectFacilitiesForTileAsync_ExcludesBuildingsWaterBodiesAndTerrain()
        {
            var workflowJson = @"{
              ""outputs"": [{
                ""survey_report"": {
                  ""image_size_px"": [2048, 2048],
                  ""storage_tanks"": [
                    { ""id"": ""Tank 001"", ""assessment"": ""Oil storage tank"", ""bbox_xyxy_px"": [100, 100, 180, 180] }
                  ],
                  ""infrastructure"": [
                    { ""id"": ""W001"", ""category"": ""water_body"", ""bbox_xyxy_px"": [300, 300, 600, 600] },
                    { ""id"": ""B001"", ""category"": ""building"", ""bbox_xyxy_px"": [1300, 400, 1500, 550] },
                    { ""id"": ""U001"", ""category"": ""processing_unit"", ""bbox_xyxy_px"": [400, 100, 600, 250] }
                  ]
                }
              }]
            }";

            using var httpClient = new HttpClient(new StubHttpMessageHandler(workflowJson));
            var detectionSvc = new SatelliteDetectionService(
                httpClient,
                Options.Create(new RoboflowSettings { ApiKey = "test_key", WorkflowId = "wf_test" }),
                NullLogger<SatelliteDetectionService>.Instance);

            var res = await detectionSvc.DetectFacilitiesForTileAsync(_settings.Sites[0], new byte[] { 0xFF, 0xD8, 0xFF }, "image/jpeg");

            res.Should().NotBeNull();
            res!.TotalTanks.Should().Be(1);
            res.Objects.Should().OnlyContain(o => o.Category == "tank");
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly string _json;
            public StubHttpMessageHandler(string json) => _json = json;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_json, Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
