using System;

namespace StockLens_DataLayer.Entities
{
    public class StockEarningsTranscript
    {
        public int Id { get; set; }

        /// <summary>
        /// Unique sequence identifier assigned by NSE (used for deduplication).
        /// </summary>
        public string SeqId { get; set; } = string.Empty;

        /// <summary>
        /// NSE ticker symbol (e.g., "MOREPENLAB", "RELIANCE", "TCS").
        /// </summary>
        public string Symbol { get; set; } = string.Empty;

        /// <summary>
        /// Full name of the issuing company.
        /// </summary>
        public string CompanyName { get; set; } = string.Empty;

        /// <summary>
        /// Derived Indian fiscal quarter label (e.g., "Q2 FY26").
        /// </summary>
        public string? QuarterLabel { get; set; }

        /// <summary>
        /// Announcement subject / category from NSE.
        /// </summary>
        public string? Subject { get; set; }

        /// <summary>
        /// Detailed description from NSE.
        /// </summary>
        public string? Details { get; set; }

        /// <summary>
        /// Direct HTTPS link to the transcript PDF on NSE archives.
        /// </summary>
        public string PdfUrl { get; set; } = string.Empty;

        /// <summary>
        /// Human-readable file size (e.g., "354.27 KB").
        /// </summary>
        public string? FileSize { get; set; }

        /// <summary>
        /// Parsed timestamp of the announcement broadcast.
        /// </summary>
        public DateTime? BroadcastDateTime { get; set; }

        /// <summary>
        /// Original exchange dissemination timestamp string.
        /// </summary>
        public string? DisseminationTime { get; set; }

        public DateTime FetchedAt { get; set; } = DateTime.UtcNow;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
