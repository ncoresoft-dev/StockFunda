using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.ShipFinder
{
    public sealed class ShipFinderVesselRecord
    {
        public string Mmsi { get; set; } = string.Empty;
        public string Imo { get; set; } = string.Empty;
        public string ShipName { get; set; } = string.Empty;
        public string ShipType { get; set; } = string.Empty;
        public string Flag { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string Eta { get; set; } = string.Empty;
        public string ArrivalTime { get; set; } = string.Empty;
        public string BerthName { get; set; } = string.Empty;
        public double? Longitude { get; set; }
        public double? Latitude { get; set; }
        public double? SpeedKnots { get; set; }
        public double? Course { get; set; }
        public double? Heading { get; set; }
        public double? Draught { get; set; }
        public double? Dwt { get; set; }
        public string LastUpdatedUtc { get; set; } = string.Empty;
    }

    public sealed class ShipFinderPortTrafficResult
    {
        public string PortName { get; set; } = string.Empty;
        public string PortCode { get; set; } = string.Empty;
        public bool IsConfigured { get; set; }
        public string? ErrorMessage { get; set; }
        public List<ShipFinderVesselRecord> ExpectedArrivals { get; set; } = new();
        public List<ShipFinderVesselRecord> BerthedVessels { get; set; } = new();
        public List<ShipFinderVesselRecord> AnchoredVessels { get; set; } = new();
        public List<ShipFinderVesselRecord> PassingVessels { get; set; } = new();
        public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public interface IShipFinderClient
    {
        Task<ShipFinderPortTrafficResult> GetPortMaritimeTrafficAsync(
            string portKeyword,
            string? portCode,
            double[]? zoneBoundingBox,
            string[]? anchorMmsis = null,
            double? centerLat = null,
            double? centerLon = null,
            CancellationToken cancellationToken = default);
    }
}
