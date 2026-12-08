using StockLens_DataLayer.Entities;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_DataLayer.Interfaces
{
    public sealed class PortDailySummaryRecord
    {
        public string Date { get; set; } = string.Empty;
        public string DateLabel { get; set; } = string.Empty;
        public int SnapshotsCount { get; set; }
        public int TotalUniqueShips { get; set; }
        public int ArrivedCount { get; set; }
        public int DepartedCount { get; set; }
        public int UniqueBerthed { get; set; }
        public int UniqueAnchored { get; set; }
        public int UniqueInbound { get; set; }
        public int UniquePassing { get; set; }
        public DateTime? LastSnapshotUtc { get; set; }
    }

    public interface IPortVesselSnapshotRepository
    {
        Task SaveSnapshotIfDueAsync(
            string siteId,
            DateTime snapshotAtUtc,
            IReadOnlyList<PortVesselSnapshot> vessels,
            TimeSpan minInterval,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<PortDailySummaryRecord>> GetDailySummariesAsync(
            string siteId,
            int days = 30,
            CancellationToken cancellationToken = default);

        Task<(DateTime? SnapshotAtUtc, IReadOnlyList<PortVesselSnapshot> Vessels)> GetLatestSnapshotAsync(
            string siteId,
            CancellationToken cancellationToken = default);
    }
}
