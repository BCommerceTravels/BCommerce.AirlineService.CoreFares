using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// The CoreFares account a call runs as: the Base Agent's supplier login and the configured base URL.
    /// A class (not a record) on purpose, so the password can never appear through a generated ToString.
    /// </summary>
    internal sealed class CoreFaresAccount
    {
        public CoreFaresAccount(string baseUrl, string userName, string password)
        {
            BaseUrl = baseUrl.TrimEnd('/');
            UserName = userName;
            Password = password;
        }

        public string BaseUrl { get; }
        public string UserName { get; }
        public string Password { get; }

        /// <summary>Token cache key: a hash of URL + user, so each account has its own token and the key holds no credential.</summary>
        public string TokenCacheKey
        {
            get
            {
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{BaseUrl}|{UserName}"));
                return "corefares-token:" + Convert.ToHexString(hash);
            }
        }
    }

    /// <summary>Outcome of one search call.</summary>
    internal sealed record CoreFaresSearchCall(List<CoreFaresFlightOption> Options, string CorrelationId, int UnreadableOptions);

    /// <summary>
    /// HTTP access to the CoreFares Xtream API: login (token kept in process memory, never in Redis or a log)
    /// search and validate. Every call has its own deadline. Archive writes go through <see cref="_archive"/>, which is only
    /// ever handed redacted or credential-free payloads.
    /// </summary>
    internal sealed class CoreFaresApiClient
    {
        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly HttpClient _httpClient;
        private readonly IMemoryCache _tokenCache;
        private readonly ILogger _logger;
        private readonly Func<string, string, Task> _archive;

        public CoreFaresApiClient(HttpClient httpClient, IMemoryCache tokenCache, ILogger logger, Func<string, string, Task> archive)
        {
            _httpClient = httpClient;
            _tokenCache = tokenCache;
            _logger = logger;
            _archive = archive;
        }

        /// <summary>A valid JWT for the account, from memory or a fresh login; <c>null</c> when login fails.</summary>
        public async Task<string?> GetTokenAsync(CoreFaresAccount account, string sessionId)
        {
            if (_tokenCache.TryGetValue(account.TokenCacheKey, out string? cached) && !string.IsNullOrEmpty(cached))
            {
                return cached;
            }

            var body = JsonSerializer.Serialize(new CoreFaresAuthRequest { Username = account.UserName, Password = account.Password }, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{account.BaseUrl}/{CoreFaresConstants.AuthPath}")
            {
                Content = new StringContent(body, Encoding.UTF8, CoreFaresConstants.JsonMediaType)
            };
            await _archive(CoreFaresConstants.AuthRequestLogName, CoreFaresLogEntry.Request(request, body)).ConfigureAwait(false);

            using var deadline = new CancellationTokenSource(CoreFaresConstants.AuthCallTimeout);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var response = await _httpClient.SendAsync(request, deadline.Token).ConfigureAwait(false);
                var responseBody = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
                await _archive(CoreFaresConstants.AuthResponseLogName, CoreFaresLogEntry.Response(response, responseBody, stopwatch.ElapsedMilliseconds)).ConfigureAwait(false);

                var token = response.IsSuccessStatusCode ? ReadToken(responseBody) : null;
                if (string.IsNullOrEmpty(token))
                {
                    _logger.LogError("CoreFares login failed. StatusCode={StatusCode} ElapsedMs={ElapsedMs} SessionId={SessionId}",
                        (int)response.StatusCode, stopwatch.ElapsedMilliseconds, sessionId);
                    return null;
                }

                _tokenCache.Set(account.TokenCacheKey, token, CoreFaresConstants.TokenLifetime - CoreFaresConstants.TokenSafetyMargin);
                _logger.LogInformation("CoreFares login succeeded. ElapsedMs={ElapsedMs} SessionId={SessionId}", stopwatch.ElapsedMilliseconds, sessionId);
                return token;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                if (ex is not JsonException)
                {
                    await _archive(CoreFaresConstants.AuthResponseLogName, CoreFaresLogEntry.NoResponse(request, ex, stopwatch.ElapsedMilliseconds)).ConfigureAwait(false);
                }

                _logger.LogError(ex, "CoreFares login call failed. ElapsedMs={ElapsedMs} SessionId={SessionId}", stopwatch.ElapsedMilliseconds, sessionId);
                return null;
            }
        }

        /// <summary>
        /// Runs <c>/Air/Search</c>. Returns <c>null</c> when no usable answer arrives.
        /// </summary>
        public async Task<CoreFaresSearchCall?> SearchAsync(CoreFaresAccount account, CoreFaresSearchRequest searchRequest, string correlationId, string sessionId)
        {
            var answer = await PostAuthorizedAsync(account, SearchCall, JsonSerializer.Serialize(searchRequest, JsonOptions), correlationId, sessionId).ConfigureAwait(false);
            if (answer == null)
            {
                return null;
            }

            try
            {
                var (options, unreadable) = ReadOptions(answer.Body);
                _logger.LogInformation("CoreFares search answered. Options={Options} Unreadable={Unreadable} SessionId={SessionId}", options.Count, unreadable, sessionId);
                return new CoreFaresSearchCall(options, answer.CorrelationId ?? correlationId, unreadable);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "CoreFares search answered unreadable JSON. SessionId={SessionId}", sessionId);
                return null;
            }
        }

        /// <summary>
        /// Runs <c>/Air/Validate</c> for one option, under the search's correlation id. Returns <c>null</c> when no usable
        /// answer arrives.
        /// </summary>
        public async Task<CoreFaresValidateResult?> ValidateAsync(CoreFaresAccount account, CoreFaresOptionRequest validateRequest, string correlationId, string sessionId)
            => await PostForResultAsync<CoreFaresValidateResult>(account, ValidateCall, validateRequest, correlationId, sessionId).ConfigureAwait(false);

        /// <summary>
        /// Runs <c>/Air/BrandedFare</c> for one searched option, under the search's correlation id. Returns <c>null</c> when no
        /// usable answer arrives.
        /// </summary>
        public async Task<CoreFaresBrandedFareResult?> BrandedFareAsync(CoreFaresAccount account, CoreFaresBrandedFareRequest brandedFareRequest, string correlationId, string sessionId)
            => await PostForResultAsync<CoreFaresBrandedFareResult>(account, BrandedFareCall, brandedFareRequest, correlationId, sessionId).ConfigureAwait(false);

        /// <summary>
        /// Runs <c>/Air/FareRules</c> for one option, under the search's correlation id. Returns <c>null</c> when no usable
        /// answer arrives.
        /// </summary>
        public async Task<CoreFaresFareRulesResult?> FareRulesAsync(CoreFaresAccount account, CoreFaresOptionRequest fareRulesRequest, string correlationId, string sessionId)
            => await PostForResultAsync<CoreFaresFareRulesResult>(account, FareRulesCall, fareRulesRequest, correlationId, sessionId).ConfigureAwait(false);

        /// <summary>Posts one option call and reads its <c>result</c> object; <c>null</c> on no answer or unreadable JSON.</summary>
        private async Task<T?> PostForResultAsync<T>(CoreFaresAccount account, CoreFaresOperation operation, object request, string correlationId, string sessionId)
            where T : class
        {
            var answer = await PostAuthorizedAsync(account, operation, JsonSerializer.Serialize(request, JsonOptions), correlationId, sessionId).ConfigureAwait(false);
            if (answer == null)
            {
                return null;
            }

            try
            {
                return ReadResultObject<T>(answer.Body);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "CoreFares {Operation} answered unreadable JSON. SessionId={SessionId}", operation.Name, sessionId);
                return null;
            }
        }

        /// <summary>One supplier operation: where it goes, its deadline and its archive names.</summary>
        internal sealed record CoreFaresOperation(string Name, string Path, TimeSpan Timeout, string RequestLogName, string ResponseLogName);

        /// <summary>A successful (2xx) answer and the correlation id the supplier sent back, if any.</summary>
        private sealed record CoreFaresAnswer(string Body, string? CorrelationId);

        private static readonly CoreFaresOperation SearchCall = new("search", CoreFaresConstants.SearchPath, CoreFaresConstants.SearchCallTimeout,
            CoreFaresConstants.SearchRequestLogName, CoreFaresConstants.SearchResponseLogName);

        private static readonly CoreFaresOperation ValidateCall = new("validate", CoreFaresConstants.ValidatePath, CoreFaresConstants.ValidateCallTimeout,
            CoreFaresConstants.ValidateRequestLogName, CoreFaresConstants.ValidateResponseLogName);

        private static readonly CoreFaresOperation BrandedFareCall = new("branded fare", CoreFaresConstants.BrandedFarePath, CoreFaresConstants.BrandedFareCallTimeout,
            CoreFaresConstants.BrandedFareRequestLogName, CoreFaresConstants.BrandedFareResponseLogName);

        private static readonly CoreFaresOperation FareRulesCall = new("fare rules", CoreFaresConstants.FareRulesPath, CoreFaresConstants.FareRulesCallTimeout,
            CoreFaresConstants.FareRulesRequestLogName, CoreFaresConstants.FareRulesResponseLogName);

        /// <summary>POSTs <paramref name="body"/> (see <see cref="SendAuthorizedAsync"/>); <c>null</c> unless CoreFares answered 2xx.</summary>
        private async Task<CoreFaresAnswer?> PostAuthorizedAsync(CoreFaresAccount account, CoreFaresOperation operation, string body, string correlationId, string sessionId)
        {
            var call = await SendAuthorizedAsync(account, operation, HttpMethod.Post, body, correlationId, sessionId).ConfigureAwait(false);
            return call.Kind == CoreFaresCallKind.Answered ? new CoreFaresAnswer(call.Body!, call.CorrelationId) : null;
        }

        /// <summary>
        /// Sends one operation with the account's token; each request and its answer are archived. A 401 (token revoked or expired early: the
        /// request was not processed) drops the cached token, logs in again and sends once more. Every other outcome is returned
        /// as it is and never re-sent: a booking call must not be repeated.
        /// </summary>
        internal async Task<CoreFaresCall> SendAuthorizedAsync(CoreFaresAccount account, CoreFaresOperation operation, HttpMethod method, string? body,
            string correlationId, string sessionId)
        {
            var first =await SendOnceAsync(account, operation, method, body, correlationId, sessionId).ConfigureAwait(false);
            if (first.Status != HttpStatusCode.Unauthorized)
            {
                return first;
            }

            _logger.LogWarning("CoreFares {Operation} answered 401; logging in again and retrying once. SessionId={SessionId}", operation.Name, sessionId);
            _tokenCache.Remove(account.TokenCacheKey);
            return await SendOnceAsync(account, operation, method, body, correlationId, sessionId).ConfigureAwait(false);
        }

        private async Task<CoreFaresCall> SendOnceAsync(CoreFaresAccount account, CoreFaresOperation operation, HttpMethod method, string? body,
            string correlationId, string sessionId)
        {
            var token = await GetTokenAsync(account, sessionId).ConfigureAwait(false);
            if (string.IsNullOrEmpty(token))
            {
                return CoreFaresCall.NotSent;
            }

            using var request = new HttpRequestMessage(method, $"{account.BaseUrl}/{operation.Path}");
            if (body != null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, CoreFaresConstants.JsonMediaType);
            }

            request.Headers.TryAddWithoutValidation(CoreFaresConstants.TokenHeader, $"{CoreFaresConstants.TokenScheme} {token}");
            request.Headers.TryAddWithoutValidation(CoreFaresConstants.CorrelationHeader, correlationId);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("deflate"));
            await _archive(operation.RequestLogName, CoreFaresLogEntry.Request(request, body)).ConfigureAwait(false);

            using var deadline = new CancellationTokenSource(operation.Timeout);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var response = await _httpClient.SendAsync(request, deadline.Token).ConfigureAwait(false);
                var responseBody = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
                await _archive(operation.ResponseLogName, CoreFaresLogEntry.Response(response, responseBody, stopwatch.ElapsedMilliseconds)).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("CoreFares {Operation} failed. StatusCode={StatusCode} ElapsedMs={ElapsedMs} SessionId={SessionId}",
                        operation.Name, (int)response.StatusCode, stopwatch.ElapsedMilliseconds, sessionId);
                    return CoreFaresCall.NotSuccessful(response.StatusCode, responseBody);
                }

                _logger.LogInformation("CoreFares {Operation} succeeded. ElapsedMs={ElapsedMs} SessionId={SessionId}", operation.Name, stopwatch.ElapsedMilliseconds, sessionId);
                return CoreFaresCall.Answered(response.StatusCode, responseBody, ReadCorrelationId(response));
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                await _archive(operation.ResponseLogName, CoreFaresLogEntry.NoResponse(request, ex, stopwatch.ElapsedMilliseconds)).ConfigureAwait(false);
                _logger.LogError(ex, "CoreFares {Operation} call failed or passed its deadline. ElapsedMs={ElapsedMs} SessionId={SessionId}",
                    operation.Name, stopwatch.ElapsedMilliseconds, sessionId);
                return CoreFaresCall.Lost;
            }
        }

        /// <summary>
        /// Reads an option call's <c>result</c> (Validate, FareRules): an object per the field table, or an array as in
        /// Validate's doc sample (first element). <c>null</c> when there is no result.
        /// </summary>
        internal static T? ReadResultObject<T>(string responseBody) where T : class
        {
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                return null;
            }

            using var document = JsonDocument.Parse(responseBody);
            if (!TryGetResult(document.RootElement, out var result))
            {
                return null;
            }

            var element = result.ValueKind == JsonValueKind.Array
                ? result.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object)
                : result;
            return element.ValueKind == JsonValueKind.Object ? element.Deserialize<T>(JsonOptions) : null;
        }

        internal static string? ReadToken(string responseBody)
        {
            var envelope = JsonSerializer.Deserialize<CoreFaresEnvelope<CoreFaresAuthResult>>(responseBody, JsonOptions);
            return envelope?.Result?.Token;
        }

        /// <summary>
        /// Reads <c>result[]</c> option by option, so one malformed option is counted and skipped instead of
        /// discarding the whole answer.
        /// </summary>
        internal static (List<CoreFaresFlightOption> Options, int Unreadable) ReadOptions(string responseBody)
        {
            var options = new List<CoreFaresFlightOption>();
            int unreadable = 0;
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                return (options, unreadable);
            }

            using var document = JsonDocument.Parse(responseBody);
            if (!TryGetResultArray(document.RootElement, out var resultArray))
            {
                return (options, unreadable);
            }

            foreach (var element in resultArray.EnumerateArray())
            {
                try
                {
                    var option = element.Deserialize<CoreFaresFlightOption>(JsonOptions);
                    if (option != null)
                    {
                        options.Add(option);
                    }
                }
                catch (JsonException)
                {
                    // Counted and reported by the caller's log line; the other options are still offered.
                    unreadable++;
                }
            }

            return (options, unreadable);
        }

        private static bool TryGetResultArray(JsonElement root, out JsonElement resultArray)
            => TryGetResult(root, out resultArray) && resultArray.ValueKind == JsonValueKind.Array;

        /// <summary>The envelope's <c>result</c> property (any casing) when it is an object or an array.</summary>
        private static bool TryGetResult(JsonElement root, out JsonElement result)
        {
            result = default;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, "result", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    result = property.Value;
                    return true;
                }
            }

            return false;
        }

        private static string? ReadCorrelationId(HttpResponseMessage response) =>
            response.Headers.TryGetValues(CoreFaresConstants.CorrelationHeader, out var values)
                ? values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                : null;
    }
}
