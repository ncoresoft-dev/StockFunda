using Microsoft.EntityFrameworkCore;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.DataContext;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.Repositories
{
    public class StockEarningsTranscriptRepository : IStockEarningsTranscriptRepository
    {
        private readonly StockLensDataContext _context;

        public StockEarningsTranscriptRepository(StockLensDataContext context)
        {
            _context = context;
        }

        public async Task<IReadOnlyList<StockEarningsTranscript>> GetBySymbolAsync(
            string symbol,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(symbol))
            {
                return Array.Empty<StockEarningsTranscript>();
            }

            var cleanSymbol = symbol.Trim().ToUpperInvariant();

            return await _context.StockEarningsTranscripts
                .AsNoTracking()
                .Where(t => t.Symbol == cleanSymbol)
                .OrderByDescending(t => t.BroadcastDateTime)
                .ThenByDescending(t => t.Id)
                .ToListAsync(cancellationToken);
        }

        public async Task<int> UpsertTranscriptsAsync(
            IEnumerable<StockEarningsTranscript> transcripts,
            CancellationToken cancellationToken = default)
        {
            if (transcripts == null) return 0;

            // Deduplicate incoming batch by both SeqId and PdfUrl
            var incoming = transcripts
                .Where(t => !string.IsNullOrWhiteSpace(t.SeqId) && !string.IsNullOrWhiteSpace(t.PdfUrl))
                .GroupBy(t => t.SeqId.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .GroupBy(t => $"{t.Symbol.Trim().ToUpperInvariant()}|{t.PdfUrl.Trim()}", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (incoming.Count == 0) return 0;

            var seqIds = incoming.Select(t => t.SeqId.Trim()).ToList();
            var pdfUrls = incoming.Select(t => t.PdfUrl.Trim()).ToList();
            var symbols = incoming.Select(t => t.Symbol.Trim().ToUpperInvariant()).Distinct().ToList();

            var existingRows = await _context.StockEarningsTranscripts
                .AsNoTracking()
                .Where(t => seqIds.Contains(t.SeqId) || (symbols.Contains(t.Symbol) && pdfUrls.Contains(t.PdfUrl)))
                .Select(t => new { t.SeqId, t.Symbol, t.PdfUrl })
                .ToListAsync(cancellationToken);

            var existingSeqIds = new HashSet<string>(existingRows.Select(r => r.SeqId), StringComparer.OrdinalIgnoreCase);
            var existingPdfKeys = new HashSet<string>(
                existingRows.Select(r => $"{r.Symbol.ToUpperInvariant()}|{r.PdfUrl.Trim()}"),
                StringComparer.OrdinalIgnoreCase);

            var now = DateTime.UtcNow;
            var newItems = new List<StockEarningsTranscript>();

            foreach (var item in incoming)
            {
                var cleanSeqId = item.SeqId.Trim();
                var cleanSymbol = item.Symbol.Trim().ToUpperInvariant();
                var cleanPdfUrl = item.PdfUrl.Trim();
                var pdfKey = $"{cleanSymbol}|{cleanPdfUrl}";

                if (existingSeqIds.Contains(cleanSeqId) || existingPdfKeys.Contains(pdfKey))
                {
                    continue;
                }

                item.SeqId = cleanSeqId;
                item.Symbol = cleanSymbol;
                item.PdfUrl = cleanPdfUrl;
                item.FetchedAt = now;
                item.CreatedAt = now;
                item.UpdatedAt = now;
                newItems.Add(item);
            }

            if (newItems.Count == 0) return 0;

            await _context.StockEarningsTranscripts.AddRangeAsync(newItems, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);

            return newItems.Count;
        }

        public async Task<int> DeleteBySymbolAsync(
            string symbol,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return 0;

            var cleanSymbol = symbol.Trim().ToUpperInvariant();
            return await _context.StockEarningsTranscripts
                .Where(t => t.Symbol == cleanSymbol)
                .ExecuteDeleteAsync(cancellationToken);
        }
    }
}
