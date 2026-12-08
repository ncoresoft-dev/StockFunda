using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace StockLens_BusinessLayer.Helpers
{
    /// <summary>
    /// Shared helper for generating normalized SVG polyline sparkline paths.
    /// </summary>
    public static class SvgSparklineHelper
    {
        public static string BuildPath(List<decimal>? prices, int width, int height, int padding, int fallbackMargin)
        {
            if (prices == null || prices.Count < 2)
            {
                return $"M {fallbackMargin} {height / 2} L {width - fallbackMargin} {height / 2}";
            }

            var min = prices.Min();
            var max = prices.Max();
            var range = max - min;
            if (range <= 0) range = 1;

            var usableWidth = width - 2 * padding;
            var usableHeight = height - 2 * padding;

            var points = new List<(double X, double Y)>(prices.Count);
            for (int i = 0; i < prices.Count; i++)
            {
                var x = padding + ((double)i / (prices.Count - 1)) * usableWidth;
                var normalized = (double)((prices[i] - min) / range);
                var y = height - padding - (normalized * usableHeight);
                points.Add((Math.Round(x, 1), Math.Round(y, 1)));
            }

            var sb = new StringBuilder();
            sb.Append($"M {points[0].X} {points[0].Y}");
            for (int i = 1; i < points.Count; i++)
            {
                sb.Append($" L {points[i].X} {points[i].Y}");
            }

            return sb.ToString();
        }
    }
}
