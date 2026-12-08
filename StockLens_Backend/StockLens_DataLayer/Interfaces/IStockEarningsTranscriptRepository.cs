using StockLens_DataLayer.Entities;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_DataLayer.Interfaces
{
    public interface IStockEarningsTranscriptRepository
    {
        Task<IReadOnlyList<StockEarningsTranscript>> GetBySymbolAsync(
            string symbol,
            CancellationToken cancellationToken = default);

        Task<int> UpsertTranscriptsAsync(
            IEnumerable<StockEarningsTranscript> transcripts,
            CancellationToken cancellationToken = default);

        Task<int> DeleteBySymbolAsync(
            string symbol,
            CancellationToken cancellationToken = default);
    }
}
