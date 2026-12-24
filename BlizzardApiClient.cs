using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuckysPriceSync
{
    public sealed class BlizzardApiClient
    {
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        })
        {
            Timeout = TimeSpan.FromSeconds(45)
        };

        public async Task<SyncResult> SyncAsync(AppConfig config, Action<string> log, CancellationToken ct)
        {
            var result = new SyncResult();
            void WriteLog(string msg)
            {
                result.Logs.Add(msg);
                log?.Invoke(msg);
            }

            string clientId = (config.ClientId ?? "").Trim();
            string clientSecret = (config.ClientSecret ?? "").Trim();
            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
            {
                result.Summary = "Missing Blizzard Client ID or Client Secret.";
                WriteLog(result.Summary);
                return result;
            }

            string region = string.Equals(config.Region, "eu", StringComparison.OrdinalIgnoreCase) ? "eu" : "us";
            string apiHost = $"https://{region}.api.blizzard.com";
            string ns = $"dynamic-forever-{region}";

            var selected = config.SelectedHouses ?? new List<string>();
            if (selected.Count == 0)
            {
                result.Summary = "Select at least one WoW Forever server/faction checkbox.";
                WriteLog(result.Summary);
                return result;
            }

            string token;
            try
            {
                WriteLog($"Requesting Blizzard OAuth token ({region.ToUpperInvariant()})...");
                token = await GetAccessTokenAsync(clientId, clientSecret, ct);
                WriteLog("OAuth token acquired.");
            }
            catch (Exception ex)
            {
                result.Summary = $"Blizzard login failed: {ex.Message}";
                WriteLog(result.Summary);
                return result;
            }

            var housesOutput = new Dictionary<string, Dictionary<int, long>>(StringComparer.Ordinal);
            var selectedByRuleset = PriceCatalog.AllHouses
                .Where(h => selected.Contains(h.Key, StringComparer.OrdinalIgnoreCase))
                .GroupBy(h => new { h.RulesetKey, h.RulesetId });

            int totalItems = 0;

            foreach (var group in selectedByRuleset)
            {
                int rulesetId = group.Key.RulesetId;
                string rulesetKey = group.Key.RulesetKey;
                string indexUrl = $"{apiHost}/data/wow/ruleset/{rulesetId}/auctions/?namespace={ns}";

                WriteLog($"Checking {rulesetKey} ruleset index...");
                JsonDocument indexDoc;
                try
                {
                    indexDoc = await GetJsonAsync(indexUrl, token, ct);
                }
                catch (Exception ex)
                {
                    WriteLog($"Could not read {rulesetKey} index: {ex.Message}");
                    continue;
                }

                using (indexDoc)
                {
                    var houseEntries = ExtractHouseEntries(indexDoc.RootElement);
                    if (houseEntries.Count == 0)
                    {
                        WriteLog($"No auction houses found in {rulesetKey} response.");
                        continue;
                    }

                    foreach (var target in group)
                    {
                        var matched = MatchHouse(houseEntries, target.Faction);
                        if (matched == null)
                        {
                            string available = string.Join(", ", houseEntries.Select(e => $"#{e.Id}({e.DisplayLabel})"));
                            WriteLog($"Could not match {target.Key}. Available: {available}");
                            continue;
                        }

                        var lowestPrices = new Dictionary<int, long>();
                        int generalCount = 0;
                        int commodityCount = 0;

                        // General / gear auctions
                        string genUrl = $"{apiHost}/data/wow/ruleset/{rulesetId}/auctions/{matched.Id}?namespace={ns}";
                        try
                        {
                            using var genDoc = await GetJsonAsync(genUrl, token, ct);
                            generalCount = MergeAuctionPrices(genDoc.RootElement, lowestPrices);
                        }
                        catch (Exception ex)
                        {
                            WriteLog($"General auctions warning ({target.Key} #{matched.Id}): {ex.Message}");
                        }

                        // Commodities auctions
                        string comUrl = $"{apiHost}/data/wow/ruleset/{rulesetId}/auctions/{matched.Id}/commodities?namespace={ns}";
                        try
                        {
                            using var comDoc = await GetJsonAsync(comUrl, token, ct);
                            commodityCount = MergeAuctionPrices(comDoc.RootElement, lowestPrices);
                        }
                        catch (Exception ex)
                        {
                            WriteLog($"Commodities warning ({target.Key} #{matched.Id}): {ex.Message}");
                        }

                        if (lowestPrices.Count > 0)
                        {
                            housesOutput[target.Key] = lowestPrices;
                            totalItems += lowestPrices.Count;
                            WriteLog($"Synced {target.Key}: {lowestPrices.Count:N0} items (gen: {generalCount:N0}, com: {commodityCount:N0}).");
                        }
                        else
                        {
                            WriteLog($"No buyout/unit prices returned for {target.Key} (#{matched.Id}).");
                        }
                    }
                }
            }

            if (housesOutput.Count == 0)
            {
                result.Summary = "No auction data could be matched. Check the log above for details.";
                return result;
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string lua = AppStorage.BuildLuaFile(nowUnix, housesOutput, $"Blizzard WoW Forever API {region.ToUpperInvariant()}");
            AppStorage.WriteLivePricesAtomic(config.AddonFolder, lua);

            result.Success = true;
            result.HasNewerData = true;
            result.GeneratedAt = nowUnix;
            result.HousesWritten = housesOutput.Count;
            result.TotalItems = totalItems;
            result.Summary = $"Saved {housesOutput.Count} house(s), {totalItems:N0} items to LivePrices.lua.";
            WriteLog(result.Summary);
            return result;
        }

        private static async Task<string> GetAccessTokenAsync(string clientId, string clientSecret, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://oauth.battle.net/token");
            string rawCreds = $"{clientId}:{clientSecret}";
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawCreds));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", b64);
            req.Content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "client_credentials")
            });

            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new InvalidOperationException("Invalid Client ID or Secret (or still activating — new keys can take ~10 min).");
                }
                throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("access_token", out var tok))
            {
                return tok.GetString() ?? throw new InvalidOperationException("Empty access token.");
            }
            throw new InvalidOperationException("Token missing from Blizzard response.");
        }

        private static async Task<JsonDocument> GetJsonAsync(string url, string token, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}");
            }

            var stream = await resp.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }

        private sealed class HouseEntry
        {
            public int Id { get; set; }
            public string RawText { get; set; } = "";
            public string DisplayLabel { get; set; } = "";
        }

        private static List<HouseEntry> ExtractHouseEntries(JsonElement root)
        {
            var entries = new List<HouseEntry>();
            JsonElement arrayEl = default;
            bool found = false;

            if (root.ValueKind == JsonValueKind.Array)
            {
                arrayEl = root;
                found = true;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var propName in new[] { "auctions", "auction_houses", "houses", "connected_realms" })
                {
                    if (root.TryGetProperty(propName, out var candidate) && candidate.ValueKind == JsonValueKind.Array)
                    {
                        arrayEl = candidate;
                        found = true;
                        break;
                    }
                }
            }

            if (!found) return entries;

            foreach (var item in arrayEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int id)) continue;

                var parts = new List<string>();
                AddStringProp(item, "name", parts);
                AddStringProp(item, "label", parts);
                AddStringProp(item, "description", parts);
                AddStringProp(item, "type", parts);

                if (item.TryGetProperty("faction", out var fac))
                {
                    if (fac.ValueKind == JsonValueKind.String)
                    {
                        parts.Add(fac.GetString() ?? "");
                    }
                    else if (fac.ValueKind == JsonValueKind.Object)
                    {
                        AddStringProp(fac, "type", parts);
                        AddStringProp(fac, "name", parts);
                    }
                }

                string combined = string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
                entries.Add(new HouseEntry
                {
                    Id = id,
                    RawText = combined.ToLowerInvariant(),
                    DisplayLabel = string.IsNullOrWhiteSpace(combined) ? "unnamed" : combined
                });
            }

            return entries;
        }

        private static void AddStringProp(JsonElement obj, string prop, List<string> target)
        {
            if (!obj.TryGetProperty(prop, out var el)) return;
            if (el.ValueKind == JsonValueKind.String)
            {
                target.Add(el.GetString() ?? "");
            }
            else if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("en_US", out var en) && en.ValueKind == JsonValueKind.String)
            {
                target.Add(en.GetString() ?? "");
            }
        }

        private static HouseEntry MatchHouse(List<HouseEntry> entries, string faction)
        {
            string f = faction.ToLowerInvariant();
            string other = f == "alliance" ? "horde" : "alliance";

            // Prefer exact faction mention without the opposite faction
            var exact = entries.FirstOrDefault(e => e.RawText.Contains(f) && !e.RawText.Contains(other));
            if (exact != null) return exact;

            // Any mention
            var partial = entries.FirstOrDefault(e => e.RawText.Contains(f));
            if (partial != null) return partial;

            // Neutral/shared single-house fallback
            if (entries.Count == 1) return entries[0];
            return entries.FirstOrDefault(e => e.RawText.Contains("neutral") || e.RawText.Contains("shared"));
        }

        private static int MergeAuctionPrices(JsonElement root, Dictionary<int, long> lowestPrices)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("auctions", out var auctions) || auctions.ValueKind != JsonValueKind.Array)
            {
                return 0;
            }

            int seen = 0;
            foreach (var auc in auctions.EnumerateArray())
            {
                seen++;
                if (!auc.TryGetProperty("item", out var itemObj) || !itemObj.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int itemId) || itemId <= 0)
                {
                    continue;
                }

                long qty = 1;
                if (auc.TryGetProperty("quantity", out var qEl) && qEl.TryGetInt64(out long q) && q > 0)
                {
                    qty = q;
                }

                long unitCopper = 0;
                if (auc.TryGetProperty("unit_price", out var upEl) && upEl.TryGetInt64(out long up) && up > 0)
                {
                    unitCopper = up;
                }
                else if (auc.TryGetProperty("buyout", out var boEl) && boEl.TryGetInt64(out long bo) && bo > 0)
                {
                    unitCopper = qty > 1 ? Math.Max(1, bo / qty) : bo;
                }

                if (unitCopper <= 0) continue;

                if (!lowestPrices.TryGetValue(itemId, out long existing) || unitCopper < existing)
                {
                    lowestPrices[itemId] = unitCopper;
                }
            }

            return seen;
        }
    }
}
