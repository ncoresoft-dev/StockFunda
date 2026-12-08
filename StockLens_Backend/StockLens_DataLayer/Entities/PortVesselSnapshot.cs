using System;

namespace StockLens_DataLayer.Entities
{
    /// <summary>
    /// Persisted AIS vessel snapshot for a monitored port site, used to compute day-wise arrival/departure summaries.
    /// </summary>
    public class PortVesselSnapshot
    {
        public long Id { get; set; }
        public string SiteId { get; set; } = string.Empty;
        public DateTime SnapshotAtUtc { get; set; }
        public DateTime SnapshotDateIst { get; set; }
        public string Mmsi { get; set; } = string.Empty;
        public string Imo { get; set; } = string.Empty;
        public string ShipName { get; set; } = string.Empty;
        public string ShipType { get; set; } = string.Empty;
        /// <summary>
        /// "Inbound" | "Berthed" | "Anchored" | "Passing"
        /// </summary>
        public string Category { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public double? SpeedKnots { get; set; }
    }
}
