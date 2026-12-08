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
    public class StockCashflowController : StockApiControllerBase
    {
        private readonly IStockCashflowService _cashflowService;

        public StockCashflowController(IStockCashflowService cashflowService)
        {
            _cashflowService = cashflowService;
        }

        /// <summary>
        /// Retrieves annual cash flow metrics, Free Cash Flow, CFO/OP, and financial statements by ticker symbol.
        /// </summary>
        /// <param name="symbol">Stock ticker symbol (e.g. RELIANCE, TCS, INFY).</param>
        /// <param name="exchange">Exchange code (NSE or BSE, default: NSE).</param>
        /// <param name="refresh">Force fresh synchronization from BharatStock API.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        [HttpGet("cashflow")]
        [ProducesResponseType(typeof(StockCashflowResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public Task<IActionResult> GetCashflowBySymbol(
            [FromQuery] string symbol,
            [FromQuery] string? exchange = "NSE",
            [FromQuery] bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            return ExecuteSymbolQueryAsync(
                symbol,
                "An error occurred while retrieving cash flow and financial data.",
                () => _cashflowService.GetCashflowBySymbolAsync(symbol, exchange, refresh, cancellationToken));
        }
    }
}

