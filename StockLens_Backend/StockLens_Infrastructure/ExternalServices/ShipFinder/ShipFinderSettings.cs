namespace StockLens_Infrastructure.ExternalServices.ShipFinder
{
    public class ShipFinderSettings
    {
        public const string SectionName = "ShipFinder";

        /// <summary>
        /// ShipFinder / Elane Global API key passed as ?key=...
        /// </summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>
        /// ShipFinder API base URL
        /// </summary>
        public string BaseUrl { get; set; } = "https://api.elaneglobal.com";

        /// <summary>
        /// HTTP request timeout in seconds
        /// </summary>
        public int TimeoutSeconds { get; set; } = 20;

        /// <summary>
        /// Default UN/LOCODE or 5-digit port code for Mundra Port
        /// </summary>
        public string DefaultPortCode { get; set; } = "INMUN";

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(ApiKey) &&
            !ApiKey.StartsWith("<") &&
            ApiKey.Trim().Length >= 8;
    }
}
