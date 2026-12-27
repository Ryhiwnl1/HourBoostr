"""Patch the exact Fallox 4.2.6 source checkout, keeping original WinForms UI."""
import pathlib, sys
root=pathlib.Path(sys.argv[1]) / "Source - OLD"
here=pathlib.Path(__file__).resolve().parent
def read(p): return (root/p).read_text(encoding="utf-8-sig")
def write(p,s): (root/p).write_text(s,encoding="utf-8-sig")
def replace(s,old,new):
    if s.count(old)!=1: raise RuntimeError("Expected a single match for "+repr(old[:130]))
    return s.replace(old,new,1)
def region(s,start,end,new):
    a=s.index(start)
    b=s.index(end,a+len(start))
    return s[:a]+new.rstrip()+"\n\n"+s[b:]
# Keep unrelated legacy methods compilable, but do not instantiate their native
# Steam runtime on startup. The new idle path never accesses Program.Base.
p="SingleBoostr/Program.cs"
write(p,'''using System;
using System.IO;
using System.Windows.Forms;
using SingleBoostr.Ui;
namespace SingleBoostr
{
    public static class Program
    {
        internal static AppSettings Config;
        private static Core.Objects.Steam _legacy;
        internal static Core.Objects.Steam Base => _legacy ?? (_legacy = new Core.Objects.Steam(""));
        [STAThread]
        public static void Main(string[] args)
        {
            bool smoke = args.Length == 1 && args[0] == "--smoke-test";
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string folder = smoke ? Path.Combine(Path.GetTempPath(), "SingleBoostr-smoke-" + Guid.NewGuid().ToString("N"))
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SingleBoostr", "Compatibility");
                Directory.CreateDirectory(folder);
                Directory.SetCurrentDirectory(folder);
                Config = new AppSettings();
                using (var home = new AppHome())
                {
                    if (smoke)
                    {
                        var visible = Newtonsoft.Json.JsonConvert.SerializeObject(new { response = new { players = new[] { new { steamid = "42", gameid = "976730", gameextrainfo = "MCC" } } } });
                        if (!SteamLibrary.DescribeStatus(visible, "42").Contains("976730") ||
                            SteamLibrary.DescribeStatus(visible, "43").Contains("976730") ||
                            !SteamLibrary.DescribeStatus(Newtonsoft.Json.JsonConvert.SerializeObject(new { response = new { players = new[] { new { steamid = "42" } } } }), "42").Contains("no visible"))
                            throw new InvalidOperationException("Profile status test failed");
                        var clear = Newtonsoft.Json.JsonConvert.SerializeObject(new { response = new { players = new[] { new { steamid = "42", communityvisibilitystate = 3, personastate = 1 } } } });
                        if (SteamLibrary.ReadGame(visible, "42") != 976730 || SteamLibrary.ReadGame(clear, "42") != 0 ||
                            SteamLibrary.ReadGame(clear, "43") != -1 || SteamLibrary.CountClear(2, 240, true) != 0 ||
                            SteamLibrary.CountClear(2, -1, true) != 0 || SteamLibrary.CountClear(2, 0, false) != 0 ||
                            SteamLibrary.CountClear(2, 0, true) != 3) throw new InvalidOperationException("Resume test failed");
                        var sample = Newtonsoft.Json.JsonConvert.SerializeObject(new { response = new { games = new object[] {
                            new { appid = 240, playtime_forever = 93 }, new { appid = 976730 }, new { appid = 5, playtime_forever = 0 }
                        } } });
                        var minutes = SteamLibrary.ReadMinutes(sample);
                        if (minutes[240] != 93 || minutes.ContainsKey(976730) || minutes[5] != 0 ||
                            SteamLibrary.ReadMinutes(clear) != null) throw new InvalidOperationException("Steam minutes test failed");
                        Config.Settings.VACWarningDisplayed = true;
                        var timer = new Timer { Interval = 3000 };
                        home.Shown += (s, e) => timer.Start();
                        timer.Tick += (s, e) => { timer.Stop(); Environment.ExitCode = home.StartupCompleted ? 0 : 2; home.Close(); };
                    }
                    Application.Run(home);
                }
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                if (!smoke) MessageBox.Show("SingleBoostr startup failed: " + ex.Message, "SingleBoostr", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
''')
# Safe settings handling, direct account library fetch.
p="SingleBoostr/Ui/AppSettings.cs"
s=read(p)
s=replace(s,'''            if (!LoadSettings())
                SaveSettings();''','''            if (!LoadSettings() && !File.Exists(Const.SingleBoostr.SETTINGS_FILE))
                SaveSettings();''')
