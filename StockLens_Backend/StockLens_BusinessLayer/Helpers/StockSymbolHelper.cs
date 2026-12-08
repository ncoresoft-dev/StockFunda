using System;

namespace StockLens_BusinessLayer.Helpers
{
    /// <summary>
    /// Shared helper for validating and normalizing stock symbols and exchanges.
    /// </summary>
    public static class StockSymbolHelper
    {
        public static (string Symbol, string Exchange) NormalizeSymbolAndExchange(string symbol, string? exchange)
        {
            if (string.IsNullOrWhiteSpace(symbol))
            {
                throw new ArgumentException("Stock symbol is required.", nameof(symbol));
            }

            var cleanSymbol = symbol.Trim().ToUpperInvariant();
            var cleanExchange = string.IsNullOrWhiteSpace(exchange) ? "NSE" : exchange.Trim().ToUpperInvariant();
            return (cleanSymbol, cleanExchange);
        }
    }
}
