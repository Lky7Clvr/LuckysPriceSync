using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LuckysPriceSync
{
    public sealed class RulesetDefinition
    {
        public string Key { get; set; }
        public int RulesetId { get; set; }
        public string DisplayName { get; set; }
    }

    public sealed class HouseChoice
    {
        public string Key { get; set; }
        public string RulesetKey { get; set; }
        public int RulesetId { get; set; }
        public string Faction { get; set; }
        public string Label { get; set; }
    }

    public sealed class AppConfig
    {
        // "public" (default, zero API keys needed) or "direct" (your own Battle.net API key)
        public string SourceMode { get; set; } = "public";

        // Public GitHub raw base URL holding LivePrices-us.lua and LivePrices-eu.lua
        // Example: https://raw.githubusercontent.com/YOUR_USER/LuckysPriceSync/prices/
        public string PublicFeedBaseUrl { get; set; } = "https://raw.githubusercontent.com/YOUR_USER/LuckysPriceSync/prices/";

        // Stored strictly locally in %AppData%\LuckysPriceSync\config.json (never inside WoW AddOns)
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";

        public string Region { get; set; } = "us"; // "us" or "eu"
        public List<string> SelectedHouses { get; set; } = new List<string> { "PvP-Alliance", "Normal-Horde" };
        public string AddonFolder { get; set; } = "";
        public bool AlertsEnabled { get; set; } = true;
        public int SyncIntervalMinutes { get; set; } = 15;
    }

    public sealed class SyncResult
    {
        public bool Success { get; set; }
        public bool HasNewerData { get; set; }
        public long GeneratedAt { get; set; }
        public int TotalItems { get; set; }
        public int HousesWritten { get; set; }
        public string Summary { get; set; } = "";
        public List<string> Logs { get; set; } = new List<string>();
    }

    public static class PriceCatalog
    {
        public static readonly List<RulesetDefinition> Rulesets = new List<RulesetDefinition>
        {
            new RulesetDefinition { Key = "PvP", RulesetId = 1, DisplayName = "PvP" },
            new RulesetDefinition { Key = "Normal", RulesetId = 2, DisplayName = "Normal" },
            new RulesetDefinition { Key = "RP", RulesetId = 3, DisplayName = "RP" },
            new RulesetDefinition { Key = "Hardcore", RulesetId = 4, DisplayName = "Hardcore" },
            new RulesetDefinition { Key = "RPPvP", RulesetId = 15, DisplayName = "RP PvP" }
        };

        public static readonly List<HouseChoice> AllHouses = BuildAllHouses();

        private static List<HouseChoice> BuildAllHouses()
        {
            var list = new List<HouseChoice>();
            foreach (var r in Rulesets)
            {
                list.Add(new HouseChoice
                {
                    Key = $"{r.Key}-Alliance",
                    RulesetKey = r.Key,
                    RulesetId = r.RulesetId,
                    Faction = "Alliance",
                    Label = $"{r.DisplayName} - Alliance"
                });
                list.Add(new HouseChoice
                {
                    Key = $"{r.Key}-Horde",
                    RulesetKey = r.Key,
                    RulesetId = r.RulesetId,
                    Faction = "Horde",
                    Label = $"{r.DisplayName} - Horde"
                });
            }
            return list;
        }
    }

    public static class AppStorage
    {
        private static readonly Regex TimestampRegex = new Regex(
            @"ns\.LoadLuckyPrices\(\s*(\d+)",
            RegexOptions.Compiled
        );

        public static string ConfigDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuckysPriceSync");

        public static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

        public static AppConfig LoadConfig()
        {
            AppConfig cfg = null;
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    cfg = JsonSerializer.Deserialize<AppConfig>(json);
                }
            }
            catch
            {
                cfg = null;
            }

            cfg ??= new AppConfig();
            if (cfg.SelectedHouses == null || cfg.SelectedHouses.Count == 0)
            {
                cfg.SelectedHouses = new List<string> { "PvP-Alliance", "Normal-Horde" };
            }
            if (string.IsNullOrWhiteSpace(cfg.AddonFolder) || !Directory.Exists(cfg.AddonFolder))
            {
                string detected = DetectAddonFolder();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    cfg.AddonFolder = detected;
                }
            }
            if (cfg.SyncIntervalMinutes < 5) cfg.SyncIntervalMinutes = 15;
            if (cfg.Region != "eu") cfg.Region = "us";
            if (cfg.SourceMode != "direct") cfg.SourceMode = "public";
            return cfg;
        }

        public static void SaveConfig(AppConfig cfg)
        {
            Directory.CreateDirectory(ConfigDirectory);
            string json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, ConfigPath, true);
        }

        public static string DetectAddonFolder()
        {
            var candidates = new List<string>
            {
                @"Z:\Games\Battle.net\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                @"C:\Program Files (x86)\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                @"C:\Program Files\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                @"D:\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                @"D:\Games\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                @"E:\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                @"Z:\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips"
            };

            foreach (var dir in candidates)
            {
                if (Directory.Exists(dir)) return dir;
            }

            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                string[] subPaths =
                {
                    @"Games\Battle.net\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                    @"Battle.net\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                    @"Games\World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips",
                    @"World of Warcraft\_forever_\Interface\AddOns\LuckysTweaks_PriceTooltips"
                };

                foreach (var sub in subPaths)
                {
                    string full = Path.Combine(drive.RootDirectory.FullName, sub);
                    if (Directory.Exists(full)) return full;
                }
            }

            return "";
        }

        public static long ReadExistingLivePricesTimestamp(string addonFolder)
        {
            try
            {
                string file = Path.Combine(addonFolder, "LivePrices.lua");
                if (!File.Exists(file)) return 0;

                using var reader = new StreamReader(file, Encoding.UTF8);
                for (int i = 0; i < 20 && !reader.EndOfStream; i++)
                {
                    string line = reader.ReadLine() ?? "";
                    var m = TimestampRegex.Match(line);
                    if (m.Success && long.TryParse(m.Groups[1].Value, out long ts))
                    {
                        return ts;
                    }
                }
            }
            catch
            {
                // Ignore read issues
            }
            return 0;
        }

        public static long ExtractTimestampFromLua(string luaContent)
        {
            if (string.IsNullOrEmpty(luaContent)) return 0;
            var m = TimestampRegex.Match(luaContent);
            return (m.Success && long.TryParse(m.Groups[1].Value, out long ts)) ? ts : 0;
        }

        public static void WriteLivePricesAtomic(string addonFolder, string luaContent)
        {
            Directory.CreateDirectory(addonFolder);
            string target = Path.Combine(addonFolder, "LivePrices.lua");
            string temp = Path.Combine(addonFolder, "LivePrices.tmp");
            File.WriteAllText(temp, luaContent, new UTF8Encoding(false));
            File.Move(temp, target, true);
        }

        public static string BuildLuaFile(long generatedAt, Dictionary<string, Dictionary<int, long>> houses, string sourceLabel)
        {
            var sb = new StringBuilder(1024 * 64);
            string utcText = DateTimeOffset.FromUnixTimeSeconds(generatedAt).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'");

            sb.AppendLine($"-- Auto-generated by Lucky's Price Sync ({sourceLabel})");
            sb.AppendLine($"-- Generated UTC: {utcText}");
            sb.AppendLine("local _, ns = ...");
            sb.AppendLine("if not ns or not ns.LoadLuckyPrices then return end");
            sb.AppendLine($"ns.LoadLuckyPrices({generatedAt}, {{");

            foreach (var kvp in houses.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string safeKey = kvp.Key.Replace("\\", "").Replace("\"", "");
                sb.AppendLine($"  [\"{safeKey}\"] = {{");
                sb.AppendLine($"    ts = {generatedAt},");
                sb.AppendLine("    items = {");

                int countOnLine = 0;
                foreach (var item in kvp.Value.OrderBy(x => x.Key))
                {
                    if (countOnLine == 0) sb.Append("      ");
                    sb.Append($"[{item.Key}]={item.Value},");
                    countOnLine++;
                    if (countOnLine >= 12)
                    {
                        sb.AppendLine();
                        countOnLine = 0;
                    }
                }
                if (countOnLine > 0) sb.AppendLine();

                sb.AppendLine("    },");
                sb.AppendLine("  },");
            }

            sb.AppendLine("})");
            return sb.ToString();
        }

        public static bool IsWowRunning()
        {
            string[] names = { "Wow", "Wow-64", "WowClassic", "WowForever", "WowT", "WowB" };
            foreach (var n in names)
            {
                try
                {
                    if (Process.GetProcessesByName(n).Length > 0) return true;
                }
                catch
                {
                    // Ignore process access errors
                }
            }
            return false;
        }
    }
}
