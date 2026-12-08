using StockLens_BusinessLayer.DTOs;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_BusinessLayer.Interfaces
{
    public interface ISatelliteDataService
    {
        Task<IReadOnlyList<IndustrialSiteDto>> GetConfiguredSitesAsync(CancellationToken cancellationToken = default);
        Task<SatelliteImageDto> GetRecentSatelliteImageAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default);
        Task<(byte[] Bytes, string ContentType)> GetRawSatelliteImageAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default);
        Task<MonthlyNo2SeriesDto> GetMonthlyNo2SeriesAsync(string? siteId = null, int? months = null, bool refresh = false, CancellationToken cancellationToken = default);
        Task<FurnaceHeatSeriesDto> GetMonthlyFurnaceHeatSeriesAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default);
        Task<SatelliteActivityDashboardDto> GetSiteActivityDashboardAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default);
        Task<SatelliteDetectionResponseDto> GetFacilityDetectionAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default);

        Task<SatelliteSyncStatusDto> SyncSiteAsync(
            string siteId,
            bool forceRefresh = false,
            IProgress<SatelliteSyncProgress>? progress = null,
            CancellationToken cancellationToken = default);

        Task<SatelliteSyncStatusDto> GetSiteSyncStatusAsync(string siteId, CancellationToken cancellationToken = default);

        Task<SatelliteSyncStatusDto> SyncFurnaceHeatAsync(
            string siteId,
            bool forceRefresh = false,
            IProgress<SatelliteSyncProgress>? progress = null,
            CancellationToken cancellationToken = default);

        Task<SatelliteSyncStatusDto> GetFurnaceHeatSyncStatusAsync(string siteId, CancellationToken cancellationToken = default);

        Task<SatelliteSiteExportDto> ExportSiteDataAsync(string siteId, CancellationToken cancellationToken = default);
        Task<int> ImportSiteDataAsync(SatelliteSiteExportDto payload, CancellationToken cancellationToken = default);
        Task<PortMaritimeTrafficDto> GetPortMaritimeTrafficAsync(string? siteId = null, bool refresh = false, CancellationToken cancellationToken = default);
    }
}