s=region(s,"        public bool SaveSettings()","        public void AddBrowserSessionInfo",'''        public bool SaveSettings()
        {
            try
            {
                string file = Const.SingleBoostr.SETTINGS_FILE, tmp = file + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(Settings, Formatting.Indented));
                if (File.Exists(file)) File.Replace(tmp, file, file + ".bak");
                else File.Move(tmp, file);
                return true;
            }
            catch { return false; }
        }
        public bool LoadSettings()
        {
            try
            {
                if (File.Exists(Const.SingleBoostr.SETTINGS_FILE))
                {
                    Settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(Const.SingleBoostr.SETTINGS_FILE));
                    if (Settings != null) { Settings.Verify(); return true; }
                }
            }
            catch
            {
                try { File.Copy(Const.SingleBoostr.SETTINGS_FILE, Const.SingleBoostr.SETTINGS_FILE + ".invalid", true); } catch { }
            }
            Settings = new Settings();
            return false;
        }''')
s=region(s,"        public async Task<bool> DownloadAppList()","        private void SettingsForm_Load",'''        public async Task<bool> DownloadAppList()
        {
            await SteamLibrary.Load(true);
            MessageBox.Show(SteamLibrary.Status, "Steam library", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }''')
s=region(s,"        private async void LblDownloadNewAppList_Click","        private void LblClearBlackList_Click",'''        private async void LblDownloadNewAppList_Click(object sender, EventArgs e)
        {
            LblDownloadNewAppList.Enabled = false;
            try { await DownloadAppList(); }
            finally { LblDownloadNewAppList.Enabled = true; }
        }''')
write(p,s)
p="SingleBoostr/Objects/Settings.cs"
s=read(p)
s=replace(s,"        public void Verify()\n        {","""        public void Verify()
        {
            if (ChatResponses == null) ChatResponses = new List<string>();
            if (GameHistoryIds == null) GameHistoryIds = new List<uint>();
            if (BlacklistedCardGames == null) BlacklistedCardGames = new List<uint>();
            if (WebSession == null) WebSession = new SessionInfo();""")
write(p,s)
# Remove recursion on failed log writes.
p="SingleBoostr.Core/Misc/Log.cs"
s=read(p)
s=replace(s,'Write(LogLevel.Error, $"Unable to flush log - {ex.Message}");','mLogQueue.Clear(); System.Diagnostics.Debug.WriteLine(ex.Message);')
write(p,s)
p="SingleBoostr.Core/Misc/Const.cs"
s=read(p)
s=replace(s,'public const string VERSION = "4.2.6";','public const string VERSION = "4.2.6-compat.1";')
write(p,s)
p="SingleBoostr/Ui/AppHome.cs"
s=read(p)
s=replace(s,"        private bool _appCountWarningDisplayed;","""        private bool _appCountWarningDisplayed;
        private bool _startingHelpers;
        private Process _remote;
        private ulong _loadedAccount;
        private readonly Dictionary<uint, string> _helperDirectories = new Dictionary<uint, string>();
        internal bool StartupCompleted { get; private set; }""")
s=replace(s,'''            ServicePointManager.Expect100Continue = true;
            ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls
                        | SecurityProtocolType.Tls11
                        | SecurityProtocolType.Tls12
                        | SecurityProtocolType.Ssl3;''','''            ServicePointManager.Expect100Continue = true;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;''')
s=replace(s,'''            if (IsDuplicateAlreadyRunning())
                ExitApplication();''','''            if (IsDuplicateAlreadyRunning()) { ExitApplication(); return; }''')
