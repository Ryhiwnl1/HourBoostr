using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;
using System.Globalization;
using System.Net;
using System.Windows.Forms;
using System.Media;
using System.Runtime.InteropServices;
using System.Reflection;
using System.IO;
using System.Diagnostics;
using Microsoft.Win32;
using Steam4NET;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SingleBoostr
{
    public partial class MainForm : Form
    {
        private Log _log;
        private Log _logChat;
        private SteamWeb _steamWeb;
        private DonateForm _donation;
        private SettingsForm _settings;
        private Dictionary<ulong, DateTime> _chatResponses = new Dictionary<ulong, DateTime>();

        private bool _canGoBack;
        private bool _appExiting;
        private bool _appCountWarningDisplayed;

        private Session _activeSession;
        private WindowPanel _activeWindow;
        private DateTime _idleTimeStarted;

        private List<App> _appList = new List<App>();
        private List<App> _appListActive = new List<App>();
        private List<App> _appListBadges = new List<App>();
        private List<App> _appListSelected = new List<App>();

        private App _appCurrentBadge;
            
        private ISteam006 _steam006;
        private IClientUser _clientUser;
        private ISteamApps001 _steamApps001;
        private ISteamApps003 _steamApps003;
        private IClientEngine _clientEngine;
        private ISteamUser016 _steamUser016;
        private IClientFriends _clientFriends;
        private ISteamClient012 _steamClient012;
        private ISteamFriends002 _steamFriends002;

        private int _user;
        private int _pipe;

        public MainForm()
        {
            InitializeComponent();
        }
        
        private enum WindowPanel
        {
            Start, Loading, Tos, Idle, IdleStarted, Cards, CardsStarted
        }
        
        private enum Session
        {
            None, Idle, Cards, CardsBatch
        }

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

        private void MainForm_Load(object sender, EventArgs e)
        {
            _log = new Log("Main.txt");
            _logChat = new Log("Chat.txt");

            _settings = new SettingsForm();
            _donation = new DonateForm();

            Directory.CreateDirectory("Error");

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            if (!Program.Smoke && IsDuplicateAlreadyRunning()) { Close(); return; }
            PanelStartBtnCards.Enabled = false;
            ToolTip.SetToolTip(PanelStartBtnCards, "Legacy browser card login is disabled.");
            PanelIdleTxtSearch.Width = 185;
            var add = new Button { Text = "Add ID", Left = 201, Top = 116, Width = 60, Height = 28, ForeColor = Color.Black, BackColor = Color.White };
            var refresh = new Button { Text = "Reload", Left = 262, Top = 116, Width = 62, Height = 28, ForeColor = Color.Black, BackColor = Color.White };
            add.Click += async (o,e2) => { add.Enabled = false; try { await AddByAppId(); } finally { add.Enabled = true; } };
            refresh.Click += async (o,e2) => { if (_startingHelpers || _activeSession != Session.None) return;
                try { await ReloadLibrary(true); MessageBox.Show(SteamLibrary.Status); } catch (Exception ex) { MessageBox.Show(ex.Message); } };
            PanelIdle.Controls.Add(add); PanelIdle.Controls.Add(refresh); add.BringToFront(); refresh.BringToFront();
            if (Program.Smoke) _settings.Settings.VACWarningDisplayed = false;
        /*Here we're just setting a placeholder text for the AppSearch textbox in the Idle panel*/
            if (!PanelIdleTxtSearch.IsDisposed)
                NativeMethods.SendMessage(PanelIdleTxtSearch.Handle, Const.EM_SETCUEBANNER, IntPtr.Zero, "Search game");

            if (_settings.Settings.VACWarningDisplayed)
            {
                ShowWindow(WindowPanel.Loading);
                InitializeApp();
            }
            else
            {
                /*We'll display the Terms of Service in whatever language the user is running on his computer.
                 Provided that we have that translation, of course.*/
                string language = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
                PanelTosLblText.Text = localization.TermsOfService.GetTermsOfService(language);
                ShowWindow(WindowPanel.Tos);
                if (Program.Smoke) PanelTosBtnAccept_Click(this, EventArgs.Empty);
            }

            PanelStartLblVersion.Text = $"v{Application.ProductVersion}";
            ToolTip.OwnerDraw = true;
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            StopApps();
            _appExiting = true;
            BgwSteamCallback.CancelAsync();

            if (_settings != null && _settings.Settings.SaveAppIdleHistory && _loadedAccount != 0)
            {
                _settings.Settings.GameHistoryIds = _appListSelected.Select(o => o.appid).ToList();
                _settings.SaveSettings();
            }

            
        AppNotifyIcon.Visible = false;
            AppNotifyIcon.Dispose();
        }

        private void MainForm_Deactivate(object sender, EventArgs e)
        {
            /*We set the active control to a random label else when the user tabs out of the form
             it will automatically focus the next button which makes it get a clunky border
             which looks absolutely awful.*/
            ActiveControl = PanelUserLblName;
        }


        private void PanelCardsStartedLblOptions_Click(object sender, EventArgs e)
        {
            /*The options button in CardsStarted opens a ContextMenuStrip on right click.
             So here we will make it work with left click as well.*/
            Label btnSender = (Label)sender;
            Point ptLowerLeft = new Point(0, btnSender.Height);
            ptLowerLeft = btnSender.PointToScreen(ptLowerLeft);
            CardsStartedOptionsMenu.Show(ptLowerLeft);
        }

        private void CardsStartedOptionsMenuBtnBlacklist_Click(object sender, EventArgs e)
        {
            if (_appCurrentBadge == null)
            {
                _log.Write(Log.LogLevel.Error, $"Current app is null. Unable to add it to block list. Hmmmm ...");
                return;
            }

            //https://github.com/dotnet/roslyn/pull/3507
            var diag = MsgBox.Show($"Do you want to blacklist {_appCurrentBadge.name}? You can always undo this in Settings.", "Blacklist game", MsgBox.Buttons.YesNo, MsgBox.MsgIcon.Question);
            if (diag == DialogResult.Yes)
            {
                _settings.Settings.BlacklistedCardGames.Add(_appCurrentBadge.appid);
                StartNextCard();
            }
        }

        private void CardsStartedOptionsMenuBtnSortQueue_Click(object sender, EventArgs e)
        {
            QueueForm frm = null;
            if (_settings.Settings.OnlyIdleGamesWithCertainMinutes)
            {
                int minimumMinutes = _settings.Settings.NumOnlyIdleGamesWithCertainMinutes;
                frm = new QueueForm(_appListBadges.Where(o => o.card.minutesplayed > minimumMinutes).ToList(), _appCurrentBadge);
            }
            else
            {
                frm = new QueueForm(_appListBadges, _appCurrentBadge);
            }

            if (frm.ShowDialog() == DialogResult.OK)
                _appListBadges = frm.AppList.Union(_appListBadges).ToList();
        }

        private void PanelStartLblVersion_Click(object sender, EventArgs e)
        {
            Process.Start(Const.REPO_RELEASE_URL);
        }

        private void MessageText_Click(object sender, EventArgs e, string url)
        {
            Process.Start(url);
        }

        private void CloseText_Click(object sender, EventArgs e)
        {
            Control control = (Control)sender;
            Control grandparent = control?.Parent?.Parent;

            if (grandparent != null)
                PanelStartChatPanel.Controls.Remove(grandparent);
        }

        private void showToolStripMenuItemExit_Click(object sender, EventArgs e)
        {
            ExitApplication();
        }

        private void PanelCardsStartedBtnHide_Click(object sender, EventArgs e)
        {
            if (_settings.Settings.HideToTraybar)
            {
                Hide();
                AppNotifyIcon.ShowBalloonTip(1000, "SingleBoostr", "I'm down here.", ToolTipIcon.Info);
            }
            else
            {
                WindowState = FormWindowState.Minimized;
            }
        }

        private void PanelIdleStartedBtnHide_Click(object sender, EventArgs e)
        {
            if (_settings.Settings.HideToTraybar)
            {
                Hide();
                AppNotifyIcon.ShowBalloonTip(1000, "SingleBoostr", "I'm down here.", ToolTipIcon.Info);
            }
            else
            {
                WindowState = FormWindowState.Minimized;
            }
        }

        private void PanelCardsStartedBtnNext_Click(object sender, EventArgs e)
        {
            _log.Write(Log.LogLevel.Info, $"Skipping current game");
            PanelCardsStartedBtnNext.Enabled = false;
            StartNextCard();
        }

        private void PanelIdleStartedBtnStop_Click(object sender, EventArgs e)
        {
            StopApps();
        }

        private void PanelCardsStartedBtnStopIdle_Click(object sender, EventArgs e)
        {
            StopApps();
        }

        private void PanelIdleLblClear_Click(object sender, EventArgs e)
        {
            _appList.AddRange(_appListSelected);
            _appListSelected.Clear();
            RefreshGameList();
        }

        private void PanelStartBtnIdle_Click(object sender, EventArgs e)
        {
            switch (_activeSession)
            {
                case Session.Cards:
                    var diag = MsgBox.Show("You're already farming Trading Cards.\nDo you wish to stop that and idle other apps?",
                    "Already active", MsgBox.Buttons.YesNo, MsgBox.MsgIcon.Question);
                    if (diag == DialogResult.Yes)
                    {
                        StopApps();
                        ShowWindow(WindowPanel.Idle);
                    }
                    break;

                case Session.Idle:
                    ShowWindow(WindowPanel.IdleStarted);
                    break;

                case Session.None:
                    ShowWindow(WindowPanel.Idle);
                    break;
            }
        }

        private void PanelStartBtnCards_Click(object sender, EventArgs e)
        {
            switch (_activeSession)
            {
                case Session.Cards:
                    ShowWindow(WindowPanel.CardsStarted);
                    break;

                case Session.Idle:
                    var diag = MsgBox.Show("You're already idling other apps.\nDo you wish to stop that and start farming cards?",
                    "Already active", MsgBox.Buttons.YesNo, MsgBox.MsgIcon.Question);
                    if (diag == DialogResult.Yes)
                    {
                        StopApps();
                        goto case Session.None;
                    }
                    break;

                case Session.None:
                    if (_settings.Settings.WebSession.IsLoggedIn())
                    {
                        _steamWeb = new SteamWeb(_settings.Settings.WebSession);
                        ShowWindow(WindowPanel.Loading);
                        StartCardsFarming();
                    }
                    else
                    {
                        ShowWindow(WindowPanel.Cards);
                    }
                    break;
            }
        }

        private void PanelUserPicGoBack_Click(object sender, EventArgs e)
        {
            if (_canGoBack)
            {
                if (_activeWindow == WindowPanel.Start)
                {
                    switch (_activeSession)
                    {
                        case Session.Cards:
                            ShowWindow(WindowPanel.CardsStarted);
                            break;

                        case Session.Idle:
                        case Session.CardsBatch:
                            ShowWindow(WindowPanel.IdleStarted);
                            break;
                    }
                }
                else
                {
                    ShowWindow(WindowPanel.Start);
                }
            }
        }

        private void PanelidleBtnIdle_Click(object sender, EventArgs e)
        {
            if (_appListSelected.Count > 0)
            {
                if (_activeSession == Session.None)
                {
                    _appListActive = _appListSelected.ToList();
                    StartApps(Session.Idle);
                }
            }
            else
            {
                MsgBox.Show("You didn't select any games.", "Start Idle", MsgBox.Buttons.OK, MsgBox.MsgIcon.Info);
            }
        }

        private async void PanelCardsBtnLogin_Click(object sender, EventArgs e)
        {
            var browser = new BrowserForm();
            if (browser.ShowDialog() == DialogResult.OK)
            {
                if (browser.Session.IsLoggedIn())
                {
                    ShowWindow(WindowPanel.Loading);
                    if (_settings.Settings.SaveLoginCookies)
                        _settings.AddBrowserSessionInfo(browser.Session);

                    _steamWeb = new SteamWeb(_settings.Settings.WebSession);
                    if (_settings.Settings.JoinSteamGroup)
                    {
                        string joinGroupUrl = $"{Const.STEAM_GROUP_URL}?sessionID={browser.Session.SessionId}&action=join";
                        string resp = await _steamWeb.Request(joinGroupUrl);
                    }

                    StartCardsFarming();
                    return;
                }
            }

            ShowWindow(WindowPanel.Start);
        }

        private void PanelStartBtnExit_Click(object sender, EventArgs e)
        {
            ExitApplication();
        }

        private void PanelStartBtnSettings_Click(object sender, EventArgs e)
        {
            _settings.ShowDialog();
        }

        private void PanelStartBtnDonate_Click(object sender, EventArgs e)
        {
            _donation.ShowDialog();
        }

        private void PanelTosBtnAccept_Click(object sender, EventArgs e)
        {
            _settings.Settings.VACWarningDisplayed = true;
            ShowWindow(WindowPanel.Loading);
            InitializeApp();
        }

        private void PanelTosBtnDecline_Click(object sender, EventArgs e)
        {
            ExitApplication();
        }

        private void PanelStartPicGithub_Click(object sender, EventArgs e)
        {
            Process.Start(Const.GITHUB_PROFILE_URL);
        }

        private void AppNotifyIcon_Click(object sender, EventArgs e)
        {
            Show();
        }



        private void ToolTip_Draw(object sender, DrawToolTipEventArgs e)
        {
            e.DrawBackground();
            e.DrawText();
        }

        private void BgwSteamCallback_DoWork(object sender, DoWorkEventArgs e)
        {
            int callbackErrors = 0;
            var callbackMsg = new CallbackMsg_t();
            while (!BgwSteamCallback.CancellationPending)
            {
                try
                {
                    while (Steamworks.GetCallback(_pipe, ref callbackMsg))
                    {
                        switch (callbackMsg.m_iCallback)
                        {
                            case FriendChatMsg_t.k_iCallback:
                                var msg = (FriendChatMsg_t)Marshal.PtrToStructure(callbackMsg.m_pubParam, typeof(FriendChatMsg_t));
                                if ((EChatEntryType)msg.m_eChatEntryType == EChatEntryType.k_EChatEntryTypeChatMsg)
                                {
                                    var data = new Byte[4096];
                                    EChatEntryType type = EChatEntryType.k_EChatEntryTypeChatMsg;
                                    var length = _steamFriends002.GetChatMessage(msg.m_ulFriendID, (int)msg.m_iChatID, data, ref type);

                                    string message = Encoding.UTF8.GetString(data, 0, length).Replace("\0", "");
                                    string senderName = _steamFriends002.GetFriendPersonaName(msg.m_ulSenderID);
                                    OnFriendChatMsg(message, senderName, msg.m_ulSenderID, msg.m_ulFriendID);
                                }
                                break;

                            case PersonaStateChange_t.k_iCallback:
                                var persona = (PersonaStateChange_t)Marshal.PtrToStructure(callbackMsg.m_pubParam, typeof(PersonaStateChange_t));
                                if (persona.m_ulSteamID == _clientUser.GetSteamID())
                                    onPersonaChange(persona.m_nChangeFlags);
                                break;

                            case LobbyInvite_t.k_iCallback:
                                var invite = (LobbyInvite_t)Marshal.PtrToStructure(callbackMsg.m_pubParam, typeof(LobbyInvite_t));
                                OnLobbyInvite(invite.m_ulSteamIDUser, invite.m_ulGameID);
                                break;

                            case AccountInformationUpdated_t.k_iCallback:
                                SetUserInfo();
                                break;

                            case UpdateItemAnnouncement_t.k_iCallback:
                                OnNewItem((UpdateItemAnnouncement_t)Marshal.PtrToStructure(callbackMsg.m_pubParam, typeof(UpdateItemAnnouncement_t)));
                                break;
                        }

                        if (!Steamworks.FreeLastCallback(_pipe))
                            callbackErrors = 0;
                    }
                }
                catch (Exception ex)
                {
                    _log.Write(Log.LogLevel.Error, $"Exception occured while handling Steam callback. {ex.Message}");

                    if (++callbackErrors > 5)
                        break;
                }
                finally
                {
                    Thread.Sleep(100);
                }
            }
        }

        private void onPersonaChange(EPersonaChange change)
        {
            if (change == EPersonaChange.k_EPersonaChangeStatus && _steamFriends002.GetPersonaState() != EPersonaState.k_EPersonaStateOnline)
            {
                if (_settings.Settings.ForceOnlineStatus)
                {
                    _steamFriends002.SetPersonaState(EPersonaState.k_EPersonaStateOnline);
                }
            }
        }

        private void BgwSteamCallback_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            if (!_appExiting)
            {
                _log.Write(Log.LogLevel.Error, "Too many errors occured in callback thread.");
                MsgBox.Show("Steam callbacks broke. Is Steam client running properly? Restart SingleBoostr in order for things to work properly. Please report this error.", 
                    "Error", MsgBox.Buttons.Fuck, MsgBox.MsgIcon.Error);
            }
        }

        private async void TmrChangeBackground_Tick(object sender, EventArgs e)
        {
            TmrChangeBackground.Stop();

            var firstApp = _appListActive.FirstOrDefault();
            if (firstApp != null)
            {
                Bitmap bg = await GetAppBackground(firstApp.appid);
                if (bg != null)
                {
                    BackgroundImage = bg;
                }
            }
        }

        private void TmrCheckCardProgress_Tick(object sender, EventArgs e)
        {
            _log.Write(Log.LogLevel.Warn, $"Been an hour since our last drop. Checking card progress to make sure we're not stuck.");
            CheckCurrentBadge();
        }

        private void TmrCheckProcess_Tick(object sender, EventArgs e)
        {
            if (_activeSession != Session.Idle) return;
            var stopped = _appListActive.Where(a => a.process == null || a.process.HasExited).ToList();
            if (stopped.Count == 0) return;
            var details = stopped.Select(a => a.GetIdAndName() + " — " + HelperExit(a)).ToArray();
            foreach (var app in stopped) DropHelper(app);
            if (_appListActive.Count == 0) StopApps();
            else DisplayConnections();
            MessageBox.Show(string.Join(Environment.NewLine, details), "Steam connections ended");
        }

        private string HelperExit(App app)
        {
            if (app.process == null) return "Missing helper process";
            try
            {
                string reason = app.process.StandardOutput.ReadToEnd().Trim();
                return reason.Length > 0 ? reason : "Helper exited with code " + app.process.ExitCode;
            }
            catch { return "Unable to read helper exit code"; }
        }

        private DateTime nextTotals;
        private bool checking;
        private Dictionary<uint,int> totals = new Dictionary<uint,int>();
        private async void UpdateTotals()
        {
            if (checking || DateTime.UtcNow < nextTotals || _startingHelpers || _activeSession != Session.Idle) return;
            int version = runVersion;
            checking = true;
            nextTotals = DateTime.UtcNow.AddMinutes(1);
            try {
                var fresh = await SteamLibrary.Minutes(_loadedAccount);
                if (version == runVersion) totals = fresh;
            } catch { if (version == runVersion) totals.Clear(); }
            finally { checking = false; }
        }
        internal static string TimerRow(string title, int seconds, int? minutes)
        {
            return TimeSpan.FromSeconds(Math.Max(0,seconds)).ToString(@"d\.hh\:mm\:ss") + " | " + title + " | Steam: " +
                (minutes.HasValue ? minutes.Value + " min" : "unavailable");
        }
        private void DisplayConnections()
        {
            PanelIdleStartedListGames.Items.Clear();
            PanelIdleStartedListGames.HorizontalScrollbar = true;
            foreach (var a in _appListActive) {
                int m;
                try {
                    var age = (int)(DateTime.UtcNow - a.process.StartTime.ToUniversalTime()).TotalSeconds;
                    PanelIdleStartedListGames.Items.Add(TimerRow(a.name,age,totals.TryGetValue(a.appid,out m) ? (int?)m : null));
                } catch { PanelIdleStartedListGames.Items.Add("Checking " + a.name); }
            }
        }

        private void DropHelper(App app)
        {
            _appListActive.Remove(app);
            if (app.process != null)
            {
                try { if (!app.process.HasExited) { app.process.Kill(); app.process.WaitForExit(2000); } } catch { }
                app.process.Dispose();
                app.process = null;
            }
            string dir;
            if (_helperDirectories.TryGetValue(app.appid, out dir))
            {
                try { Directory.Delete(dir, true); } catch { }
                _helperDirectories.Remove(app.appid);
            }
        }

        private int runVersion;

        private void ScheduleRestart()
        {
            TmrRestartApp.Stop();
            if (_appExiting || _activeSession != Session.Idle || !_settings.Settings.RestartGames) return;
            TmrRestartApp.Interval = checked(60000 * _settings.Settings.RestartGamesTime);
            TmrRestartApp.Start();
        }

        internal bool TestRestartTimer()
        {
            if (_activeSession != Session.None || _appListActive.Count != 0 || !StartupCompleted) return false;
            ShowWindow(WindowPanel.Idle);
            if (!TimerRow("Game",61,50).Contains("00:01:01 | Game | Steam: 50 min")) return false;
            _activeSession = Session.Idle;
            ScheduleRestart();
            bool ok = TmrRestartApp.Enabled && TmrRestartApp.Interval == 300000 &&
                !_settings.Settings.RestartGamesAtRandom;
            StopApps();
            return ok && !TmrRestartApp.Enabled && _activeSession == Session.None;
        }

        private void TmrRestartApp_Tick(object sender, EventArgs e)
        {
            TmrRestartApp.Stop();
            if (_appExiting || _activeSession != Session.Idle || !_settings.Settings.RestartGames) return;
            if (_startingHelpers) { ScheduleRestart(); return; }
            if (_appListActive.Count == 0) { StopApps(); return; }
            StartApps(Session.Idle, true);
        }
        private void TmrIdleTime_Tick(object sender, EventArgs e)
        {
            if (_activeSession == Session.Idle && !_startingHelpers) {
                UpdateTotals();
                int top = PanelIdleStartedListGames.TopIndex;
                PanelIdleStartedListGames.BeginUpdate();
                try { DisplayConnections(); if (top >= 0 && top < PanelIdleStartedListGames.Items.Count) PanelIdleStartedListGames.TopIndex = top; }
                finally { PanelIdleStartedListGames.EndUpdate(); }
            }
            var elapsedDate = DateTime.Now.Subtract(_idleTimeStarted);
            PanelIdleStartedLblIdleTime.Text = $"You've been idling for {string.Format("{0:D2}:{1:D2}:{2:D2}:{3:D2}", elapsedDate.Days, elapsedDate.Hours, elapsedDate.Minutes, elapsedDate.Seconds)}";
        }

        private async void TmrCardBatchCheck_Tick(object sender, EventArgs e)
        {
            _appListBadges = await LoadBadges();
            if (_appListBadges == null)
            {
                ShowWindow(WindowPanel.Cards);
                StopApps();

                MsgBox.Show("Unable to read Steam badges. Re-authenticate by logging into Steam again.",
                    "Error", MsgBox.Buttons.OK, MsgBox.MsgIcon.Error);
            }
            else
            {
                StartNextCard();
            }
        }

        private void PanelIdleListGames_SelectedIndexChanged(object sender, EventArgs e)
        {
            var item = PanelIdleListGames.SelectedItem;
            if (item == null)
                return;

            var game = _appList.FirstOrDefault(o => o.GetIdAndName() == (string)item);
            if (game == null)
                return;

            _appListSelected.Add(game);
            _appList.Remove(game);
            RefreshGameList();
        }

        private void PanelIdleListGamesSelected_SelectedIndexChanged(object sender, EventArgs e)
        {
            var item = PanelIdleListGamesSelected.SelectedItem;
            if (item == null)
                return;

            var game = _appListSelected.FirstOrDefault(o => o.GetIdAndName() == (string)item);
            if (game == null)
                return;

            _appListSelected.Remove(game);
            _appList.Add(game);
            RefreshGameList();
        }

        private void PanelIdleTxtSearch_TextChanged(object sender, EventArgs e)
        {
            RefreshGameList();
        }



        private void PanelTosLblText_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelUser_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelCards_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelCardsStarted_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelIdle_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelStart_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelIdleStarted_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelLoading_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }

        private void PanelTos_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, Const.WM_NCLBUTTONDOWN, Const.HT_CAPTION, 0);
            }
        }



        private void MessageText_MouseLeave(object sender, EventArgs e)
        {
            Label lbl = (Label)sender;
            lbl.ForeColor = Const.LABEL_NORMAL;
            lbl.Cursor = Cursors.Default;
        }

        private void MessageText_MouseEnter(object sender, EventArgs e)
        {
            Label lbl = (Label)sender;
            lbl.ForeColor = Const.LABEL_HOVER;
            lbl.Cursor = Cursors.Hand;
        }

        private void CloseText_MouseLeave(object sender, EventArgs e)
        {
            Label lbl = (Label)sender;
            lbl.ForeColor = Const.LABEL_NORMAL;
        }

        private void CloseText_MouseEnter(object sender, EventArgs e)
        {
            Label lbl = (Label)sender;
            lbl.ForeColor = Const.LABEL_HOVER;
        }

        private void PanelIdleStartedBtnHide_MouseEnter(object sender, EventArgs e)
        {
            PanelIdleStartedBtnHide.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelIdleStartedBtnHide_MouseLeave(object sender, EventArgs e)
        {
            PanelIdleStartedBtnHide.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelCardsStartedBtnHide_MouseEnter(object sender, EventArgs e)
        {
            PanelCardsStartedBtnHide.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelCardsStartedBtnHide_MouseLeave(object sender, EventArgs e)
        {
            PanelCardsStartedBtnHide.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelCardsStartedBtnNext_MouseEnter(object sender, EventArgs e)
        {
            PanelCardsStartedBtnNext.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelCardsStartedBtnNext_MouseLeave(object sender, EventArgs e)
        {
            PanelCardsStartedBtnNext.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelTosBtnAccept_MouseEnter(object sender, EventArgs e)
        {
            PanelTosBtnAccept.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelTosBtnAccept_MouseLeave(object sender, EventArgs e)
        {
            PanelTosBtnAccept.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelTosBtnDecline_MouseEnter(object sender, EventArgs e)
        {
            PanelTosBtnDecline.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelTosBtnDecline_MouseLeave(object sender, EventArgs e)
        {
            PanelTosBtnDecline.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelStartBtnIdle_MouseEnter(object sender, EventArgs e)
        {
            PanelStartBtnIdle.BackgroundImage = Properties.Resources.Idle_Selected;
        }

        private void PanelStartBtnIdle_MouseLeave(object sender, EventArgs e)
        {
            PanelStartBtnIdle.BackgroundImage = Properties.Resources.Idle;
        }

        private void PanelStartBtnCards_MouseEnter(object sender, EventArgs e)
        {
            PanelStartBtnCards.BackgroundImage = Properties.Resources.Cards_Selected;
        }

        private void PanelStartBtnCards_MouseLeave(object sender, EventArgs e)
        {
            PanelStartBtnCards.BackgroundImage = Properties.Resources.Cards;
        }

        private void PanelUserPicGoBack_MouseEnter(object sender, EventArgs e)
        {
            if (_canGoBack)
            {
                if (_activeSession != Session.None && _activeWindow == WindowPanel.Start)
                {
                    PanelUserPicGoBack.BackgroundImage = Properties.Resources.Active_Selected;
                }
                else
                {
                    PanelUserPicGoBack.BackgroundImage = Properties.Resources.Back_Selected;
                }
            }
        }

        private void PanelUserPicGoBack_MouseLeave(object sender, EventArgs e)
        {
            if (_canGoBack)
            {
                if (_activeSession != Session.None && _activeWindow == WindowPanel.Start)
                {
                    PanelUserPicGoBack.BackgroundImage = Properties.Resources.Active;
                }
                else
                {
                    PanelUserPicGoBack.BackgroundImage = Properties.Resources.Back;
                }
            }
        }

        private void PanelStartBtnSettings_MouseEnter(object sender, EventArgs e)
        {
            PanelStartBtnSettings.BackgroundImage = Properties.Resources.Settings_Selected;
        }

        private void PanelStartBtnSettings_MouseLeave(object sender, EventArgs e)
        {
            PanelStartBtnSettings.BackgroundImage = Properties.Resources.Settings;
        }

        private void PanelStartBtnDonate_MouseEnter(object sender, EventArgs e)
        {
            PanelStartBtnDonate.BackgroundImage = Properties.Resources.Donate_Selected;
        }

        private void PanelStartBtnDonate_MouseLeave(object sender, EventArgs e)
        {
            PanelStartBtnDonate.BackgroundImage = Properties.Resources.Donate;
        }

        private void PanelStartBtnExit_MouseEnter(object sender, EventArgs e)
        {
            PanelStartBtnExit.BackgroundImage = Properties.Resources.Exit_Selected;
        }

        private void PanelStartBtnExit_MouseLeave(object sender, EventArgs e)
        {
            PanelStartBtnExit.BackgroundImage = Properties.Resources.Exit;
        }

        private void PanelCardsStartedBtnStopIdle_MouseEnter(object sender, EventArgs e)
        {
            PanelCardsStartedBtnStopIdle.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelCardsStartedBtnStopIdle_MouseLeave(object sender, EventArgs e)
        {
            PanelCardsStartedBtnStopIdle.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelCardsBtnLogin_MouseEnter(object sender, EventArgs e)
        {
            PanelCardsBtnLogin.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelCardsBtnLogin_MouseLeave(object sender, EventArgs e)
        {
            PanelCardsBtnLogin.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelidleBtnIdle_MouseEnter(object sender, EventArgs e)
        {
            PanelIdleBtnIdle.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelidleBtnIdle_MouseLeave(object sender, EventArgs e)
        {
            PanelIdleBtnIdle.BackgroundImage = Properties.Resources.Button;
        }

        private void PanelidleLblClear_MouseEnter(object sender, EventArgs e)
        {
            PanelIdleLblClear.ForeColor = Const.LABEL_HOVER;
        }

        private void PanelidleLblClear_MouseLeave(object sender, EventArgs e)
        {
            PanelIdleLblClear.ForeColor = Const.LABEL_NORMAL;
        }

        private void PanelIdleStartedBtnStop_MouseEnter(object sender, EventArgs e)
        {
            PanelIdleStartedBtnStop.BackgroundImage = Properties.Resources.Button_Selected;
        }

        private void PanelIdleStartedBtnStop_MouseLeave(object sender, EventArgs e)
        {
            PanelIdleStartedBtnStop.BackgroundImage = Properties.Resources.Button;
        }



        private void ShowChatBubble(string title, string text, string url = "")
        {
            int tag = PanelStartChatPanel.Controls.Count + 1;

            Panel container = new Panel();
            container.Size = new Size(310, 58);
            container.BackgroundImage = Properties.Resources.Chat;
            container.Tag = tag;

            Panel textWrapper = new Panel();
            textWrapper.Dock = DockStyle.Fill;
            textWrapper.Padding = new Padding(2, 0, 0, 0);

            Panel buttonWrapper = new Panel();
            buttonWrapper.Size = new Size(20, 58);
            buttonWrapper.Dock = DockStyle.Right;

            Label closeText = new Label();
            closeText.Text = "x";
            closeText.Dock = DockStyle.Top;
            closeText.Cursor = Cursors.Hand;
            closeText.ForeColor = Color.Gray;
            closeText.Click += CloseText_Click;
            closeText.MouseEnter += CloseText_MouseEnter;
            closeText.MouseLeave += CloseText_MouseLeave;

            Label messageText = new Label();
            messageText.Text = Utils.Truncate(text, 105);
            messageText.AutoSize = false;
            messageText.Dock = DockStyle.Fill;
            messageText.ForeColor = Color.Gray;
            messageText.Font = new Font("Segoe UI", 8, FontStyle.Regular);
            messageText.Padding = new Padding(1, 0, 0, 0);
            if (!string.IsNullOrEmpty(url))
            {
                Uri uriResult;
                if (Uri.TryCreate(url, UriKind.Absolute, out uriResult))
                {
                    messageText.MouseEnter += MessageText_MouseEnter;
                    messageText.MouseLeave += MessageText_MouseLeave;
                    messageText.Click += (sender, EventArgs) => { MessageText_Click(sender, EventArgs, url); };
                    ToolTip.SetToolTip(messageText, url);
                }
            }

            Label titleText = new Label();
            titleText.Text = title;
            titleText.Dock = DockStyle.Top;
            titleText.Height = 20;
            titleText.ForeColor = Color.Gray;
            titleText.Font = new Font("Segoe UI", 10, FontStyle.Regular);

            buttonWrapper.Controls.Add(closeText);
            textWrapper.Controls.Add(messageText);
            textWrapper.Controls.Add(titleText);
            container.Controls.Add(textWrapper);
            container.Controls.Add(buttonWrapper);

            Invoke(new Action(() =>
            {
                PanelStartChatPanel.Controls.Add(container);

                if (PanelStartChatPanel.Controls.Count > 4)
                    PanelStartChatPanel.Controls.RemoveAt(0);
            }));
        }

        private async void StartApps(Session session, bool restarting = false)
        {
            if (_startingHelpers || _appListActive.Count == 0) return;
            if (session != Session.Idle) return;
            if (!SteamLibrary.DetectAccount() || SteamLibrary.AccountId != _loadedAccount)
            {
                if (restarting) StopApps();
                MessageBox.Show("The active Steam account changed. Refresh the library first.", "SingleBoostr");
                return;
            }
            if (_appListActive.Count > 32)
            {
                MessageBox.Show("Select no more than " + 32 + " games.", "SingleBoostr");
                return;
            }
            _startingHelpers = true;
            int version = ++runVersion;
            try
            {
                var batch = _appListActive.ToList();
                if (restarting)
                {
                    TmrCheckProcess.Stop();
                    if (_settings.Settings.RestartGamesAtRandom)
                        batch = new List<App> { batch[Utils.GetRandom().Next(batch.Count)] };
                    foreach (var previous in batch) DropHelper(previous);
                    DisplayConnections();
                    PanelIdleStartedListGames.Items.Add("Restarting " + batch.Count + " games...");
                    await Task.Delay(2000);
                    if (_appExiting || version != runVersion) return;
                    if (!SteamLibrary.DetectAccount() || SteamLibrary.AccountId != _loadedAccount)
                        throw new InvalidOperationException("Steam account changed during restart.");
                    _appListActive.AddRange(batch);
                }
                else ShowWindow(WindowPanel.Loading);
                var failures = new List<string>();
                foreach (var app in batch)
                {
                    try
                    {
                        if (!restarting) ShowLoadingText("Connecting " + app.name);
                        string folder = Path.Combine(Path.GetTempPath(), "SingleBoostr-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(folder);
                        _helperDirectories[app.appid] = folder;
                        string name = Const.GAME_EXE;
                        string executable = Path.Combine(folder, name);
                        File.Copy(Path.Combine(Application.StartupPath, name), executable);
                        File.Copy(Path.Combine(Application.StartupPath, "steam_api64.dll"), Path.Combine(folder, "steam_api64.dll"));
                        app.process = new Process { StartInfo = new ProcessStartInfo
                        {
                            FileName = executable, WorkingDirectory = folder,
                            Arguments = app.appid + " " + Process.GetCurrentProcess().Id + " " + _loadedAccount,
                            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
                        } };
                        if (!app.process.Start()) throw new InvalidOperationException("Unable to launch game helper.");
                        var line = app.process.StandardOutput.ReadLineAsync();
                        if (await Task.WhenAny(line, Task.Delay(15000)) != line)
                            throw new InvalidOperationException("Steam connection timed out for " + app.name);
                        if (_appExiting || version != runVersion) return;
                        string reply = await line;
                        if (app.process.HasExited && (reply == "READY" || reply == null)) reply = HelperExit(app);
                        if (reply != "READY")
                            throw new InvalidOperationException(app.name + ": " + (reply ?? "Steam helper exited without confirming a connection."));
                        if (_appExiting) return;
                    }
                    catch (Exception problem)
                    {
                        if (_appExiting || version != runVersion) return;
                        failures.Add(app.GetIdAndName() + " — " + problem.Message);
                        DropHelper(app);
                    }
                }
                if (_appListActive.Count == 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
                if (!restarting) _idleTimeStarted = DateTime.Now;
                _activeSession = session;
                DisplayConnections();
                ShowWindow(WindowPanel.IdleStarted);
                TmrIdleTime.Interval = 1000;
                TmrIdleTime.Start();
                TmrCheckProcess.Start();
                ScheduleRestart();
                if (failures.Count > 0) MessageBox.Show(string.Join(Environment.NewLine, failures), "Skipped games — other connections remain open");
            }
            catch (Exception ex)
            {
                StopApps();
                if (!_appExiting)
                {
                    ShowWindow(WindowPanel.Idle);
                    MessageBox.Show(ex.Message, "Steam connection not confirmed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally { _startingHelpers = false; }
        }

        private void StopApps(bool killSession = true)
        {
            ++runVersion;
            totals.Clear(); nextTotals = DateTime.MinValue;
            TmrCheckCardProgress.Stop();
            TmrCardBatchCheck.Stop();
            TmrCheckProcess.Stop();
            TmrRestartApp.Stop();
            TmrIdleTime.Stop();
            foreach (var app in _appListActive.ToList()) DropHelper(app);
            PanelIdleStartedLblIdleTime.Text = "You've been idling for 00:00:00:00";
            PanelIdleStartedListGames.Items.Clear();
            _appListActive.Clear();
            if (killSession)
            {
                _activeSession = Session.None;
                if (!_appExiting) ShowWindow(WindowPanel.Start);
            }
        }
        private async void StartCardsFarming()
        {
            _appListBadges = await LoadBadges();
            if (_appListBadges == null)
            {
                MsgBox.Show("Unable to read Steam badges. Re-authenticate by logging into Steam again.",
                    "Error", MsgBox.Buttons.OK, MsgBox.MsgIcon.Error);
                ShowWindow(WindowPanel.Cards);
                StopApps();
            }
            else
            {
                _log.Write(Log.LogLevel.Info, $"Loaded {_appListBadges.Count} apps with badges.");
                if (_appListBadges.Count == 0)
                {
                    DoneCardFarming();
                }
                else
                {
                    if (_settings.Settings.IdleCardsWithMostValue)
                    {
                        _appListBadges = _appListBadges.OrderByDescending(o => o.card.price).ToList();
                        _log.Write(Log.LogLevel.Info, $"Sorted badge list by price gathered from Enhanced Steam.");
                    }

                    StartNextCard();
                }
            }
        }

        private void DoneCardFarming()
        {
            using (var cnd = new SoundPlayer(Properties.Resources.storms))
                cnd.Play();

            _log.Write(Log.LogLevel.Info, "User has no cards left to idle.");
            ShowChatBubble("No cards left", "You've got no cards left to idle!");
            ShowWindow(WindowPanel.Start);
            StopApps();
        }

        private async void CheckCurrentBadge()
        {
            if (_appCurrentBadge == null)
            {
                _log.Write(Log.LogLevel.Warn, $"Current account is for some reason null. Can't check current badge.");
                return;
            }

            if (await UpdateCurrentCard())
            {
                if (_appCurrentBadge.card.cardsremaining == 0)
                {
                    _log.Write(Log.LogLevel.Info, $"No cards remaining for this badge, so stop app and pick next card.");
                    _appListBadges.Remove(_appCurrentBadge);
                    StartNextCard();
                }
                else
                {
                    _log.Write(Log.LogLevel.Info, $"Cards left for current card: {_appCurrentBadge.card.cardsremaining}");
                    PanelCardsStartedLblCardsLeft.Text = $"{_appCurrentBadge.card.cardsremaining} Cards left for game | {_appListBadges.Count} in total";
                }
            }
            else
            {
                _log.Write(Log.LogLevel.Info, $"Could not get updated card info.");
            }
        }

        private async void StartNextCard()
        {
            if (_appCurrentBadge != null)
            {
                _log.Write(Log.LogLevel.Info, $"Removed current badge from list since we're starting a new one.");
                _appListBadges.Remove(_appCurrentBadge);
            }

            _log.Write(Log.LogLevel.Info, $"Starting next card.");
            StopApps(false);
            App app;
            
            if (_settings.Settings.OnlyIdleGamesWithCertainMinutes)
            {
                int minimumMinutes = _settings.Settings.NumOnlyIdleGamesWithCertainMinutes;
                app = _appListBadges.FirstOrDefault(o => o.card.minutesplayed >= minimumMinutes);

                if (app == null)
                {
                    _log.Write(Log.LogLevel.Info, $"We don't have any apps matching required play time. Starting batch idle.");
                    _appListActive = _appListBadges.Take(_settings.Settings.NumGamesIdleWhenNoCards).ToList();
                    StartApps(Session.CardsBatch);
                    return;
                }
            }
            else
            {
                app = _appListBadges.FirstOrDefault();
            }

            if (app != null)
            {
                _log.Write(Log.LogLevel.Info, $"We have an app to idle.");
                _appCurrentBadge = app;

                var imageBytes = await _steamWeb.RequestData($"http://cdn.akamai.steamstatic.com/steam/apps/{app.appid}/header.jpg");
                if (imageBytes != null)
                {
                    PanelCardsStartedPicGame.Image = Utils.BytesToImage(imageBytes);
                    PanelCardsStartedLblOptions.Parent = PanelCardsStartedPicGame;
                    PanelCardsStartedLblOptions.Location = new Point(4, 4);
                }

                PanelCardsStartedLblCurrentGame.Text = app.name;
                PanelCardsStartedLblCardsLeft.Text = $"{_appCurrentBadge.card.cardsremaining} Cards left for game | {_appListBadges.Count} in total";

                _log.Write(Log.LogLevel.Info, $"Started card {app.name} with {app.card.cardsremaining} cards remaining to drop");
                _appListActive.Add(app);
                StartApps(Session.Cards);
            }
            else
            {
                DoneCardFarming();
            }

            PanelCardsStartedBtnNext.Enabled = true;
        }

        private async Task<bool> UpdateCurrentCard()
        {
            try
            {
                string response = await _steamWeb.Request($"http://steamcommunity.com/profiles/{_steamUser016.GetSteamID().ConvertToUint64()}/gamecards/{_appCurrentBadge.appid}");
                if (string.IsNullOrWhiteSpace(response))
                {
                    _log.Write(Log.LogLevel.Info, $"Card info response was empty.");
                    return false;
                }

                var document = new HtmlAgilityPack.HtmlDocument();
                document.LoadHtml(response);

                var cardNode = document.DocumentNode.SelectSingleNode(".//span[@class=\"progress_info_bold\"]");
                if (cardNode != null && !string.IsNullOrWhiteSpace(cardNode.InnerText))
                {
                    string cards = Regex.Match(cardNode.InnerText, @"[0-9]+").Value;

                    int cardsremaining;
                    if (int.TryParse(cards, out cardsremaining))
                    {
                        _appCurrentBadge.card.cardsremaining = cardsremaining;
                    }
                    else
                    {
                        _appCurrentBadge.card.cardsremaining = 0;
                    }

                    _log.Write(Log.LogLevel.Info, $"Updated card info. {cardsremaining} card(s) left to drop.");
                    return true;
                }
                else
                {
                    _log.Write(Log.LogLevel.Info, $"Could not parse the amount of cards left when updating the card.");
                    File.WriteAllText("Error\\UpdateCurrentCard.html", response);
                }
            }
            catch (Exception ex)
            {
                _log.Write(Log.LogLevel.Error, $"Error updating current card. {ex.Message}");
            }

            return false;
        }

        private async Task<List<App>> LoadBadges()
        {
            _log.Write(Log.LogLevel.Info, $"Loading badges");
            string profileUrl = $"http://steamcommunity.com/profiles/{_steamUser016.GetSteamID().ConvertToUint64()}";
            var document = new HtmlAgilityPack.HtmlDocument();
            var appList = new List<App>();
            int pages = 0;

            try
            {
                /*Get the first page of badges and process the information on that page
                 which we will use to see how many more pages there are to scrape*/
                string pageUrl = $"{profileUrl}/badges/?p=1";
                string response = await _steamWeb.Request(pageUrl);

                if (!string.IsNullOrWhiteSpace(response))
                {
                    document.LoadHtml(response);
                    appList.AddRange(ProcessBadgesOnPage(document));
                    _log.Write(Log.LogLevel.Info, $"Processed {appList.Count} badges from page 1.");

                    var pageNodes = document.DocumentNode.SelectNodes("//a[@class=\"pagelink\"]");
                    if (pageNodes != null)
                        pages = pageNodes.Select(o => o.Attributes["href"].Value).Distinct().Count() + 1;

                    /*Scrape the rest of the pages and add result to our app list*/
                    for (int i = 2; i <= pages; i++)
                    {
                        pageUrl = $"{profileUrl}/badges/?p={i}";
                        response = await _steamWeb.Request(pageUrl);

                        if (string.IsNullOrWhiteSpace(response))
                            continue;

                        document.LoadHtml(response);

                        var tempList = ProcessBadgesOnPage(document);
                        _log.Write(Log.LogLevel.Info, $"Processed {tempList.Count} badges from page {i}.");
                        appList.AddRange(tempList);
                    }

                    if (appList.Count() > 0)
                    {
                        /*We'll use Enhanced Steam api to get the prices of each card here.
                         Hihihihihihihihihihihihi don't hate me cuz i am just a silly anime girl*/
                        string appids = string.Join(",", appList.Select(o => o.appid));
                        string priceUrl = $"{Const.CARD_PRICE_URL}{appids}";
                        response = await _steamWeb.Request(priceUrl);

                        if (!string.IsNullOrWhiteSpace(response))
                        {
                            /* Example response from Enhanced Steam
                            {
                                "avg_values": {
                                    "3830": 0.04,
                                    "4000": 0.08,
                                    "70000": 0.05,
                                    "92100": 0.07
                                }
                            }*/
                            
                            dynamic dyn = JObject.Parse(response);
                            foreach (var card in dyn.avg_values)
                            {
                                string s_appid = card.Name, s_price = card.Value;
                                uint appid;
                                double price;
                                if (uint.TryParse(s_appid, out appid) && double.TryParse(s_price, out price))
                                {
                                    var app = appList.FirstOrDefault(o => o.appid == appid);
                                    if (app != null)
                                    {
                                        app.card.price = price;
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        _log.Write(Log.LogLevel.Warn, $"We did not load any badges. Something is wrong.");
                        File.WriteAllText("Error\\LoadBadges.html", response);
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Write(Log.LogLevel.Error, $"Unable to get Steam badges. Error: {ex}");
                MsgBox.Show("Error loading Steam badges. Steam could be down.", "Error", MsgBox.Buttons.Fuck, MsgBox.MsgIcon.Error);
            }
            
            return appList.Where(o => o.card.cardsremaining > 0 && !_settings.Settings.BlacklistedCardGames.Contains(o.appid)).ToList();
        }

        private List<App> ProcessBadgesOnPage(HtmlAgilityPack.HtmlDocument document)
        {
            var list = new List<App>();

            foreach (var badge in document.DocumentNode.SelectNodes("//div[@class=\"badge_row is_link\"]"))
            {
                var appIdNode = badge.SelectSingleNode(".//a[@class=\"badge_row_overlay\"]").Attributes["href"].Value;
                string appid = Regex.Match(appIdNode, @"gamecards/(\d+)/").Groups[1].Value;

                if (string.IsNullOrWhiteSpace(appid))
                    continue;

                var hoursNode = badge.SelectSingleNode(".//div[@class=\"badge_title_stats_playtime\"]");
                string hours = hoursNode == null ? string.Empty : Regex.Match(hoursNode.InnerText, @"[0-9\.,]+").Value;

                var cardNode = badge.SelectSingleNode(".//span[@class=\"progress_info_bold\"]");
                if (cardNode != null && !string.IsNullOrWhiteSpace(cardNode.InnerText))
                {
                    string cards = Regex.Match(cardNode.InnerText, @"[0-9]+").Value;
                    cards = string.IsNullOrWhiteSpace(cards) ? "0" : cards;

                    uint id;
                    if (uint.TryParse(appid, out id))
                    {
                        var game = _appList.FirstOrDefault(o => o.appid == id);
                        if (game != null)
                        {
                            var tc = new TradeCard();

                            double hoursplayed;
                            if (double.TryParse(hours, out hoursplayed))
                            {
                                var span = TimeSpan.FromHours(hoursplayed);
                                tc.minutesplayed = span.TotalMinutes;
                            }

                            int cardsremaining;
                            if (int.TryParse(cards, out cardsremaining))
                                tc.cardsremaining = cardsremaining;

                            game.card = tc;
                            list.Add(game);
                        }
                    }
                }
            }

            return list;
        }

        private async Task<Bitmap> GetAppBackground(uint appid)
        {
            var storeJson = await DownloadString($"{Const.STORE_JSON_URL}{appid}");
            string bgUrl = Store.GetAppScreenshotUrl(storeJson);
            if (!string.IsNullOrWhiteSpace(bgUrl))
            {
                var imageBytes = await DownloadData(bgUrl);
                if (imageBytes != null)
                {
                    Image img = Utils.BytesToImage(imageBytes);
                    return Utils.ChangeImageOpacity(Utils.FixedImageSize(img, Width, Height), 0.05f);
                }
            }

            return null;
        }

        private async Task<string> DownloadString(string url)
        {
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                wc.Headers.Add("user-agent", "Mozilla/5.0 (Windows NT 6.1; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/42.0.2311.135 Safari/537.36");
                return await wc.DownloadStringTaskAsync(url);
            }
        }

        private async Task<byte[]> DownloadData(string url)
        {
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                wc.Headers.Add("user-agent", "Mozilla/5.0 (Windows NT 6.1; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/42.0.2311.135 Safari/537.36");
                return await wc.DownloadDataTaskAsync(url);
            }
        }

        internal bool StartupCompleted;
        private bool _startingHelpers;
        private ulong _loadedAccount;
        private readonly Dictionary<uint,string> _helperDirectories = new Dictionary<uint,string>();
        private async void InitializeApp()
        {
            try {
                ShowWindow(WindowPanel.Start);
                await ReloadLibrary(!Program.Smoke);
                if (!_appExiting) StartupCompleted = true;
            } catch (Exception ex) { if (!_appExiting) { ShowWindow(WindowPanel.Start); Program.Fail(ex); } }
        }
        private bool IsDuplicateAlreadyRunning()
        {
            var duplicates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Assembly.GetEntryAssembly().Location))
                .OrderBy(o => o.StartTime).ToList();

            if (duplicates.Count > 1)
            {
                MsgBox.Show("SingleBoostr is already running.", "Duplicate", MsgBox.Buttons.Gotit, MsgBox.MsgIcon.Exclamation);
                return true;
            }

            return false;
        }

        private void ShowLoadingText(string text)
        {
            PanelLoadingText.Invoke((MethodInvoker)delegate {
                PanelLoadingText.Visible = true;
                PanelLoadingText.Text = text.ToUpper();
            });
        }

        private async Task ReloadLibrary(bool refresh)
        {
            var games = await SteamLibrary.Load(refresh);
            if (_appExiting) return;
            var selected = _loadedAccount == SteamLibrary.AccountId
                ? new HashSet<uint>(_appListSelected.Select(a => a.appid))
                : new HashSet<uint>();
            _loadedAccount = SteamLibrary.AccountId;
            _appListSelected = games.Where(a => selected.Contains(a.appid)).ToList();
            _appList = games.Where(a => !selected.Contains(a.appid)).ToList();
            SetUserInfo();
            RefreshGameList();
        }

        private async Task AddByAppId()
        {
            uint id;
            if (!uint.TryParse(PanelIdleTxtSearch.Text.Trim(), out id) || id == 0)
            {
                MessageBox.Show("Type the numeric AppID in the search box, then click Add AppID.", "SingleBoostr");
                return;
            }
            var existing = _appListSelected.Concat(_appList).FirstOrDefault(a => a.appid == id);
            if (existing != null)
            {
                _appList.Remove(existing);
                if (!_appListSelected.Contains(existing)) _appListSelected.Add(existing);
                PanelIdleTxtSearch.Clear();
                RefreshGameList();
                PanelIdleListGamesSelected.TopIndex = _appListSelected.IndexOf(existing);
                return;
            }
            try
            {
                var app = await SteamLibrary.Add(id);
                if (app == null) { MessageBox.Show("Sign into Steam and refresh first.", "SingleBoostr"); return; }
                _appListSelected.Add(app);
                PanelIdleTxtSearch.Clear();
                RefreshGameList();
                PanelIdleListGamesSelected.TopIndex = _appListSelected.Count - 1;
                SetUserInfo();
            }
            catch (Exception ex) { MessageBox.Show("Unable to save app: " + ex.Message, "SingleBoostr"); }
        }
        private void RefreshGameList()
        {
            _appList.Sort((app1, app2) => app1.CompareTo(app2));
            PanelIdleListGames.Items.Clear();
            PanelIdleListGamesSelected.Items.Clear();

            List<App> appList = new List<App>();
            string searchQuery = PanelIdleTxtSearch.Text.Trim().ToLower();
            if (string.IsNullOrWhiteSpace(searchQuery))
            {
                appList = _appList.ToList();
            }
            else
            {
                appList = _appList.ToList().Where(o => o.GetIdAndName().ToLower().Contains(searchQuery)).ToList();
            }
            
            PanelIdleListGames.Items.AddRange(appList.Select(o => o.GetIdAndName()).Cast<string>().ToArray());
            PanelIdleListGamesSelected.Items.AddRange(_appListSelected.ToList().Select(o => o.GetIdAndName()).Cast<string>().ToArray());

            PanelIdleLblClear.Visible = _appListSelected.Count > 0;
            PanelIdleLblSelectedGamesCount.Visible = _appListSelected.Count > 0;
            PanelIdleLblSelectedGamesCount.Text = $"Selected games: {_appListSelected.Count}";

            PanelIdleLblMatchingSearch.Visible = !string.IsNullOrWhiteSpace(searchQuery);
            PanelIdleLblMatchingSearch.Text = $"Apps matching search: {appList.Count}";

            if (_appListSelected.Count >= 32 && !_appCountWarningDisplayed)
            {
                _appCountWarningDisplayed = true;
                MsgBox.Show($"Steam only allows {32} games to be played at once. You can continue adding more games, "
                    + "but they won't track any hours.", "Max limit", MsgBox.Buttons.OK, MsgBox.MsgIcon.Info);
            }
        }

        private void SetUserInfo()
        {
            PanelUserLblName.Text = _loadedAccount == 0 ? "Open Steam and reload" : "Steam connected";
            PanelUserLblGames.Text = (_appList.Count + _appListSelected.Count) + " games";
        }
        private void ExitApplication()
        {
            if (_activeSession != Session.None)
            {
                var diag = MsgBox.Show($"You are currently idling {_activeSession}. Do you want to stop and quit?", "Active session",
                    MsgBox.Buttons.YesNo, MsgBox.MsgIcon.Info);

                if (diag == DialogResult.No)
                    return;
            }

            StopApps();
            Application.Exit();
        }

        private void CanGoBack(bool enable)
        {
            if (!enable && _activeSession != Session.None && _activeWindow == WindowPanel.Start)
            {
                _canGoBack = true;
                PanelUserPicGoBack.Size = new Size(48, 48);
                PanelUserPicGoBack.Cursor = Cursors.Hand;
                PanelUserPicGoBack.BackgroundImage = Properties.Resources.Active;
            }
            else
            {
                _canGoBack = enable;
                PanelUserPicGoBack.Size = _canGoBack ? new Size(20, 48) : new Size(3, 48);
                PanelUserPicGoBack.Cursor = _canGoBack ? Cursors.Hand : Cursors.Default;
                PanelUserPicGoBack.BackgroundImage = Properties.Resources.Back;
            }
        }

        private void ShowWindow(WindowPanel panel)
        {
            _activeWindow = panel;
            PanelStart.Visible = false;
            PanelLoading.Visible = false;
            PanelTos.Visible = false;
            PanelIdle.Visible = false;
            PanelIdleStarted.Visible = false;
            PanelCards.Visible = false;
            PanelCardsStarted.Visible = false;
            PanelUser.Visible = false;
            CanGoBack(false);

            switch (panel)
            {
                case WindowPanel.Start:
                    PanelStart.Visible = true;
                    PanelUser.Visible = true;
                    break;

                case WindowPanel.Loading:
                    PanelLoading.Visible = true;
                    break;

                case WindowPanel.Tos:
                    PanelTos.Visible = true;
                    break;

                case WindowPanel.Idle:
                    PanelIdle.Visible = true;
                    PanelUser.Visible = true;
                    CanGoBack(true);
                    break;

                case WindowPanel.IdleStarted:
                    PanelIdleStarted.Visible = true;
                    PanelUser.Visible = true;
                    CanGoBack(true);
                    break;

                case WindowPanel.Cards:
                    PanelCards.Visible = true;
                    PanelUser.Visible = true;
                    CanGoBack(true);
                    break;

                case WindowPanel.CardsStarted:
                    PanelCardsStarted.Visible = true;
                    PanelUser.Visible = true;
                    CanGoBack(true);
                    break;
            }
        }

        private void SetRandomTmrRestartAppInterval()
        {
            int baseRestartTime = _settings.Settings.RestartGamesTime;
            baseRestartTime += Utils.GetRandom().Next(0, 10);
            TmrRestartApp.Interval = (int)TimeSpan.FromMinutes(baseRestartTime).TotalMilliseconds;
        }

        private string GetGameNameById(uint appId)
        {
            App app = null;
            return (app = _appList
                .FirstOrDefault(o => o.appid == appId)) == null ? appId.ToString() : app.name;
        }

        private void OnLobbyInvite(CSteamID senderId, GameID_t game)
        {
            if (!_settings.Settings.EnableChatResponse)
                return;

            if (senderId.ConvertToUint64() == _steamUser016.GetSteamID().ConvertToUint64())
                return;

            string senderName = _steamFriends002.GetFriendPersonaName(senderId);

            _logChat.Write(Log.LogLevel.Info, $"{senderName} send a lobby invite for game {GetGameNameById(game.m_nAppID)}");

            if (_settings.Settings.ChatResponses.Count == 0)
                return;

            if (_activeSession == Session.None && _settings.Settings.OnlyReplyIfIdling)
                return;

            if (_settings.Settings.WaitBetweenReplies)
            {
                DateTime value;
                if (_chatResponses.TryGetValue(senderId.ConvertToUint64(), out value))
                {
                    TimeSpan diff = DateTime.Now.Subtract(value);
                    if (diff.Minutes < _settings.Settings.WaitBetweenRepliesTime)
                        return;
                }
            }

            string response = _settings.Settings.ChatResponses[Utils.GetRandom().Next(0, _settings.Settings.ChatResponses.Count)];
            if (SendChatMessage(senderId, response))
            {
                _chatResponses[senderId.ConvertToUint64()] = DateTime.Now;
                _logChat.Write(Log.LogLevel.Info, $"Replied to {senderName} with '{response}'");
            }
            else
            {
                _logChat.Write(Log.LogLevel.Info, $"Failed to reply to {senderName} with '{response}'");
            }
        }

        private void OnFriendChatMsg(string message, string senderName, CSteamID senderId, CSteamID friendId)
        {
            if (!_settings.Settings.EnableChatResponse)
                return;

            if (senderId.ConvertToUint64() == _steamUser016.GetSteamID().ConvertToUint64())
                return;

            _logChat.Write(Log.LogLevel.Info, $"{senderName}: {message}");

            if (_settings.Settings.ChatResponses.Count == 0)
                return;

            if (_activeSession == Session.None && _settings.Settings.OnlyReplyIfIdling)
                return;

            if (_settings.Settings.WaitBetweenReplies)
            {
                DateTime value;
                if (_chatResponses.TryGetValue(friendId.ConvertToUint64(), out value))
                {
                    TimeSpan diff = DateTime.Now.Subtract(value);
                    if (diff.Minutes < _settings.Settings.WaitBetweenRepliesTime)
                        return;
                }
            }

            string response = _settings.Settings.ChatResponses[Utils.GetRandom().Next(0, _settings.Settings.ChatResponses.Count)];
            if (SendChatMessage(friendId, response))
            {
                _chatResponses[friendId.ConvertToUint64()] = DateTime.Now;
                _logChat.Write(Log.LogLevel.Info, $"Replied to {senderName} with '{response}'");
            }
            else
            {
                _logChat.Write(Log.LogLevel.Info, $"Failed to reply to {senderName} with '{response}'");
            }
        }

        private void OnNewItem(UpdateItemAnnouncement_t e)
        {
            if (e.m_cNewItems > 0 && _activeSession == Session.Cards)
            {
                _log.Write(Log.LogLevel.Info, $"Received item drop. Checking current badge progress.");
                TmrCheckCardProgress.Start();
                Invoke(new Action(() =>
                {
                    CheckCurrentBadge();
                }));
            }
        }

        private bool SendChatMessage(CSteamID receiver, string message)
        {
            return _steamFriends002.SendMsgToFriend(receiver, EChatEntryType.k_EChatEntryTypeChatMsg, Encoding.UTF8.GetBytes(message));
        }

    }

    class MyRenderer : ToolStripProfessionalRenderer
    {
        public MyRenderer() : base(new MyColors()) { }
    }

    class MyColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected
        {
            get { return Color.FromArgb(37, 37, 37); }
        }

        public override Color MenuItemBorder
        {
            get { return Color.FromArgb(37, 37, 37); }
        }
    }
}