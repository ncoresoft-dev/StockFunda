using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.DataContext;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.Repositories
{
    public class PortVesselSnapshotRepository : IPortVesselSnapshotRepository
    {
        private readonly StockLensDataContext _db;
        private readonly ILogger<PortVesselSnapshotRepository> _logger;

        private static readonly TimeSpan IstOffset = TimeSpan.FromHours(5.5);

        public PortVesselSnapshotRepository(
            StockLensDataContext db,
            ILogger<PortVesselSnapshotRepository> logger)
        {
            _db = db;
            _logger = logger;
        }

        public async Task SaveSnapshotIfDueAsync(
            string siteId,
            DateTime snapshotAtUtc,
            IReadOnlyList<PortVesselSnapshot> vessels,
            TimeSpan minInterval,
            CancellationToken cancellationToken = default)
        {
            if (vessels == null || vessels.Count == 0) return;

            var lastSnapshotAt = await _db.PortVesselSnapshots
                .Where(x => x.SiteId == siteId)
                .MaxAsync(x => (DateTime?)x.SnapshotAtUtc, cancellationToken);

            if (lastSnapshotAt.HasValue && (snapshotAtUtc - lastSnapshotAt.Value) < minInterval)
            {
                return;
            }

            var dateIst = snapshotAtUtc.Add(IstOffset).Date;
            foreach (var v in vessels)
            {
                v.SiteId = siteId;
                v.SnapshotAtUtc = snapshotAtUtc;
                v.SnapshotDateIst = dateIst;
            }

            await _db.PortVesselSnapshots.AddRangeAsync(vessels, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);

            // Roll up raw snapshots into 1-row-per-day PortDailySummaries, then bulk-purge raw rows older than Yesterday
            await RollupAndPurgeOldSnapshotsAsync(siteId, cancellationToken);
        }

        public async Task<IReadOnlyList<PortDailySummaryRecord>> GetDailySummariesAsync(
            string siteId,
            int days = 30,
            CancellationToken cancellationToken = default)
        {
            var todayIst = DateTime.UtcNow.Add(IstOffset).Date;
            var fromDateIst = todayIst.AddDays(-(Math.Max(1, days) - 1));

            // Ensure any unrolled raw snapshots (e.g. from before this upgrade) are rolled up first
            var hasRawToday = await _db.PortVesselSnapshots
                .AsNoTracking()
                .AnyAsync(x => x.SiteId == siteId && x.SnapshotDateIst >= fromDateIst, cancellationToken);

            var existingCount = await _db.PortDailySummaries
                .AsNoTracking()
                .CountAsync(x => x.SiteId == siteId && x.DateIst >= fromDateIst, cancellationToken);

            if (hasRawToday && existingCount == 0)
            {
                await RollupAndPurgeOldSnapshotsAsync(siteId, cancellationToken);
            }

            var summaries = await _db.PortDailySummaries
                .AsNoTracking()
                .Where(x => x.SiteId == siteId && x.DateIst >= fromDateIst)
                .OrderByDescending(x => x.DateIst)
                .Select(x => new PortDailySummaryRecord
                {
                    Date = x.DateIst.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateLabel = x.DateIst.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
                    SnapshotsCount = x.SnapshotsCount,
                    TotalUniqueShips = x.TotalUniqueShips,
                    ArrivedCount = x.ArrivedCount,
                    DepartedCount = x.DepartedCount,
                    UniqueBerthed = x.UniqueBerthed,
                    UniqueAnchored = x.UniqueAnchored,
                    UniqueInbound = x.UniqueInbound,
                    UniquePassing = x.UniquePassing,
                    LastSnapshotUtc = x.LastSnapshotUtc
                })
                .ToListAsync(cancellationToken);

            return summaries;
        }

        public async Task<(DateTime? SnapshotAtUtc, IReadOnlyList<PortVesselSnapshot> Vessels)> GetLatestSnapshotAsync(
            string siteId,
            CancellationToken cancellationToken = default)
        {
            var latestAtUtc = await _db.PortVesselSnapshots
                .AsNoTracking()
                .Where(x => x.SiteId == siteId)
                .MaxAsync(x => (DateTime?)x.SnapshotAtUtc, cancellationToken);

            if (!latestAtUtc.HasValue)
            {
                return (null, Array.Empty<PortVesselSnapshot>());
            }

            var vessels = await _db.PortVesselSnapshots
                .AsNoTracking()
                .Where(x => x.SiteId == siteId && x.SnapshotAtUtc == latestAtUtc.Value)
                .ToListAsync(cancellationToken);

            return (latestAtUtc.Value, vessels);
        }

        private async Task RollupAndPurgeOldSnapshotsAsync(string siteId, CancellationToken cancellationToken)
        {
            var rawRows = await _db.PortVesselSnapshots
                .AsNoTracking()
                .Where(x => x.SiteId == siteId)
                .OrderBy(x => x.SnapshotAtUtc)
                .ToListAsync(cancellationToken);

            if (rawRows.Count == 0) return;

            var snapshots = rawRows
                .GroupBy(r => r.SnapshotAtUtc)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    AtUtc = g.Key,
                    DateIst = g.First().SnapshotDateIst.Date,
                    Rows = g.ToList(),
                    PortPresentMmsis = new HashSet<string>(
                        g.Where(r => !string.IsNullOrWhiteSpace(r.Mmsi) &&
                                     (r.Category == "Berthed" || r.Category == "Anchored"))
                         .Select(r => r.Mmsi),
                        StringComparer.OrdinalIgnoreCase)
                })
                .ToList();

            var arrivedByDay = new Dictionary<DateTime, HashSet<string>>();
            var departedByDay = new Dictionary<DateTime, HashSet<string>>();

            for (int i = 1; i < snapshots.Count; i++)
            {
                var prev = snapshots[i - 1];
                var curr = snapshots[i];

                if (!arrivedByDay.TryGetValue(curr.DateIst, out var arrivedSet))
                {
                    arrivedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    arrivedByDay[curr.DateIst] = arrivedSet;
                }
                if (!departedByDay.TryGetValue(curr.DateIst, out var departedSet))
                {
                    departedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    departedByDay[curr.DateIst] = departedSet;
                }

                foreach (var mmsi in curr.PortPresentMmsis)
                {
                    if (!prev.PortPresentMmsis.Contains(mmsi))
                    {
                        arrivedSet.Add(mmsi);
                    }
                }

                foreach (var mmsi in prev.PortPresentMmsis)
                {
                    if (!curr.PortPresentMmsis.Contains(mmsi))
                    {
                        departedSet.Add(mmsi);
                    }
                }
            }

            var datesInRaw = snapshots.Select(s => s.DateIst).Distinct().ToList();
            var existingRollups = await _db.PortDailySummaries
                .Where(x => x.SiteId == siteId && datesInRaw.Contains(x.DateIst))
                .ToDictionaryAsync(x => x.DateIst.Date, cancellationToken);

            var nowUtc = DateTime.UtcNow;

            foreach (var dayGroup in snapshots.GroupBy(s => s.DateIst))
            {
                var date = dayGroup.Key;
                var dayRows = dayGroup.SelectMany(s => s.Rows).ToList();
                string KeyOf(PortVesselSnapshot r) => !string.IsNullOrWhiteSpace(r.Mmsi) ? r.Mmsi : r.ShipName;

                if (!existingRollups.TryGetValue(date, out var entity))
                {
                    entity = new PortDailySummary
                    {
                        SiteId = siteId,
                        DateIst = date
                    };
                    await _db.PortDailySummaries.AddAsync(entity, cancellationToken);
                }

                entity.SnapshotsCount = dayGroup.Count();
                entity.TotalUniqueShips = dayRows.Select(KeyOf).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                entity.ArrivedCount = arrivedByDay.TryGetValue(date, out var a) ? a.Count : 0;
                entity.DepartedCount = departedByDay.TryGetValue(date, out var d) ? d.Count : 0;
                entity.UniqueBerthed = dayRows.Where(r => r.Category == "Berthed").Select(KeyOf).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                entity.UniqueAnchored = dayRows.Where(r => r.Category == "Anchored").Select(KeyOf).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                entity.UniqueInbound = dayRows.Where(r => r.Category == "Inbound").Select(KeyOf).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                entity.UniquePassing = dayRows.Where(r => r.Category == "Passing").Select(KeyOf).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                entity.LastSnapshotUtc = dayGroup.Max(s => s.AtUtc);
                entity.UpdatedAtUtc = nowUtc;
            }

            await _db.SaveChangesAsync(cancellationToken);

            // Keep only Today + Yesterday in PortVesselSnapshots; bulk-delete older raw rows via EF Core ExecuteDeleteAsync
            var keepFromDateIst = DateTime.UtcNow.Add(IstOffset).Date.AddDays(-1);
            var deletedRows = await _db.PortVesselSnapshots
                .Where(x => x.SiteId == siteId && x.SnapshotDateIst < keepFromDateIst)
                .ExecuteDeleteAsync(cancellationToken);

            if (deletedRows > 0)
            {
                _logger.LogInformation(
                    "Purged {DeletedCount} raw PortVesselSnapshots rows older than {KeepFromDate:yyyy-MM-dd} for {SiteId} after daily rollup.",
                    deletedRows, keepFromDateIst, siteId);
            }
        }
    }
}