s=region(s,"            if (!File.Exists(Const.SingleBoostr.IDLER_EXE))","            /*Here we're just setting a placeholder",'''            // Keep the existing screen layout; put library controls beside search.
            PanelIdleTxtSearch.Width = 220;
            var add = new Button { Text = "Add AppID", Location = new Point(238, 117), Size = new Size(96, 27),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37,37,37), ForeColor = Color.White };
            var refresh = new Button { Text = "Refresh", Location = new Point(340, 117), Size = new Size(92, 27),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37,37,37), ForeColor = Color.White };
            var checkStatus = new Button { Text = "Check Steam Status", Location = new Point(615, 119), Size = new Size(195, 35),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37,37,37), ForeColor = Color.White };
            PanelIdleStarted.Controls.Add(checkStatus);
            PanelIdleStarted.Controls.Add(_hourStatus);
            _hourStatus.BringToFront();
            PanelIdleStartedListGames.HorizontalScrollbar = true;
            _hourTimer.Tick += ReadHours;
            Disposed += (sender2,args2) => _hourTimer.Dispose();
            checkStatus.BringToFront();
            checkStatus.Click += async (o, a) =>
            {
                checkStatus.Enabled = false;
                try
                {
                    var reply = await SteamLibrary.CheckStatus(_loadedAccount);
                    if (!_appExiting && _activeSession == Session.Idle)
                        MessageBox.Show(reply + Environment.NewLine + "This checks profile status only. It cannot confirm playtime.", "Steam profile");
                }
                finally { if (!_appExiting) checkStatus.Enabled = true; }
            };
            var remote = new Button { Text = "No-install", Location = new Point(620, 83), Size = new Size(135, 30),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(127,48,168), ForeColor = Color.White };
            PanelIdle.Controls.Add(remote);
            remote.BringToFront();
            var profile = new Button { Text = "Check Steam Status", Location = new Point(435, 83), Size = new Size(175, 30),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37,37,37), ForeColor = Color.White };
            PanelIdle.Controls.Add(profile);
            profile.BringToFront();
            profile.Click += async (o,a) =>
            {
                profile.Enabled = false;
                try
                {
                    string info = await SteamLibrary.CheckStatus(_loadedAccount);
                    if (!_appExiting) MessageBox.Show(info + Environment.NewLine + "Profile status does not confirm playtime.", "Steam profile");
                }
                finally { if (!_appExiting) profile.Enabled = true; }
            };
            remote.Click += (o,a) =>
            {
                if (_activeSession != Session.None || _startingHelpers || (_remote != null && !_remote.HasExited))
                { MessageBox.Show("Stop the existing session first."); return; }
                if (_appListSelected.Count < 1 || _appListSelected.Count > 32)
                { MessageBox.Show("Select 1 to 32 games you own."); return; }
                if (!SteamLibrary.DetectAccount() || _loadedAccount != SteamLibrary.AccountId)
                { MessageBox.Show("Sign in to Steam and refresh first."); return; }
                if (MessageBox.Show("Open a separate Steam session for the selected games? Only approve your own sign-in. Steam prohibits automated playtime inflation and may restrict your account.", "No-install", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                try
                {
                    string path = Path.Combine(System.Windows.Forms.Application.StartupPath, "Session", "SingleBoostr.Session.exe");
                    string ids = string.Join(",", _appListSelected.Select(game => game.Appid));
                    _remote?.Dispose();
                    _remote = null;
                    _remote = Process.Start(new ProcessStartInfo(path, _loadedAccount + " " + Process.GetCurrentProcess().Id + " " + ids) { UseShellExecute = false });
                }
                catch (Exception ex) { MessageBox.Show("Unable to start session. Extract the full ZIP. " + ex.Message); }
            };
            PanelIdle.Controls.Add(add);
            PanelIdle.Controls.Add(refresh);
            add.Click += async (o, a) => await AddByAppId();
            refresh.Click += async (o, a) =>
            {
                refresh.Enabled = false;
                try { await ReloadLibrary(true); MessageBox.Show(SteamLibrary.Status, "Steam library"); }
                finally { refresh.Enabled = true; }
            };
            ToolTip.SetToolTip(add, "Enter a numeric Steam AppID in the search box first.");
            PanelStartBtnCards.Enabled = false;
            ToolTip.SetToolTip(PanelStartBtnCards, "Legacy trading-card login is disabled in this compatibility preview.");''')
