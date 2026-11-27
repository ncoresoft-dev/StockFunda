using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_BusinessLayer.Services
{
    public class SatelliteSyncManager : ISatelliteSyncManager
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SatelliteSyncManager> _logger;
        private readonly ConcurrentDictionary<string, SatelliteSyncStatusDto> _states = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _siteGates = new(StringComparer.OrdinalIgnoreCase);

        public SatelliteSyncManager(
            IServiceScopeFactory scopeFactory,
            ILogger<SatelliteSyncManager> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public SatelliteSyncStatusDto? GetCachedSyncState(string siteId)
        {
            if (string.IsNullOrWhiteSpace(siteId)) return null;
            return _states.TryGetValue(siteId.Trim(), out var state) ? CloneStatus(state) : null;
        }

        public async Task<SatelliteSyncStatusDto> StartSyncAsync(string siteId, bool forceRefresh = false, CancellationToken cancellationToken = default)
        {
            var normalizedId = siteId.Trim();
            var gate = _siteGates.GetOrAdd(normalizedId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (_states.TryGetValue(normalizedId, out var existing) &&
                    string.Equals(existing.State, "Syncing", StringComparison.OrdinalIgnoreCase))
                {
                    return CloneStatus(existing);
                }

                // Compute initial DB progress before spawning worker
                SatelliteSyncStatusDto initialStatus;
                using (var initScope = _scopeFactory.CreateScope())
                {
                    var satService = initScope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                    initialStatus = await satService.GetSiteSyncStatusAsync(normalizedId, cancellationToken);
                }

                if (!forceRefresh && string.Equals(initialStatus.State, "Ready", StringComparison.OrdinalIgnoreCase))
                {
                    _states[normalizedId] = CloneStatus(initialStatus);
                    return initialStatus;
                }

                initialStatus.State = "Syncing";
                initialStatus.LastError = null;
                initialStatus.StartedAtUtc = DateTime.UtcNow;
                initialStatus.CompletedAtUtc = null;
                _states[normalizedId] = CloneStatus(initialStatus);

                _ = Task.Run(async () =>
                {
                    var progress = new Progress<SatelliteSyncProgress>(p =>
                    {
                        if (_states.TryGetValue(normalizedId, out var current))
                        {
                            current.MonthsDone = p.MonthsDone;
                            current.MonthsTotal = p.MonthsTotal;
                            current.State = "Syncing";
                        }
                    });

                    try
                    {
                        using var workScope = _scopeFactory.CreateScope();
                        var satService = workScope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                        var completed = await satService.SyncSiteAsync(normalizedId, forceRefresh, progress, CancellationToken.None);
                        completed.StartedAtUtc = initialStatus.StartedAtUtc;
                        completed.CompletedAtUtc = DateTime.UtcNow;
                        _states[normalizedId] = CloneStatus(completed);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[SatelliteSyncManager] Background sync failed for {SiteId}: {Message}", normalizedId, ex.Message);
                        try
                        {
                            using var errScope = _scopeFactory.CreateScope();
                            var satService = errScope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                            var fallbackStatus = await satService.GetSiteSyncStatusAsync(normalizedId, CancellationToken.None);
                            fallbackStatus.State = "Partial";
                            fallbackStatus.LastError = ex.Message;
                            fallbackStatus.StartedAtUtc = initialStatus.StartedAtUtc;
                            fallbackStatus.CompletedAtUtc = DateTime.UtcNow;
                            _states[normalizedId] = CloneStatus(fallbackStatus);
                        }
                        catch
                        {
                            if (_states.TryGetValue(normalizedId, out var current))
                            {
                                current.State = "Partial";
                                current.LastError = ex.Message;
                                current.CompletedAtUtc = DateTime.UtcNow;
                            }
                        }
                    }
                }, CancellationToken.None);

                return CloneStatus(initialStatus);
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<SatelliteSyncStatusDto> GetSyncStatusAsync(string siteId, CancellationToken cancellationToken = default)
        {
            var normalizedId = siteId.Trim();
            if (_states.TryGetValue(normalizedId, out var cached) &&
                string.Equals(cached.State, "Syncing", StringComparison.OrdinalIgnoreCase))
            {
                return CloneStatus(cached);
            }

            using var scope = _scopeFactory.CreateScope();
            var satService = scope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
            var dbStatus = await satService.GetSiteSyncStatusAsync(normalizedId, cancellationToken);

            if (cached != null)
            {
                dbStatus.ElapsedMs ??= cached.ElapsedMs;
                dbStatus.CopernicusCalls ??= cached.CopernicusCalls;
                dbStatus.EstimatedProcessingUnits ??= cached.EstimatedProcessingUnits;
                dbStatus.StartedAtUtc ??= cached.StartedAtUtc;
                dbStatus.CompletedAtUtc ??= cached.CompletedAtUtc;
                if (!string.Equals(dbStatus.State, "Ready", StringComparison.OrdinalIgnoreCase))
                {
                    dbStatus.LastError ??= cached.LastError;
                }
            }

            return dbStatus;
        }

        public Task<SatelliteSyncStatusDto> StartFurnaceHeatSyncAsync(string siteId, bool forceRefresh = false, CancellationToken cancellationToken = default)
        {
            var heatSyncKey = $"{siteId.Trim().ToLowerInvariant()}__furnace_heat";
            return StartKeyedSyncAsync(
                heatSyncKey,
                forceRefresh,
                (svc, ct) => svc.GetFurnaceHeatSyncStatusAsync(siteId, ct),
                (svc, prog, ct) => svc.SyncFurnaceHeatAsync(siteId, forceRefresh, prog, ct),
                cancellationToken);
        }

        private async Task<SatelliteSyncStatusDto> StartKeyedSyncAsync(
            string syncKey,
            bool forceRefresh,
            Func<ISatelliteDataService, CancellationToken, Task<SatelliteSyncStatusDto>> getStatus,
            Func<ISatelliteDataService, IProgress<SatelliteSyncProgress>, CancellationToken, Task<SatelliteSyncStatusDto>> runSync,
            CancellationToken cancellationToken)
        {
            var gate = _siteGates.GetOrAdd(syncKey, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (_states.TryGetValue(syncKey, out var existing) &&
                    string.Equals(existing.State, "Syncing", StringComparison.OrdinalIgnoreCase))
                {
                    return CloneStatus(existing);
                }

                SatelliteSyncStatusDto initialStatus;
                using (var initScope = _scopeFactory.CreateScope())
                {
                    var satService = initScope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                    initialStatus = await getStatus(satService, cancellationToken);
                }

                if (!forceRefresh && string.Equals(initialStatus.State, "Ready", StringComparison.OrdinalIgnoreCase))
                {
                    _states[syncKey] = CloneStatus(initialStatus);
                    return initialStatus;
                }

                initialStatus.State = "Syncing";
                initialStatus.LastError = null;
                initialStatus.StartedAtUtc = DateTime.UtcNow;
                initialStatus.CompletedAtUtc = null;
                _states[syncKey] = CloneStatus(initialStatus);

                _ = Task.Run(async () =>
                {
                    var progress = new Progress<SatelliteSyncProgress>(p =>
                    {
                        if (_states.TryGetValue(syncKey, out var current))
                        {
                            current.MonthsDone = p.MonthsDone;
                            current.MonthsTotal = p.MonthsTotal;
                            current.State = "Syncing";
                        }
                    });

                    try
                    {
                        using var workScope = _scopeFactory.CreateScope();
                        var satService = workScope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                        var completed = await runSync(satService, progress, CancellationToken.None);
                        completed.StartedAtUtc = initialStatus.StartedAtUtc;
                        completed.CompletedAtUtc = DateTime.UtcNow;
                        _states[syncKey] = CloneStatus(completed);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[SatelliteSyncManager] Background sync failed for {SyncKey}: {Message}", syncKey, ex.Message);
                        try
                        {
                            using var errScope = _scopeFactory.CreateScope();
                            var satService = errScope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                            var fallbackStatus = await getStatus(satService, CancellationToken.None);
                            fallbackStatus.State = "Partial";
                            fallbackStatus.LastError = ex.Message;
                            fallbackStatus.StartedAtUtc = initialStatus.StartedAtUtc;
                            fallbackStatus.CompletedAtUtc = DateTime.UtcNow;
                            _states[syncKey] = CloneStatus(fallbackStatus);
                        }
                        catch
                        {
                            if (_states.TryGetValue(syncKey, out var current))
                            {
                                current.State = "Partial";
                                current.LastError = ex.Message;
                                current.CompletedAtUtc = DateTime.UtcNow;
                            }
                        }
                    }
                }, CancellationToken.None);

                return CloneStatus(initialStatus);
            }
            finally
            {
                gate.Release();
            }
        }

        private static SatelliteSyncStatusDto CloneStatus(SatelliteSyncStatusDto src)
        {
            return new SatelliteSyncStatusDto
            {
                SiteId = src.SiteId,
                State = src.State,
                MonthsDone = src.MonthsDone,
                MonthsTotal = src.MonthsTotal,
                ElapsedMs = src.ElapsedMs,
                CopernicusCalls = src.CopernicusCalls,
                EstimatedProcessingUnits = src.EstimatedProcessingUnits,
                LastError = src.LastError,
                StartedAtUtc = src.StartedAtUtc,
                CompletedAtUtc = src.CompletedAtUtc,
                SeriesProgress = src.SeriesProgress?.Select(s => new SatelliteSeriesProgressDto
                {
                    SeriesKey = s.SeriesKey,
                    Label = s.Label,
                    MonthsDone = s.MonthsDone,
                    MonthsTotal = s.MonthsTotal
                }).ToList() ?? new List<SatelliteSeriesProgressDto>()
            };
        }
    }
}
