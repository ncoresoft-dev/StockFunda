using System;

namespace StockLens_DataLayer.Entities
{
    /// <summary>
    /// Permanent 1-row-per-day rollup of port vessel traffic (retained indefinitely while raw snapshots are purged after 2 days).
    /// </summary>
    public class PortDailySummary
    {
        public long Id { get; set; }
        public string SiteId { get; set; } = string.Empty;
        public DateTime DateIst { get; set; }
        public int SnapshotsCount { get; set; }
        public int TotalUniqueShips { get; set; }
        public int ArrivedCount { get; set; }
        public int DepartedCount { get; set; }
        public int UniqueBerthed { get; set; }
        public int UniqueAnchored { get; set; }
        public int UniqueInbound { get; set; }
        public int UniquePassing { get; set; }
        public DateTime? LastSnapshotUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