s=region(s,"        private void MainForm_FormClosing","        private void MainForm_Deactivate",'''        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            _appExiting = true;
            StopApps();
            if (Program.Config.Settings.SaveAppIdleHistory && _loadedAccount != 0)
            {
                Program.Config.Settings.GameHistoryIds = _appListSelected.Select(o => o.Appid).ToList();
                Program.Config.SaveSettings();
            }
            AppNotifyIcon.Visible = false;
            AppNotifyIcon.Dispose();
        }''')
s=region(s,"        private void PanelStartBtnCards_Click","        private void PanelUserPicGoBack_Click",'''        private void PanelStartBtnCards_Click(object sender, EventArgs e)
        {
            MessageBox.Show("The old browser-based trading-card login is disabled in this preview.", "SingleBoostr");
        }''')
s=region(s,"        private async void PanelCardsBtnLogin_Click","        private void PanelStartBtnExit_Click",'''        private void PanelCardsBtnLogin_Click(object sender, EventArgs e)
        {
            MessageBox.Show("Legacy card login is not supported in this compatibility preview.", "SingleBoostr");
        }''')
s=replace(s,'''            _donation.ShowDialog();''','''            MessageBox.Show("The original project's donation service is not used in this compatibility preview.", "SingleBoostr");''')
s=replace(s,"            Program.Config.Settings.VACWarningDisplayed = true;","            Program.Config.Settings.VACWarningDisplayed = true;\n            Program.Config.SaveSettings();")
s=region(s,"        private void TmrCheckProcess_Tick","        private void TmrIdleTime_Tick",'''        private int _generation, _clearChecks;
        private bool _checking, _waiting, _seenPlaying;
        private List<App> _resumeGames = new List<App>();

        private async void TmrCheckProcess_Tick(object sender, EventArgs e)
        {
            if (_activeSession != Session.Idle || _checking || _startingHelpers || _appExiting) return;
            _checking = true;
            int generation = _generation;
            try
            {
                var stopped = _appListActive.Where(a => a.Process == null || a.Process.HasExited).ToList();
                foreach (var app in stopped) DropHelper(app);
                if (stopped.Count > 0) DisplayConnections();
                long game = await SteamLibrary.CurrentGame(_loadedAccount);
                if (_appExiting || generation != _generation || _activeSession != Session.Idle) return;
                if (game > 0) _seenPlaying = true;
                bool otherGame = game > 0 && !_resumeGames.Any(a => a.Appid == game);
                _clearChecks = SteamLibrary.CountClear(_clearChecks, game, _seenPlaying);
                if (!_waiting && (_appListActive.Count == 0 || otherGame || _clearChecks >= 3))
                {
                    foreach (var app in _appListActive.ToList()) DropHelper(app);
                    _waiting = true;
                    _clearChecks = 0;
                    TmrIdleTime.Stop();
                    PanelIdleStartedLblIdleTime.Text = "Paused • waiting for Steam";
                    PanelIdleStartedListGames.Items.Clear();
                    DisplayConnections();
                }
                if (!_waiting) return;
                PanelIdleStartedLblIdleTime.Text = game == -2 ? "Paused • Web API key needed" :
                    game < 0 ? "Paused • status unavailable" :
                    game > 0 ? "Paused • playing " + game :
                    !_seenPlaying ? "Paused • activity unverified" :
                    "Paused • clear checks " + _clearChecks + "/3";
                if (_clearChecks < 3 || !SteamLibrary.DetectAccount() || SteamLibrary.AccountId != _loadedAccount) return;
                TmrCheckProcess.Stop();
                _hourTimer.Stop();
                _appListActive = _resumeGames.ToList();
                _activeSession = Session.None;
                StartApps(Session.Idle);
            }
            catch { _clearChecks = 0; }
            finally { _checking = false; }
        }

        private readonly System.Windows.Forms.Timer _hourTimer = new System.Windows.Forms.Timer { Interval = 300000 };
        private readonly Label _hourStatus = new Label { Location = new Point(615, 163), Size = new Size(199, 115), ForeColor = Color.White };
        private Dictionary<uint,int> _minutes = new Dictionary<uint,int>();
        private string _lastRead = "";
        private async void ReadHours(object sender, EventArgs args)
        {
            int generation = _generation;
            var values = await SteamLibrary.GetMinutes(_loadedAccount);
            if (_appExiting || generation != _generation || _activeSession != Session.Idle) return;
            if (values != null)
            {
                _minutes = values;
                _lastRead = DateTime.Now.ToString("HH:mm:ss");
                _hourStatus.Text = "Steam totals checked at " + _lastRead + Environment.NewLine + "Every 5 min (VPS time)" + Environment.NewLine + "— = no Steam total";
                DisplayConnections();
            }
            else _hourStatus.Text = "Steam hours unavailable. Check API key or connection." + Environment.NewLine +
                (_lastRead.Length > 0 ? "Last read: " + _lastRead : "Retry in 5 min");
        }

        private void DisplayConnections()
        {
            int scroll = PanelIdleStartedListGames.TopIndex;
            PanelIdleStartedListGames.BeginUpdate();
            try
            {
                PanelIdleStartedListGames.Items.Clear();
                foreach (var a in _resumeGames)
                {
                    int minutes;
                    string total = _minutes.TryGetValue(a.Appid, out minutes) ? (minutes / 60) + "h " + (minutes % 60) + "m" : "—";
                    string state = _waiting ? "Paused" : _appListActive.Contains(a) ? "Connected" : "Stopped";
                    PanelIdleStartedListGames.Items.Add(total + " | " + state + " | " + a.GetIdAndName());
                }
                if (scroll >= 0 && scroll < PanelIdleStartedListGames.Items.Count) PanelIdleStartedListGames.TopIndex = scroll;
            }
            finally { PanelIdleStartedListGames.EndUpdate(); }
        }

        private void DropHelper(App app)
        {
            _appListActive.Remove(app);
            if (app.Process != null)
            {
                try { if (!app.Process.HasExited) { app.Process.Kill(); app.Process.WaitForExit(2000); } } catch { }
                app.Process.Dispose();
                app.Process = null;
            }
            string dir;
            if (_helperDirectories.TryGetValue(app.Appid, out dir))
            {
                try { Directory.Delete(dir, true); } catch { }
                _helperDirectories.Remove(app.Appid);
            }
        }

        private void TmrRestartApp_Tick(object sender, EventArgs e) { TmrRestartApp.Stop(); }''')
