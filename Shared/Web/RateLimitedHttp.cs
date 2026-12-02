using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Bytex.ModuleShared
{
    /// <summary>
    /// Requests to the GW2 API and the wiki, gently: a few at a time, the API's within its rate limit, and retried on
    /// rate limits (429), server errors (the API often returns 504) and timeouts. Answers are JSON, read with Json.NET.
    /// </summary>
    internal sealed class RateLimitedHttp : IDisposable
    {
        public const string Api = "https://api.guildwars2.com/v2/";
        public const string WikiApi = "https://wiki.guildwars2.com/api.php";

        private const int MaxAttempts = 5;

        // The API's limit is a token bucket per IP: bursts of 300, refilled at 5 per second. Blish HUD and other
        // modules share it, so stay well inside it instead of relying on 429 retries.
        private const double ApiBurst = 100;
        private const double ApiRequestsPerSecond = 4;

        private static readonly JsonSerializer Serializer = new JsonSerializer
        {
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Ignore,
        };

        private readonly HttpClient _http;
        private readonly SemaphoreSlim _apiSlots = new SemaphoreSlim(4);
        // Fewer at once for the wiki, which is run by volunteers.
        private readonly SemaphoreSlim _wikiSlots = new SemaphoreSlim(2);
        private readonly object _apiBucketLock = new object();
        private double _apiTokens = ApiBurst;
        private DateTime _apiRefilled = DateTime.UtcNow;

        /// <param name="product">The module's name without spaces, and its version, for the User-Agent: "TyriaSearch/1.2.0".</param>
        public RateLimitedHttp(string product)
        {
            // Some answers (map floors) are megabytes of JSON, about a tenth of that gzipped.
            _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };
            // The wiki refuses requests without one, and asks for a way to contact whoever runs the client.
            _http.DefaultRequestHeaders.UserAgent.ParseAdd($"{product} (Blish HUD module; +https://github.com/bytex222/BlishHud-Modules)");
        }

        /// <summary>A GW2 API answer; <paramref name="url"/> is the whole URL (start it with <see cref="Api"/>).</summary>
        public Task<T> GetApiAsync<T>(string url, CancellationToken ct) => GetAsync<T>(url, _apiSlots, ct);

        /// <summary>A wiki API answer; <paramref name="url"/> is the whole URL (start it with <see cref="WikiApi"/>).</summary>
        public Task<T> GetWikiAsync<T>(string url, CancellationToken ct) => GetAsync<T>(url, _wikiSlots, ct);

        /// <summary>The wiki's Semantic MediaWiki answer to an <c>ask</c> query.</summary>
        public Task<Newtonsoft.Json.Linq.JObject> AskWikiAsync(string query, CancellationToken ct) =>
            GetWikiAsync<Newtonsoft.Json.Linq.JObject>($"{WikiApi}?action=ask&format=json&query={Uri.EscapeDataString(query)}", ct);

        /// <summary>Downloads a file, e.g. a wiki icon, one of the wiki's few at a time.</summary>
        public async Task<byte[]> GetBytesAsync(string url, CancellationToken ct)
        {
            await _wikiSlots.WaitAsync(ct);
            try
            {
                using (var response = await _http.GetAsync(url, ct))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsByteArrayAsync();
                }
            }
            finally
            {
                _wikiSlots.Release();
            }
        }

        private async Task<T> GetAsync<T>(string url, SemaphoreSlim slots, CancellationToken ct)
        {
            for (int attempt = 1; ; attempt++)
            {
                string failure;
                int? failedStatus = null;
                await slots.WaitAsync(ct);
                try
                {
                    if (slots == _apiSlots) await TakeApiTokenAsync(ct);
                    using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        int status = (int)response.StatusCode;
                        if (response.IsSuccessStatusCode)
                        {
                            using (var stream = await response.Content.ReadAsStreamAsync())
                            using (var reader = new JsonTextReader(new StreamReader(stream)))
                                return Serializer.Deserialize<T>(reader);
                        }
                        failure = $"HTTP {status}";
                        failedStatus = status;
                        // 206 is success; a 404 for ids that don't exist, or another 4xx, won't get better by retrying.
                        if (status != 429 && status < 500) attempt = MaxAttempts;
                    }
                }
                catch (Exception ex) when ((ex is HttpRequestException || ex is TaskCanceledException || ex is IOException) && !ct.IsCancellationRequested)
                {
                    Blocked.Check(ex);
                    failure = ex.Message;
                }
                finally
                {
                    slots.Release();
                }

                if (attempt >= MaxAttempts) throw new HttpStatusException($"Request {url} failed: {failure}", failedStatus);
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }

        /// <summary>Waits until the API rate limit allows another request.</summary>
        private async Task TakeApiTokenAsync(CancellationToken ct)
        {
            while (true)
            {
                TimeSpan wait;
                lock (_apiBucketLock)
                {
                    var now = DateTime.UtcNow;
                    _apiTokens = Math.Min(ApiBurst, _apiTokens + (now - _apiRefilled).TotalSeconds * ApiRequestsPerSecond);
                    _apiRefilled = now;
                    if (_apiTokens >= 1)
                    {
                        _apiTokens--;
                        return;
                    }
                    wait = TimeSpan.FromSeconds((1 - _apiTokens) / ApiRequestsPerSecond);
                }
                await Task.Delay(wait, ct);
            }
        }

        public void Dispose()
        {
            _http.Dispose();
            _apiSlots.Dispose();
            _wikiSlots.Dispose();
        }
    }

    /// <summary>A failed request; <see cref="StatusCode"/> is the HTTP status if the server answered, else null.</summary>
    internal sealed class HttpStatusException : HttpRequestException
    {
        public HttpStatusException(string message, int? statusCode) : base(message) => StatusCode = statusCode;

        public int? StatusCode { get; }
    }
}
