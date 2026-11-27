using System;

namespace StockLens_Infrastructure.ExternalServices.Copernicus
{
    public class RoboflowSettings
    {
        public const string SectionName = "Roboflow";

        /// <summary>
        /// Roboflow Universe Free API Key (Get free key from https://app.roboflow.com)
        /// </summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>
        /// Roboflow workspace name (e.g. "propertyaibackend")
        /// </summary>
        public string Workspace { get; set; } = "propertyaibackend";

        /// <summary>
        /// Roboflow workflow ID or URL slug created by prompt/agent (e.g. "jamnagar-satellite-tank-and-infrastructure-survey-1795427994303")
        /// </summary>
        public string WorkflowId { get; set; } = "jamnagar-satellite-tank-and-infrastructure-survey-1795427994303";

        /// <summary>
        /// Pre-trained Roboflow Universe model ID for aerial / satellite oil storage tank detection.
        /// Popular free pre-trained models on Roboflow Universe:
        /// - "oil-storage-tank-detection" (standard aerial tank model)
        /// - "satellite-oil-tanks"
        /// - "dota-storage-tanks"
        /// </summary>
        public string ModelId { get; set; } = "oil-storage-tank-detection";

        /// <summary>
        /// Model version number in Roboflow Universe (e.g. 1)
        /// </summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// Hosted inference endpoint base URL
        /// </summary>
        public string BaseUrl { get; set; } = "https://detect.roboflow.com";

        /// <summary>
        /// Minimum confidence percentage threshold (0 to 100, default 35%)
        /// </summary>
        public int ConfidenceThreshold { get; set; } = 35;

        /// <summary>
        /// Overlap threshold (NMS IoU) 0 to 100 (default 30%)
        /// </summary>
        public int OverlapThreshold { get; set; } = 30;

        /// <summary>
        /// Enable tiled high-resolution grid scanning across the site's bounding box so small tanks are not missed.
        /// </summary>
        public bool EnableHdTileGridScan { get; set; } = true;

        /// <summary>
        /// Grid dimension (NxN tiles) for HD zoomed scanning (default 4 = 4x4 = 16 high-res zoomed tiles).
        /// </summary>
        public int TileGridSize { get; set; } = 4;

        /// <summary>
        /// Fractional overlap between adjacent grid tiles (default 0.12 = 12% overlap to avoid edge clipping).
        /// </summary>
        public double TileOverlapFraction { get; set; } = 0.12;

        /// <summary>
        /// Maximum parallel tile detection calls.
        /// </summary>
        public int TileMaxConcurrency { get; set; } = 4;
    }
}