s=region(s,"        private void StartApps(Session session)","        private async void StartCardsFarming",'''        private async void StartApps(Session session)
        {
            if (_remote != null && !_remote.HasExited) { MessageBox.Show("Close the No-install window first."); return; }
            if (_startingHelpers || _appListActive.Count == 0) return;
            if (session != Session.Idle) return;
            if (!SteamLibrary.DetectAccount() || SteamLibrary.AccountId != _loadedAccount)
            {
                MessageBox.Show("The active Steam account changed. Refresh the library first.", "SingleBoostr");
                return;
            }
            if (_appListActive.Count > Const.Steam.MAX_GAMES)
            {
                MessageBox.Show("Select no more than " + Const.Steam.MAX_GAMES + " games.", "SingleBoostr");
                return;
            }
            _startingHelpers = true;
            ShowWindow(WindowPanel.Loading);
            try
            {
                var failures = new List<string>();
                foreach (var app in _appListActive.ToList())
                {
                    try
                    {
                        ShowLoadingText("Connecting " + app.Name);
                        string folder = Path.Combine(Path.GetTempPath(), "SingleBoostr-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(folder);
                        _helperDirectories[app.Appid] = folder;
                        string name = Const.SingleBoostr.IDLER_EXE;
                        string executable = Path.Combine(folder, name);
                        File.Copy(Path.Combine(Application.StartupPath, name), executable);
                        File.Copy(Path.Combine(Application.StartupPath, "steam_api64.dll"), Path.Combine(folder, "steam_api64.dll"));
                        app.Process = new Process { StartInfo = new ProcessStartInfo
                        {
                            FileName = executable, WorkingDirectory = folder,
                            Arguments = app.Appid + " " + Process.GetCurrentProcess().Id + " " + _loadedAccount,
                            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
                        } };
                        if (!app.Process.Start()) throw new InvalidOperationException("Unable to launch game helper.");
                        var line = app.Process.StandardOutput.ReadLineAsync();
                        if (await Task.WhenAny(line, Task.Delay(15000)) != line)
                            throw new InvalidOperationException("Steam connection timed out for " + app.Name);
                        string reply = await line;
                        if (reply != "READY" || app.Process.HasExited)
                            throw new InvalidOperationException(app.Name + ": " + (reply ?? "Steam helper exited without confirming a connection."));
                        if (_appExiting) return;
                    }
                    catch (Exception problem)
                    {
                        if (_appExiting) return;
                        failures.Add(app.GetIdAndName() + " — " + problem.Message);
                        DropHelper(app);
                    }
                }
                if (_appListActive.Count == 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
                _generation++;
                _resumeGames = _appListActive.ToList();
                _clearChecks = 0;
                _waiting = _seenPlaying = false;
                TmrCheckProcess.Interval = 20000;
                _idleTimeStarted = DateTime.Now;
                _activeSession = session;
                DisplayConnections();
                ShowWindow(WindowPanel.IdleStarted);
                TmrIdleTime.Start();
                TmrCheckProcess.Start();
                _hourStatus.Text = "Checking Steam totals…";
                _hourTimer.Start();
                ReadHours(this, EventArgs.Empty);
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
            _generation++;
            _waiting = _seenPlaying = false;
            _clearChecks = 0;
            _resumeGames.Clear();
            _hourTimer.Stop();
            _minutes.Clear();
            _lastRead = "";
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
        }''')
