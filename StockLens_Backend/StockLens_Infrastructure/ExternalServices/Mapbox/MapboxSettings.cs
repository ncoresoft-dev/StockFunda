using System;

namespace StockLens_Infrastructure.ExternalServices.Mapbox
{
    public class MapboxSettings
    {
        public const string SectionName = "Mapbox";

        /// <summary>
        /// Mapbox Public Access Token (starts with pk.eyJ...)
        /// </summary>
        public string AccessToken { get; set; } = string.Empty;

        /// <summary>
        /// Mapbox Static Images API base URL (defaults to satellite style v9)
        /// </summary>
        public string BaseUrl { get; set; } = "https://api.mapbox.com/styles/v1/mapbox/satellite-v9/static";

        /// <summary>
        /// Static image width in pixels (max 1280, default 1024)
        /// </summary>
        public int ImageWidth { get; set; } = 1024;

        /// <summary>
        /// Static image height in pixels (max 1280, default 1024)
        /// </summary>
        public int ImageHeight { get; set; } = 1024;

        /// <summary>
        /// Default zoom level when center coordinates are used (15.0 - 16.5 gives sub-meter tank detail)
        /// </summary>
        public double DefaultZoom { get; set; } = 15.5;

        /// <summary>
        /// Timeout in seconds for map download
        /// </summary>
        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// Whether Mapbox is configured with a valid token
        /// </summary>
        public bool IsConfigured => !string.IsNullOrWhiteSpace(AccessToken) && !AccessToken.StartsWith("<") && AccessToken.Length > 20;
    }
}
