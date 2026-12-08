using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StockLens_BusinessLayer.DTOs;
using StockLens_BusinessLayer.Interfaces;
using StockLens_Infrastructure.ExternalServices.BharatStock.Exceptions;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_API.Controllers
{
    [ApiController]
    [Route("api/stocks")]
    [Produces("application/json")]
    public class StockDealsController : StockApiControllerBase
    {
        private readonly IStockDealsService _dealsService;

        public StockDealsController(IStockDealsService dealsService)
        {
            _dealsService = dealsService;
        }

        /// <summary>
        /// Retrieves bulk, block, and insider deals for a stock by symbol and exchange.
        /// </summary>
        /// <param name="symbol">Stock ticker symbol (e.g. RELIANCE, TCS, INFY).</param>
        /// <param name="exchange">Exchange code (NSE or BSE, default: NSE).</param>
        /// <param name="refresh">Force fresh synchronization from API.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        [HttpGet("deals")]
        [ProducesResponseType(typeof(StockDealsSummaryDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public Task<IActionResult> GetDealsBySymbol(
            [FromQuery] string symbol,
            [FromQuery] string? exchange = "NSE",
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            return ExecuteSymbolQueryAsync(
                symbol,
                "An error occurred while retrieving deals data.",
                () => _dealsService.GetDealsBySymbolAsync(symbol, exchange, refresh, cancellationToken));
        }
    }
}
