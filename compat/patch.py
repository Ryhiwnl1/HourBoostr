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
                        Config.Settings.VACWarningDisplayed = true;
                        var timer = new Timer { Interval = 3000 };
                        home.Shown += (s, e) => timer.Start();
                        timer.Tick += (s, e) => { timer.Stop(); Environment.ExitCode = home.StartupCompleted && home.TestRestartTimer() ? 0 : 2; home.Close(); };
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
            Settings.Verify();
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
s=replace(s,"        public void Verify()\n        {","""
        public bool StandardRestartConfigured { get; set; }
        public void Verify()
        {
            if (!StandardRestartConfigured)
            {
                RestartGames = true;
                RestartGamesTime = 5;
                RestartGamesAtRandom = false;
                StandardRestartConfigured = true;
            }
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
            var remote = new Button { Text = "No-install (1-32)", Location = new Point(620, 83), Size = new Size(135, 30),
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
                    _remote = Process.Start(new ProcessStartInfo(path, _loadedAccount + " " + Process.GetCurrentProcess().Id + " " + ids) { UseShellExecute = false, RedirectStandardOutput = true });
                    _remote.OutputDataReceived += (source,line) =>
                    {
                        if (line.Data == null || !line.Data.StartsWith("[")) return;
                        try
                        {
                            var rows = Newtonsoft.Json.JsonConvert.DeserializeObject<string[]>(line.Data);
                            if (rows != null && rows.Length <= 32)
                                BeginInvoke(new Action(() => { if (source == _remote) requestedGames = rows; }));
                        }
                        catch { }
                    };
                    _remote.BeginOutputReadLine();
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
s=region(s,"        private void TmrCheckProcess_Tick","        private void TmrIdleTime_Tick",'''        private void TmrCheckProcess_Tick(object sender, EventArgs e)
        {
            if (_activeSession != Session.Idle) return;
            var stopped = _appListActive.Where(a => a.Process == null || a.Process.HasExited).ToList();
            if (stopped.Count == 0) return;
            var details = stopped.Select(a => a.GetIdAndName() + " — " + HelperExit(a)).ToArray();
            foreach (var app in stopped) DropHelper(app);
            if (_appListActive.Count == 0) StopApps();
            else DisplayConnections();
            MessageBox.Show(string.Join(Environment.NewLine, details), "Steam connections ended");
        }

        private string HelperExit(App app)
        {
            if (app.Process == null) return "Missing helper process";
            try
            {
                string reason = app.Process.StandardOutput.ReadToEnd().Trim();
                return reason.Length > 0 ? reason : "Helper exited with code " + app.Process.ExitCode;
            }
            catch { return "Unable to read helper exit code"; }
        }

        private void DisplayConnections()
        {
            PanelIdleStartedListGames.Items.Clear();
            PanelIdleStartedListGames.Items.AddRange(_appListActive.Select(a => "Helper only | " + a.GetIdAndName()).Cast<string>().ToArray());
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

        private int runVersion;

        private void ScheduleRestart()
        {
            TmrRestartApp.Stop();
            if (_appExiting || _activeSession != Session.Idle || !Program.Config.Settings.RestartGames) return;
            TmrRestartApp.Interval = checked(60000 * Program.Config.Settings.RestartGamesTime);
            TmrRestartApp.Start();
        }

        internal bool TestRestartTimer()
        {
            if (_activeSession != Session.None || _appListActive.Count != 0 || !StartupCompleted) return false;
            _activeSession = Session.Idle;
            ScheduleRestart();
            bool ok = TmrRestartApp.Enabled && TmrRestartApp.Interval == 300000 &&
                !Program.Config.Settings.RestartGamesAtRandom;
            StopApps();
            return ok && !TmrRestartApp.Enabled && _activeSession == Session.None;
        }

        private void TmrRestartApp_Tick(object sender, EventArgs e)
        {
            TmrRestartApp.Stop();
            if (_appExiting || _activeSession != Session.Idle || !Program.Config.Settings.RestartGames) return;
            if (_startingHelpers) { ScheduleRestart(); return; }
            if (_appListActive.Count == 0) { StopApps(); return; }
            StartApps(Session.Idle, true);
        }''')
s=region(s,"        private void StartApps(Session session)","        private async void StartCardsFarming",'''        private async void StartApps(Session session, bool restarting = false)
        {
            if (_remote != null && !_remote.HasExited) { MessageBox.Show("Close the No-install window first."); return; }
            if (_startingHelpers || _appListActive.Count == 0) return;
            if (session != Session.Idle) return;
            if (!SteamLibrary.DetectAccount() || SteamLibrary.AccountId != _loadedAccount)
            {
                if (restarting) StopApps();
                MessageBox.Show("The active Steam account changed. Refresh the library first.", "SingleBoostr");
                return;
            }
            if (_appListActive.Count > Const.Steam.MAX_GAMES)
            {
                MessageBox.Show("Select no more than " + Const.Steam.MAX_GAMES + " games.", "SingleBoostr");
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
                    if (Program.Config.Settings.RestartGamesAtRandom)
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
                        if (!restarting) ShowLoadingText("Connecting " + app.Name);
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
                        if (_appExiting || version != runVersion) return;
                        string reply = await line;
                        if (app.Process.HasExited && (reply == "READY" || reply == null)) reply = HelperExit(app);
                        if (reply != "READY")
                            throw new InvalidOperationException(app.Name + ": " + (reply ?? "Steam helper exited without confirming a connection."));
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
s=replace(s,'        private bool _startingHelpers;', (here/'Dashboard.cs.txt').read_text()+'        private bool _startingHelpers;')
s=replace(s,'StartupCompleted = true;', 'StartupCompleted = true; OpenDashboard();')
s=replace(s,'_remote = Process.Start(', 'requestedGames = _appListSelected.Select(x => x.GetIdAndName()).ToArray(); _remote = Process.Start(')
write(p,s)
p="SingleBoostr/SingleBoostr.csproj"
s=read(p)
s=replace(s, '<Compile Include="Program.cs" />', '<Compile Include="Program.cs" />\n    <Compile Include="SteamLibrary.cs" />')
write(p,s)
write("SingleBoostr/SteamLibrary.cs",(here/"SteamLibrary.cs").read_text())
print("Patch applied to exact 4.2.6 release source.")
