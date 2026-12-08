using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_API.Controllers
{
    [ApiController]
    [Route("api/transcripts")]
    [Produces("application/json")]
    public class StockTranscriptController : ControllerBase
    {
        private readonly IStockEarningsTranscriptService _transcriptService;

        public StockTranscriptController(IStockEarningsTranscriptService transcriptService)
        {
            _transcriptService = transcriptService;
        }

        /// <summary>
        /// Gets earnings call transcripts for an Indian NSE stock strictly from the local database.
        /// Never calls NSE directly.
        /// </summary>
        /// <param name="ticker">NSE stock symbol (e.g. MOREPENLAB, RELIANCE, TCS).</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        [HttpGet]
        [ProducesResponseType(typeof(StockTranscriptListResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> GetTranscripts(
            [FromQuery] string ticker,
            [FromQuery] int months = 6,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(ticker))
            {
                return BadRequest(new { message = "Provide an NSE stock 'ticker' (e.g. MOREPENLAB, RELIANCE, TCS)." });
            }

            var result = await _transcriptService.GetTranscriptsBySymbolAsync(ticker, months, cancellationToken);
            return Ok(result);
        }

        /// <summary>
        /// Syncs earnings call transcripts from NSE into the StockEarningsTranscripts DB table
        /// for a small list of symbols (e.g. 7 companies) with a 1-second delay between calls.
        /// </summary>
        /// <param name="symbols">Comma-separated NSE symbols (max 20 per request).</param>
        /// <param name="months">Lookback window in months (default: 6, max: 36).</param>
        /// <param name="replace">Replace existing rows for each symbol after a successful NSE fetch.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        [HttpPost("sync")]
        [ProducesResponseType(typeof(StockTranscriptSyncResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> SyncSymbols(
            [FromQuery] string symbols,
            [FromQuery] int months = 6,
            [FromQuery] bool replace = true,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(symbols))
            {
                return BadRequest(new { message = "Provide comma-separated NSE 'symbols' (e.g. MOREPENLAB,RELIANCE,TCS)." });
            }

            var symbolList = symbols
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (symbolList.Count == 0)
            {
                return BadRequest(new { message = "No valid symbols provided." });
            }

            if (symbolList.Count > 20)
            {
                return BadRequest(new { message = "Sync at most 20 symbols per request to avoid NSE rate limits." });
            }

            var result = await _transcriptService.SyncTranscriptsForSymbolsAsync(symbolList, months, replace, cancellationToken);
            return Ok(result);
        }
    }
}
