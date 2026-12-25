using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.IO;
using System.Net;
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SingleBoostr
{
    public partial class SettingsForm : Form
    {
        public Settings Settings { get; private set; }

        protected override CreateParams CreateParams
        {
            get
            {
                const int CS_DROPSHADOW = 0x20000;
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Rectangle rect = new Rectangle(new Point(0, 0), new Size(Width - 1, Height - 1));
            using (Pen pen = new Pen(Const.LABEL_HOVER))
                e.Graphics.DrawRectangle(pen, rect);
        }

        public SettingsForm()
        {
            InitializeComponent();
            if (!LoadSettings())
                SaveSettings();
        }

        public bool SaveSettings()
        {
            try
            {
                string jsonStr = JsonConvert.SerializeObject(Settings, Formatting.Indented);
                if (string.IsNullOrWhiteSpace(jsonStr)) return false;
                File.WriteAllText(Const.SETTINGS_FILE, jsonStr);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool LoadSettings()
        {
            if (File.Exists(Const.SETTINGS_FILE))
            {
                string jsonStr = File.ReadAllText(Const.SETTINGS_FILE);
                if (!string.IsNullOrWhiteSpace(jsonStr))
                {
                    try
                    {
                        Settings loaded = JsonConvert.DeserializeObject<Settings>(jsonStr);
                        if (loaded != null)
                        {
                            Settings = loaded;
                            Settings.Verify();
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        MsgBox.Show($"Error parsing {Const.SETTINGS_FILE}. File is probably corrupt. Settings will be reset. Don't mess with the file directly unless you know what you're doing.\nError: {ex.Message}", "Settings error",
                            MsgBox.Buttons.OK, MsgBox.MsgIcon.Error);
                    }
                }
            }

            Settings = new Settings();
            Settings.ChatResponses.Add("I'm idling with SingleBoostr.");
            Settings.ChatResponses.Add("Right now I'm idling games with SingleBoostr!");
            return false;
        }

        public void AddBrowserSessionInfo(SessionInfo info)
        {
            Settings.WebSession = info;
        }

        // Steam deprecated ISteamApps/GetAppList/v2. IStoreService/GetAppList is
        // the supported replacement and requires a normal Steam Web API key.
        // Store the key locally in SteamWebApiKey.txt; never commit it to Git.
        public async Task<bool> DownloadAppList()
        {
            try
            {
                string keyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Const.STEAM_API_KEY_FILE);
                if (!File.Exists(keyPath) || string.IsNullOrWhiteSpace(File.ReadAllText(keyPath)))
                {
                    MsgBox.Show("Steam's old public app-list endpoint has been retired. Create a Steam Web API key and save it in SteamWebApiKey.txt next to SingleBoostr.exe. Do not share or commit your key.", "Steam API key required",
                        MsgBox.Buttons.OK, MsgBox.MsgIcon.Info);
                    return false;
                }

                string apiKey = File.ReadAllText(keyPath).Trim();
                List<App> apps = new List<App>();
                uint lastAppId = 0;
                const int pageSize = 50000;
                const int maxPages = 200;

                using (var client = new WebClient())
                {
                    client.Headers[HttpRequestHeader.UserAgent] = "SingleBoostr/3.3 (Steam app catalog updater)";
                    client.Encoding = Encoding.UTF8;

                    bool completed = false;
                    for (int page = 0; page < maxPages; page++)
                    {
                        var request = new
                        {
                            key = apiKey,
                            max_results = pageSize,
                            include_games = true,
                            include_dlc = true,
                            include_software = false,
                            include_videos = false,
                            include_hardware = false,
                            last_appid = lastAppId
                        };
                        string inputJson = Uri.EscapeDataString(JsonConvert.SerializeObject(request));
                        string url = "https://partner.steam-api.com/IStoreService/GetAppList/v1/?input_json=" + inputJson;

                        string json = await client.DownloadStringTaskAsync(new Uri(url));
                        JObject root = JObject.Parse(json);
                        JToken response = root["response"];
                        JArray pageApps = response?["apps"] as JArray;
                        if (pageApps == null)
                            throw new InvalidDataException("Steam returned an unexpected app-list response.");

                        uint previousLastAppId = lastAppId;
                        uint pageLastAppId = lastAppId;
                        foreach (JToken item in pageApps)
                        {
                            JToken idToken = item["appid"] ?? item["app_id"] ?? item["id"];
                            uint appId;
                            if (idToken == null || !uint.TryParse(idToken.ToString(), out appId))
                                continue;

                            string name = item["name"] == null ? string.Empty : item["name"].ToString();
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                apps.Add(new App { appid = appId, name = name });
                                if (appId > pageLastAppId) pageLastAppId = appId;
                            }
                        }

                        bool hasMore = response["have_more_results"] != null
                            ? response["have_more_results"].Value<bool>()
                            : pageApps.Count >= pageSize;
                        uint returnedLastAppId;
                        JToken lastToken = response["last_appid"] ?? response["last_app_id"];
                        if (lastToken != null && uint.TryParse(lastToken.ToString(), out returnedLastAppId))
                            pageLastAppId = Math.Max(pageLastAppId, returnedLastAppId);

                        if (!hasMore) { completed = true; break; }
                        if (pageLastAppId <= previousLastAppId)
                            throw new InvalidDataException("Steam indicated another page exists but did not return a newer app ID.");
                        lastAppId = pageLastAppId;
                    }
                }

                if (!completed)
                    throw new InvalidDataException("Steam app-list pagination exceeded the safety limit. The cached list was not replaced.");
                if (apps.Count == 0)
                    throw new InvalidDataException("Steam returned an empty app list.");

                var normalized = new
                {
                    applist = new
                    {
                        apps = apps.GroupBy(a => a.appid).Select(g => g.First()).OrderBy(a => a.appid).ToList()
                    }
                };
                string output = JsonConvert.SerializeObject(normalized);
                string outputPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Const.APP_LIST);
                string tempPath = outputPath + ".tmp";
                File.WriteAllText(tempPath, output, Encoding.UTF8);
                if (File.Exists(outputPath))
                    File.Delete(outputPath);
                File.Move(tempPath, outputPath);
                return true;
            }
            catch (WebException ex)
            {
                string detail = ex.Message;
                var response = ex.Response as HttpWebResponse;
                if (response != null)
                    detail += " (HTTP " + (int)response.StatusCode + " " + response.StatusDescription + ")";
                MsgBox.Show("Unable to download Steam's app list. Check your Steam Web API key and internet connection.\n" + detail, "Steam app-list error",
                    MsgBox.Buttons.OK, MsgBox.MsgIcon.Error);
            }
            catch (Exception ex)
            {
                MsgBox.Show("Unable to update Steam's app list.\n" + ex.Message, "Steam app-list error",
                    MsgBox.Buttons.OK, MsgBox.MsgIcon.Error);
            }

            return false;
        }

        private void SettingsForm_Load(object sender, EventArgs e)
        {
            CbEnableChatResponse.Checked = Settings.EnableChatResponse;
            TxtChatResponses.Lines = Settings.ChatResponses.ToArray();
            CbOnlyReplyIfIdling.Checked = Settings.OnlyReplyIfIdling;
            CbWaitBetweenReplies.Checked = Settings.WaitBetweenReplies;
            NumWaitBetweenReplies.Value = Settings.WaitBetweenRepliesTime;
            CbRestartGames.Checked = Settings.RestartGames;
            NumRestartGamesMinutes.Value = Settings.RestartGamesTime;
            CbRestartGamesRandomly.Checked = Settings.RestartGamesAtRandom;
            CbCheckForUpdates.Checked = Settings.CheckForUpdates;
            CbClearRecentlyPlayed.Checked = Settings.ClearRecentlyPlayedOnExit;
            CbForceOnlineStatus.Checked = Settings.ForceOnlineStatus;
            CbSaveAppIdleHistory.Checked = Settings.SaveAppIdleHistory;
            CbJoinSteamGroup.Checked = Settings.JoinSteamGroup;
            CbSaveLoginCookies.Checked = Settings.SaveLoginCookies;
            CbHideToTraybar.Checked = Settings.HideToTraybar;
            CbOnlyIdleGamesWithCertainMinutes.Checked = Settings.OnlyIdleGamesWithCertainMinutes;
            NumOnlyIdleGamesWithCertainMinutes.Value = Settings.NumOnlyIdleGamesWithCertainMinutes;
            NumGamesIdleWhenNoCards.Value = Settings.NumGamesIdleWhenNoCards;
            CbIdleCardsWithMostValue.Checked = Settings.IdleCardsWithMostValue;
            LblClearBlackList.Text = $"Clear {Settings.BlacklistedCardGames.Count} blacklisted card(s)";
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            Settings.EnableChatResponse = CbEnableChatResponse.Checked;
            Settings.ChatResponses = TxtChatResponses.Lines.Where(o => !string.IsNullOrWhiteSpace(o)).ToList();
            Settings.OnlyReplyIfIdling = CbOnlyReplyIfIdling.Checked;
            Settings.WaitBetweenReplies = CbWaitBetweenReplies.Checked;
            Settings.RestartGames = CbRestartGames.Checked;
            Settings.RestartGamesTime = (int)NumRestartGamesMinutes.Value;
            Settings.RestartGamesAtRandom = CbRestartGamesRandomly.Checked;
            Settings.RestartGamesAtRandom = CbRestartGamesRandomly.Checked;
            Settings.CheckForUpdates = CbCheckForUpdates.Checked;
            Settings.ClearRecentlyPlayedOnExit = CbClearRecentlyPlayed.Checked;
            Settings.ForceOnlineStatus = CbForceOnlineStatus.Checked;
            Settings.SaveAppIdleHistory = CbSaveAppIdleHistory.Checked;
            Settings.JoinSteamGroup = CbJoinSteamGroup.Checked;
            Settings.SaveLoginCookies = CbSaveLoginCookies.Checked;
            Settings.HideToTraybar = CbHideToTraybar.Checked;
            Settings.OnlyIdleGamesWithCertainMinutes = CbOnlyIdleGamesWithCertainMinutes.Checked;
            Settings.NumOnlyIdleGamesWithCertainMinutes = (int)NumOnlyIdleGamesWithCertainMinutes.Value;
            Settings.NumGamesIdleWhenNoCards = (int)NumGamesIdleWhenNoCards.Value;
            Settings.IdleCardsWithMostValue = CbIdleCardsWithMostValue.Checked;
            Settings.WaitBetweenRepliesTime = (int)NumWaitBetweenReplies.Value;

            DialogResult = DialogResult.OK;
            ActiveControl = label1;
            SaveSettings();
            Close();
        }

        private void PanelContainer_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void BtnSave_MouseEnter(object sender, EventArgs e) { BtnSave.BackgroundImage = Properties.Resources.Back_Selected; }
        private void BtnSave_MouseLeave(object sender, EventArgs e) { BtnSave.BackgroundImage = Properties.Resources.Back; }
        private void LblDownloadNewAppList_MouseEnter(object sender, EventArgs e) { LblDownloadNewAppList.ForeColor = Const.LABEL_HOVER; }
        private void LblDownloadNewAppList_MouseLeave(object sender, EventArgs e) { LblDownloadNewAppList.ForeColor = Const.LABEL_NORMAL; }

        private async void LblDownloadNewAppList_Click(object sender, EventArgs e)
        {
            LblDownloadNewAppList.Enabled = false;
            try
            {
                if (await DownloadAppList())
                    MsgBox.Show("Downloaded the latest Steam app list! Restart SingleBoostr to load newly added games.", "Success", MsgBox.Buttons.OK, MsgBox.MsgIcon.Info);
            }
            finally
            {
                LblDownloadNewAppList.Enabled = true;
            }
        }

        private void LblClearBlackList_Click(object sender, EventArgs e)
        {
            Settings.BlacklistedCardGames.Clear();
            LblClearBlackList.Text = $"Clear {Settings.BlacklistedCardGames.Count} blacklisted card(s)";
        }
        private void LblClearBlackList_MouseEnter(object sender, EventArgs e) { LblClearBlackList.ForeColor = Const.LABEL_HOVER; }
        private void LblClearBlackList_MouseLeave(object sender, EventArgs e) { LblClearBlackList.ForeColor = Const.LABEL_NORMAL; }

        private void CbEnableChatResponse_CheckedChanged(object sender, EventArgs e)
        {
            if (!Settings.ChatResponseTipDisplayed)
            {
                Settings.ChatResponseTipDisplayed = true;
                MsgBox.Show("Enter multiple lines into the chat responses box and the program will pick a random line every time someone sends you a message.",
                    "Tip!", MsgBox.Buttons.Gotit, MsgBox.MsgIcon.Info);
            }
        }
    }

    public class Settings
    {
        public bool EnableChatResponse { get; set; }
        public List<string> ChatResponses { get; set; } = new List<string>();
        public bool OnlyReplyIfIdling { get; set; } = true;
        public bool WaitBetweenReplies { get; set; } = true;
        public bool RestartGames { get; set; } = true;
        public bool RestartGamesAtRandom { get; set; } = true;
        public bool ForceOnlineStatus { get; set; } = true;
        public bool CheckForUpdates { get; set; } = true;
        public bool ClearRecentlyPlayedOnExit { get; set; }
        public bool SaveAppIdleHistory { get; set; } = true;
        public bool JoinSteamGroup { get; set; } = true;
        public bool SaveLoginCookies { get; set; } = true;
        public bool HideToTraybar { get; set; }
        public bool OnlyIdleGamesWithCertainMinutes { get; set; } = true;
        public int NumOnlyIdleGamesWithCertainMinutes { get; set; } = 120;
        public int NumGamesIdleWhenNoCards { get; set; } = 25;
        public int RestartGamesTime { get; set; } = 60;
        public int WaitBetweenRepliesTime { get; set; } = 10;
        public bool IdleCardsWithMostValue { get; set; } = true;
        public bool VACWarningDisplayed { get; set; }
        public bool ChatResponseTipDisplayed { get; set; }
        public bool ShowedDiscordInfo { get; set; }
        public SessionInfo WebSession { get; set; } = new SessionInfo();
        public List<uint> GameHistoryIds { get; set; } = new List<uint>();
        public List<uint> BlacklistedCardGames { get; set; } = new List<uint>();

        public void Verify()
        {
            if (ChatResponses == null) ChatResponses = new List<string>();
            if (WebSession == null) WebSession = new SessionInfo();
            if (GameHistoryIds == null) GameHistoryIds = new List<uint>();
            if (BlacklistedCardGames == null) BlacklistedCardGames = new List<uint>();
            if (WaitBetweenRepliesTime > 1000 || WaitBetweenRepliesTime < 1) WaitBetweenRepliesTime = 10;
            if (RestartGamesTime > 1000 || RestartGamesTime < 1) RestartGamesTime = 10;
            if (NumGamesIdleWhenNoCards > 33 || NumGamesIdleWhenNoCards < 1) NumGamesIdleWhenNoCards = 10;
            if (NumOnlyIdleGamesWithCertainMinutes > 1000 || NumOnlyIdleGamesWithCertainMinutes < 1) NumOnlyIdleGamesWithCertainMinutes = 10;
        }
    }
}