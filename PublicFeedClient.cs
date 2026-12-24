using System;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuckysPriceSync
{
    public sealed class PublicFeedClient
    {
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        private static readonly Regex ItemCountRegex = new Regex(@"\[\d+\]=\d+", RegexOptions.Compiled);

        public async Task<SyncResult> SyncAsync(AppConfig config, Action<string> log, CancellationToken ct)
        {
            var result = new SyncResult();
            void WriteLog(string msg)
            {
                result.Logs.Add(msg);
                log?.Invoke(msg);
            }

            string baseUrl = (config.PublicFeedBaseUrl ?? "").Trim();
            if (string.IsNullOrEmpty(baseUrl) || baseUrl.Contains("YOUR_USER", StringComparison.OrdinalIgnoreCase))
            {
                result.Summary = "Enter your public GitHub feed URL first — or switch to Direct Blizzard API.";
                WriteLog(result.Summary);
                return result;
            }

            if (!baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                result.Summary = "Public feed URL must start with https://";
                WriteLog(result.Summary);
                return result;
            }

            if (!baseUrl.EndsWith("/")) baseUrl += "/";
            string region = string.Equals(config.Region, "eu", StringComparison.OrdinalIgnoreCase) ? "eu" : "us";
            string fileUrl = $"{baseUrl}LivePrices-{region}.lua";

            WriteLog($"Checking public feed: {fileUrl}");

            string lua;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, fileUrl);
                req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                req.Headers.UserAgent.ParseAdd("LuckysPriceSync/1.0");

                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    result.Summary = $"Feed returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                    WriteLog(result.Summary);
                    return result;
                }

                lua = await resp.Content.ReadAsStringAsync(ct);
            }
            catch (Exception ex)
            {
                result.Summary = $"Could not reach public feed: {ex.Message}";
                WriteLog(result.Summary);
                return result;
            }

            if (string.IsNullOrWhiteSpace(lua) || !lua.Contains("ns.LoadLuckyPrices", StringComparison.Ordinal))
            {
                result.Summary = "Downloaded file does not look like a valid LivePrices.lua feed.";
                WriteLog(result.Summary);
                return result;
            }

            long feedTs = AppStorage.ExtractTimestampFromLua(lua);
            long localTs = AppStorage.ReadExistingLivePricesTimestamp(config.AddonFolder);
            int itemCount = ItemCountRegex.Matches(lua).Count;

            if (feedTs > 0 && localTs > 0 && feedTs <= localTs)
            {
                result.Success = true;
                result.HasNewerData = false;
                result.GeneratedAt = feedTs;
                result.TotalItems = itemCount;
                result.Summary = $"Already up to date ({itemCount:N0} items).";
                WriteLog(result.Summary);
                return result;
            }

            AppStorage.WriteLivePricesAtomic(config.AddonFolder, lua);
            result.Success = true;
            result.HasNewerData = true;
            result.GeneratedAt = feedTs;
            result.TotalItems = itemCount;
            result.Summary = $"Updated LivePrices.lua from public feed ({itemCount:N0} items).";
            WriteLog(result.Summary);
            return result;
        }
    }
}