s=region(s,"        private async void InitializeApp()","        private bool IsDuplicateAlreadyRunning",'''        private async void InitializeApp()
        {
            try
            {
                ShowLoadingText("Loading Steam library");
                await ReloadLibrary(true);
                if (_appExiting) return;
                ShowWindow(WindowPanel.Start);
                PanelStartChatPanel.Visible = true;
                ShowChatBubble("Steam library", SteamLibrary.Status);
                if (!File.Exists(SteamLibrary.CachePath) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY")))
                    ShowChatBubble("Full library setup", "Save your own Steam Web API key in SteamWebApiKey.txt beside this EXE, then click Refresh.", "https://steamcommunity.com/dev/apikey");
                StartupCompleted = true;
            }
            catch (Exception ex)
            {
                if (!_appExiting)
                {
                    ShowWindow(WindowPanel.Start);
                    MessageBox.Show("Library loading failed: " + ex.Message, "SingleBoostr");
                }
            }
        }''')
s=region(s,"        private async Task<int> GetAppList()","        private void RefreshGameList()",'''        private async Task ReloadLibrary(bool refresh)
        {
            var games = await SteamLibrary.Load(refresh);
            if (_appExiting) return;
            var selected = _loadedAccount == SteamLibrary.AccountId
                ? new HashSet<uint>(_appListSelected.Select(a => a.Appid))
                : new HashSet<uint>();
            _loadedAccount = SteamLibrary.AccountId;
            _appListSelected = games.Where(a => selected.Contains(a.Appid)).ToList();
            _appList = games.Where(a => !selected.Contains(a.Appid)).ToList();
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
            var existing = _appListSelected.Concat(_appList).FirstOrDefault(a => a.Appid == id);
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
        }''')
