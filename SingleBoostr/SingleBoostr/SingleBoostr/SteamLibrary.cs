using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SingleBoostr
{
    // Read only the current user's Steam account identifier and local library files.
    // No Steam password, cookies, private native interfaces, or developer services.
    internal static class SteamLibrary
    {
        private const ulong IndividualBase = 76561197960265728UL;
        internal static ulong AccountId { get; private set; }
        internal static string Status { get; private set; } = "";
        internal static string CachePath => Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "SteamWebApiKey.txt");
        private static string OwnedPath => "owned-" + AccountId + ".json";
        private static string ManualPath => "manual-" + AccountId + ".json";
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        private static string SteamPath()
        {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", "") as string;
            return string.IsNullOrWhiteSpace(path)
                ? (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", "") as string ?? "")
                : path;
        }

        internal static bool DetectAccount()
        {
            try
            {
                object active = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0);
                uint id = unchecked((uint)Convert.ToInt32(active, CultureInfo.InvariantCulture));
                AccountId = id == 0 ? 0 : IndividualBase + id;
            }
            catch { AccountId = 0; }
            return AccountId != 0;
        }

        private static string ReadVdfValue(string source, string key)
        {
            var match = Regex.Match(source, "\"" + Regex.Escape(key) + "\"\\s+\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"") : "";
        }

        private static IEnumerable<App> ReadInstalled()
        {
            var results = new List<App>();
            try
            {
                string steam = SteamPath();
                if (string.IsNullOrEmpty(steam)) return results;
                var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase))
                        locations.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
                foreach (string location in locations)
                {
                    try
                    {
                        foreach (string path in Directory.EnumerateFiles(Path.Combine(location, "steamapps"), "appmanifest_*.acf"))
                        {
                            string data = File.ReadAllText(path);
                            uint id;
                            if (!uint.TryParse(ReadVdfValue(data, "appid"), out id) || id == 0) continue;
                            string name = ReadVdfValue(data, "name");
                            if (!string.IsNullOrWhiteSpace(name)) results.Add(new App { appid = id, name = name + " [installed]" });
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch { /* Missing Steam configuration is a recoverable condition. */ }
            return results;
        }

        private static List<App> ReadCache(string path)
        {
            try
            {
                if (File.Exists(path))
                    return JsonConvert.DeserializeObject<List<App>>(File.ReadAllText(path)) ?? new List<App>();
            }
            catch { }
            return new List<App>();
        }

        private static void SaveCache(string path, IEnumerable<App> apps)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(apps.Select(a => new { a.appid, a.name }), Formatting.Indented));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        internal static async Task<List<App>> Load(bool refresh)
        {
            if (!DetectAccount())
            {
                Status = "Sign into Steam and refresh to load your account.";
                return new List<App>();
            }
            ulong account = AccountId;
            string path = OwnedPath;
            var owned = ReadCache(path);
            bool live = false;
            string why = "API key not configured";
            if (refresh)
            {
                try
                {
                    string key = Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY") ?? "";
                    if (string.IsNullOrWhiteSpace(key) && File.Exists(CachePath)) key = File.ReadAllText(CachePath);
                    key = key.Trim();
                    if (Regex.IsMatch(key, "^[A-Fa-f0-9]{32}$"))
                    {
                        string url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?steamid=" +
                            account.ToString(CultureInfo.InvariantCulture) + "&include_appinfo=1&include_played_free_games=1&key=" + Uri.EscapeDataString(key);
                        using (var response = await Client.GetAsync(url))
                        {
                            why = "Steam API HTTP " + (int)response.StatusCode;
                            if (response.IsSuccessStatusCode)
                            {
                                JObject root = JObject.Parse(await response.Content.ReadAsStringAsync());
                                var result = root["response"];
                                var games = result?["games"] as JArray;
                                int? count = (int?)result?["game_count"];
                                if (games == null && count != 0)
                                    why = "Steam did not return a visible game library";
                                else
                                {
                                    var fresh = (games ?? new JArray()).Select(g => new App
                                    {
                                        appid = (uint?)g["appid"] ?? 0,
                                        name = (string)g["name"] ?? ""
                                    }).Where(g => g.appid > 0).ToList();
                                    foreach (var g in fresh) if (string.IsNullOrWhiteSpace(g.name)) g.name = "App " + g.appid;
                                    if (fresh.Count == 0 && owned.Count > 0)
                                        why = "Steam returned no games; keeping your cached library";
                                    else
                                    {
                                        owned = fresh;
                                        live = true;
                                        try { SaveCache(path, owned); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception) { why = "Steam library request failed; cached/installed games shown"; }
            }
            // Ownership is not inferred from installation. Non-API results have explicit labels.
            var merged = new Dictionary<uint, App>();
            foreach (var g in ReadInstalled().Concat(ReadCache(ManualPath)).Concat(owned))
                if (g != null && g.appid > 0 && !string.IsNullOrWhiteSpace(g.name)) merged[g.appid] = g;
            Status = live ? owned.Count + " owned games from Steam"
                : why + " — " + owned.Count + " cached games; installed/manual games are labeled.";
            return merged.Values.OrderBy(g => g.name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal static string DescribeStatus(string json, string account)
        {
            var players = JObject.Parse(json)["response"]?["players"] as JArray;
            var player = players?.FirstOrDefault(p => (string)p["steamid"] == account);
            if (player == null) return "Steam returned no matching profile.";
            string id = (string)player["gameid"];
            if (string.IsNullOrWhiteSpace(id) || id == "0")
                return "Steam returned no visible current game. Status can be delayed or private.";
            return "Steam reports " + ((string)player["gameextrainfo"] ?? "a game") + " (AppID " + id + ").";
        }

        internal static async Task<Dictionary<uint,int>> Minutes(ulong account)
        {
            var totals = new Dictionary<uint,int>();
            if (account == 0 || !DetectAccount() || account != AccountId) return totals;
            string key = Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY") ?? "";
            if (string.IsNullOrWhiteSpace(key) && File.Exists(CachePath)) key = File.ReadAllText(CachePath);
            key = key.Trim();
            if (!Regex.IsMatch(key, "^[A-Fa-f0-9]{32}$")) return totals;
            var url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?steamid=" +
                account.ToString(CultureInfo.InvariantCulture) + "&include_played_free_games=1&key=" + key;
            var json = JObject.Parse(await Client.GetStringAsync(url));
            var games = json["response"]?["games"] as JArray;
            if (games != null) foreach (var g in games)
                if (g["appid"] != null && g["playtime_forever"] != null) totals[(uint)g["appid"]] = (int)g["playtime_forever"];
            return totals;
        }
        internal static async Task<string> CheckStatus(ulong account)
        {
            try
            {
                if (!DetectAccount() || account != AccountId) return "Steam account changed. Stop and refresh.";
                string key = Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY") ?? "";
                if (string.IsNullOrWhiteSpace(key) && File.Exists(CachePath)) key = File.ReadAllText(CachePath);
                key = key.Trim();
                if (!Regex.IsMatch(key, "^[A-Fa-f0-9]{32}$")) return "Save your Steam Web API key in SteamWebApiKey.txt beside SingleBoostr.exe.";
                string id = account.ToString(CultureInfo.InvariantCulture);
                using (var response = await Client.GetAsync("https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?steamids=" + id + "&key=" + key))
                {
                    if (!response.IsSuccessStatusCode) return "Steam profile request returned HTTP " + (int)response.StatusCode;
                    return DescribeStatus(await response.Content.ReadAsStringAsync(), id);
                }
            }
            catch { return "Unable to check Steam profile. Check the key file and connection."; }
        }

        internal static async Task<App> Add(uint id)
        {
            if (id == 0 || AccountId == 0) return null;
            string name = "App " + id;
            try
            {
                string url = "https://store.steampowered.com/api/appdetails/?appids=" + id + "&filters=basic";
                var root = JObject.Parse(await Client.GetStringAsync(url));
                name = (string)root[id.ToString()]?["data"]?["name"] ?? name;
            }
            catch { }
            var app = new App { appid = id, name = name + " [manual]" };
            var games = ReadCache(ManualPath).Where(x => x != null && x.appid != id).ToList();
            games.Add(app);
            SaveCache(ManualPath, games);
            return app;
        }
    }
}
