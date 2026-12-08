using System;
using System.Collections.Generic;

namespace StockLens_BusinessLayer.DTOs
{
    public class StockTranscriptItemDto
    {
        public int Id { get; set; }
        public string SeqId { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public string? QuarterLabel { get; set; }
        public string? Subject { get; set; }
        public string? Details { get; set; }
        public string PdfUrl { get; set; } = string.Empty;
        public string? FileSize { get; set; }
        public DateTime? BroadcastDateTime { get; set; }
        public string? DisseminationTime { get; set; }
    }

    public class StockTranscriptListResponseDto
    {
        public string Symbol { get; set; } = string.Empty;
        public string Source { get; set; } = "local-db";
        public int Count { get; set; }
        public IReadOnlyList<StockTranscriptItemDto> Transcripts { get; set; } = Array.Empty<StockTranscriptItemDto>();
    }

    public class StockTranscriptSyncSymbolResultDto
    {
        public string Symbol { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public int TotalAnnouncementsFetched { get; set; }
        public int TranscriptsMatched { get; set; }
        public int NewlySaved { get; set; }
        public string? Error { get; set; }
    }

    public class StockTranscriptSyncResponseDto
    {
        public int SyncedSymbols { get; set; }
        public string FromDate { get; set; } = string.Empty;
        public string ToDate { get; set; } = string.Empty;
        public IReadOnlyList<StockTranscriptSyncSymbolResultDto> Results { get; set; } = Array.Empty<StockTranscriptSyncSymbolResultDto>();
    }
}
