using Microsoft.Extensions.Logging;
using StockLens_Infrastructure.ExternalServices.BharatStock.Exceptions;
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.BharatStock
{
    /// <summary>
    /// Shared HTTP request, API-key sanitization, and error-mapping helper for BharatStock providers.
    /// </summary>
    internal static class BharatStockHttpHelper
    {
        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        public static void AddApiKeyHeader(HttpRequestMessage request, string? apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return;
            }

            var cleanApiKey = Regex.Replace(apiKey, @"[^\x20-\x7E]", "").Trim();
            if (!string.IsNullOrWhiteSpace(cleanApiKey))
            {
                request.Headers.TryAddWithoutValidation("X-API-Key", cleanApiKey);
            }
        }

        public static async Task<string?> SendAndReadJsonAsync(
            HttpClient httpClient,
            string endpoint,
            string? apiKey,
            string contextName,
            string subject,
            ILogger logger,
            CancellationToken cancellationToken,
            bool throwOnNotFound = false,
            string? notFoundMessage = null,
            bool logHttpStatusToConsole = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddApiKeyHeader(request, apiKey);

            HttpResponseMessage response;
            try
            {
                response = await httpClient.SendAsync(request, cancellationToken);
                if (logHttpStatusToConsole)
                {
                    Console.WriteLine($"{contextName} HTTP response status for {subject}: {(int)response.StatusCode} {response.ReasonPhrase}");
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError("Timeout occurred while contacting {Context} for {Subject}", contextName, subject);
                throw new ProviderApiException($"BharatStock API request timed out for '{subject}'.");
            }
            catch (HttpRequestException ex)
            {
                logger.LogError(ex, "HTTP network failure contacting {Context} for {Subject}", contextName, subject);
                throw new ProviderApiException($"Network error connecting to BharatStock API: {ex.Message}", innerException: ex);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                {
                    var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    logger.LogError("BharatStock API returned {StatusCode} Unauthorized for {Context} ({Subject}). Response: {ErrorBody}",
                        (int)response.StatusCode, contextName, subject, errorBody);
                    throw new ProviderApiException($"BharatStock API returned 401 Unauthorized: {errorBody}", (int)response.StatusCode);
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    logger.LogWarning("BharatStock returned 404 Not Found for {Context} ({Subject})", contextName, subject);
                    if (throwOnNotFound)
                    {
                        throw new ProviderNotFoundException(subject, notFoundMessage ?? $"Data is not available for '{subject}'.");
                    }
                    return null;
                }

                if (response.StatusCode == (HttpStatusCode)429)
                {
                    var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    logger.LogWarning("BharatStock API rate limit exceeded (HTTP 429) for {Context} ({Subject}). Response: {ErrorBody}.",
                        contextName, subject, errorBody);
                    var retryAfter = response.Headers.RetryAfter?.Delta;
                    throw new ProviderRateLimitException($"Rate limit exceeded for BharatStock API. {errorBody}", retryAfter);
                }

                if (!response.IsSuccessStatusCode)
                {
                    var statusCode = (int)response.StatusCode;
                    var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    logger.LogError("BharatStock API returned error status {StatusCode} for {Context} ({Subject}). Response: {ErrorBody}",
                        statusCode, contextName, subject, errorBody);
                    throw new ProviderApiException($"BharatStock API returned status code {statusCode}: {errorBody}", statusCode);
                }

                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
        }
    }
}
