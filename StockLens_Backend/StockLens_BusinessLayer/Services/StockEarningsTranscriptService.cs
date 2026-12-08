using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.ExternalServices.Nse;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_BusinessLayer.Services
{
    public class StockEarningsTranscriptService : IStockEarningsTranscriptService
    {
        private static readonly string[] CallKeywords =
        {
            "transcript",
            "recording",
            "webcast"
        };

        private readonly IStockEarningsTranscriptRepository _transcriptRepository;
        private readonly INseAnnouncementClient _nseAnnouncementClient;

        public StockEarningsTranscriptService(
            IStockEarningsTranscriptRepository transcriptRepository,
            INseAnnouncementClient nseAnnouncementClient)
        {
            _transcriptRepository = transcriptRepository;
            _nseAnnouncementClient = nseAnnouncementClient;
        }

        public async Task<StockTranscriptListResponseDto> GetTranscriptsBySymbolAsync(
            string symbol,
            int months = 6,
            CancellationToken cancellationToken = default)
        {
            var cleanSymbol = symbol.Trim().ToUpperInvariant();
            var clampedMonths = Math.Clamp(months, 1, 36);
            var cutoffDate = DateTime.UtcNow.AddMonths(-clampedMonths);

            var entities = await _transcriptRepository.GetBySymbolAsync(cleanSymbol, cancellationToken);

            var items = entities
                .Where(e => !e.BroadcastDateTime.HasValue || e.BroadcastDateTime.Value >= cutoffDate)
                .Select(e => new StockTranscriptItemDto
            {
                Id = e.Id,
                SeqId = e.SeqId,
                Symbol = e.Symbol,
                CompanyName = e.CompanyName,
                QuarterLabel = e.QuarterLabel,
                Subject = e.Subject,
                Details = e.Details,
                PdfUrl = e.PdfUrl,
                FileSize = e.FileSize,
                BroadcastDateTime = e.BroadcastDateTime,
                DisseminationTime = e.DisseminationTime
            }).ToList();

            return new StockTranscriptListResponseDto
            {
                Symbol = cleanSymbol,
                Source = "local-db",
                Count = items.Count,
                Transcripts = items
            };
        }

        public async Task<StockTranscriptSyncResponseDto> SyncTranscriptsForSymbolsAsync(
            IEnumerable<string> symbols,
            int months = 6,
            bool replace = true,
            CancellationToken cancellationToken = default)
        {
            var symbolList = symbols
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct()
                .ToList();

            var clampedMonths = Math.Clamp(months, 1, 36);
            var istNow = DateTime.UtcNow.AddHours(5.5);
            var fromDate = istNow.AddMonths(-clampedMonths);

            var results = new List<StockTranscriptSyncSymbolResultDto>(symbolList.Count);

            for (int i = 0; i < symbolList.Count; i++)
            {
                var symbol = symbolList[i];
                try
                {
                    var fetched = await _nseAnnouncementClient.FetchAnnouncementsBySymbolAsync(
                        symbol,
                        fromDate,
                        istNow,
                        cancellationToken);

                    var transcriptEntities = fetched
                        .Where(IsTranscriptAnnouncement)
                        .Where(a => !string.IsNullOrWhiteSpace(a.AttachmentUrl))
                        .OrderByDescending(a => a.BroadcastDateTime ?? DateTime.MinValue)
                        .GroupBy(a => a.AttachmentUrl!.Trim(), StringComparer.OrdinalIgnoreCase)
                        .Select(g => g.First())
                        .Select(MapToTranscriptEntity)
                        .ToList();

                    if (replace)
                    {
                        await _transcriptRepository.DeleteBySymbolAsync(symbol, cancellationToken);
                    }

                    var newlySaved = await _transcriptRepository.UpsertTranscriptsAsync(transcriptEntities, cancellationToken);

                    results.Add(new StockTranscriptSyncSymbolResultDto
                    {
                        Symbol = symbol,
                        Status = "ok",
                        TotalAnnouncementsFetched = fetched.Count,
                        TranscriptsMatched = transcriptEntities.Count,
                        NewlySaved = newlySaved
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new StockTranscriptSyncSymbolResultDto
                    {
                        Symbol = symbol,
                        Status = "error",
                        Error = ex.Message
                    });
                }

                // Polite 1-second delay between NSE requests
                if (i < symbolList.Count - 1)
                {
                    await Task.Delay(1000, cancellationToken);
                }
            }

            return new StockTranscriptSyncResponseDto
            {
                SyncedSymbols = symbolList.Count,
                FromDate = fromDate.ToString("yyyy-MM-dd"),
                ToDate = istNow.ToString("yyyy-MM-dd"),
                Results = results
            };
        }

        private static bool IsTranscriptAnnouncement(StockAnnouncement announcement)
        {
            var haystack = $"{announcement.Subject} {announcement.Details}";
            return CallKeywords.Any(keyword =>
                haystack.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        private static StockEarningsTranscript MapToTranscriptEntity(StockAnnouncement a)
        {
            return new StockEarningsTranscript
            {
                SeqId = a.SeqId,
                Symbol = a.Symbol,
                CompanyName = a.CompanyName,
                QuarterLabel = DeriveIndianQuarterLabel(a.BroadcastDateTime),
                Subject = a.Subject,
                Details = a.Details,
                PdfUrl = a.AttachmentUrl ?? string.Empty,
                FileSize = a.AttachmentFileSize,
                BroadcastDateTime = a.BroadcastDateTime,
                DisseminationTime = a.DisseminationTime
            };
        }

        private static string? DeriveIndianQuarterLabel(DateTime? broadcastDateTime)
        {
            if (!broadcastDateTime.HasValue) return null;

            // Earnings calls happen ~1 month after quarter end; map call month to the reported Indian FY quarter
            var dt = broadcastDateTime.Value;
            int fiscalYearEnd = dt.Month >= 4 ? (dt.Year + 1) % 100 : dt.Year % 100;

            return dt.Month switch
            {
                >= 4 and <= 6 => $"Q4 FY{dt.Year % 100:D2}",
                >= 7 and <= 9 => $"Q1 FY{fiscalYearEnd:D2}",
                >= 10 and <= 12 => $"Q2 FY{fiscalYearEnd:D2}",
                _ => $"Q3 FY{fiscalYearEnd:D2}"
            };
        }
    }
}
