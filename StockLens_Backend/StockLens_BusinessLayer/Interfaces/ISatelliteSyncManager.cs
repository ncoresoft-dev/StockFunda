using StockLens_BusinessLayer.DTOs;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_BusinessLayer.Interfaces
{
    public sealed record SatelliteSyncProgress(
        string SiteId,
        int MonthsDone,
        int MonthsTotal,
        string? Stage = null);

    public interface ISatelliteSyncManager
    {
        Task<SatelliteSyncStatusDto> StartSyncAsync(string siteId, bool forceRefresh = false, CancellationToken cancellationToken = default);
        Task<SatelliteSyncStatusDto> StartFurnaceHeatSyncAsync(string siteId, bool forceRefresh = false, CancellationToken cancellationToken = default);
        Task<SatelliteSyncStatusDto> GetSyncStatusAsync(string siteId, CancellationToken cancellationToken = default);
        SatelliteSyncStatusDto? GetCachedSyncState(string siteId);
    }
}
