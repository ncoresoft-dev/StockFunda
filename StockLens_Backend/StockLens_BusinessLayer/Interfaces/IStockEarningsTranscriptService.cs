using StockLens_BusinessLayer.DTOs;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_BusinessLayer.Interfaces
{
    public interface IStockEarningsTranscriptService
    {
        Task<StockTranscriptListResponseDto> GetTranscriptsBySymbolAsync(
            string symbol,
            int months = 6,
            CancellationToken cancellationToken = default);

        Task<StockTranscriptSyncResponseDto> SyncTranscriptsForSymbolsAsync(
            IEnumerable<string> symbols,
            int months = 6,
            bool replace = true,
            CancellationToken cancellationToken = default);
    }
}
