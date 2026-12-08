using System.Collections.Generic;
using System.Text.Json;

namespace StockLens_BusinessLayer.Helpers
{
    /// <summary>
    /// Shared helper for safely deserializing cached company key-points JSON arrays.
    /// </summary>
    public static class KeyPointsHelper
    {
        public static List<string>? TryDeserialize(string? keyPointsJson)
        {
            if (string.IsNullOrWhiteSpace(keyPointsJson))
            {
                return null;
            }

            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(keyPointsJson);
                if (list != null && list.Count > 0)
                {
                    return list;
                }
            }
            catch
            {
                // Ignore JSON parsing failure and allow caller fallback
            }

            return null;
        }
    }
}