s=region(s,"        private void SetUserInfo()","        private void ExitApplication()",'''        private void SetUserInfo()
        {
            PanelUserLblName.Text = _loadedAccount == 0 ? "Steam not signed in" : "Steam • " + _loadedAccount;
            PanelUserLblGames.Text = (_appList.Count + _appListSelected.Count) + " games";
        }''')
# Old UI methods refer to Core, but startup does not exercise them.
s=replace(s,"            Program.Config.ShowDialog();","            Program.Config.ShowDialog();")
s=replace(s,"            return await wc.DownloadStringTaskAsync(url);","            try { return await wc.DownloadStringTaskAsync(url); } catch (WebException) { return string.Empty; }")
s=replace(s,"            return await wc.DownloadDataTaskAsync(url);","            try { return await wc.DownloadDataTaskAsync(url); } catch (WebException) { return null; }")
# Old game list sorting expects a name.
write(p,s)
p="SingleBoostr/SingleBoostr.csproj"
s=read(p)
s=replace(s, '<Compile Include="Program.cs" />', '<Compile Include="Program.cs" />\n    <Compile Include="SteamLibrary.cs" />')
write(p,s)
library=(here/"SteamLibrary.cs").read_text()
library=replace(library, "        internal static string DescribeStatus", '''        internal static Dictionary<uint,int> ReadMinutes(string json)
        {
            var games = JObject.Parse(json)["response"]?["games"] as JArray;
            if (games == null) return null;
            var result = new Dictionary<uint,int>();
            foreach (var g in games)
            {
                uint id = (uint?)g["appid"] ?? 0;
                int? minutes = (int?)g["playtime_forever"];
                if (id > 0 && minutes.HasValue && minutes.Value >= 0) result[id] = minutes.Value;
            }
            return result;
        }

        internal static async Task<Dictionary<uint,int>> GetMinutes(ulong account)
        {
            try
            {
                if (!DetectAccount() || account != AccountId) return null;
                string key = Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY") ?? "";
                if (string.IsNullOrWhiteSpace(key) && File.Exists(CachePath)) key = File.ReadAllText(CachePath);
                key = key.Trim();
                if (!Regex.IsMatch(key, "^[A-Fa-f0-9]{32}$")) return null;
                string url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?steamid=" +
                    account.ToString(CultureInfo.InvariantCulture) + "&include_played_free_games=1&key=" + key;
                using (var response = await Client.GetAsync(url))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    return ReadMinutes(await response.Content.ReadAsStringAsync());
                }
            }
            catch { return null; }
        }

        internal static int CountClear(int previous, long game, bool seen)
            => game == 0 && seen ? Math.Min(3, previous + 1) : 0;

        internal static long ReadGame(string json, string id)
        {
            var players = JObject.Parse(json)["response"]?["players"] as JArray;
            var p = players?.FirstOrDefault(x => (string)x["steamid"] == id);
            if (p == null) return -1;
            long game;
            if (p["gameid"] != null && long.TryParse((string)p["gameid"], out game) && game > 0) return game;
            if (p["gameid"] != null && (string)p["gameid"] != "0") return -1;
            return (int?)p["communityvisibilitystate"] == 3 && (int?)p["personastate"] > 0 ? 0 : -1;
        }

        internal static async Task<long> CurrentGame(ulong account)
        {
            try
            {
                if (!DetectAccount() || account != AccountId) return -1;
                string key = Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY") ?? "";
                if (string.IsNullOrWhiteSpace(key) && File.Exists(CachePath)) key = File.ReadAllText(CachePath);
                key = key.Trim();
                if (!Regex.IsMatch(key, "^[A-Fa-f0-9]{32}$")) return -2;
                string id = account.ToString(CultureInfo.InvariantCulture);
                using (var response = await Client.GetAsync("https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?steamids=" + id + "&key=" + key))
                {
                    if (!response.IsSuccessStatusCode) return -1;
                    return ReadGame(await response.Content.ReadAsStringAsync(), id);
                }
            }
            catch { return -1; }
        }

        internal static string DescribeStatus''')
write("SingleBoostr/SteamLibrary.cs",library)
print("Patch applied to exact 4.2.6 release source.")
