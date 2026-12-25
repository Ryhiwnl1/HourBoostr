using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.Internal;
using QRCoder;
using System.Diagnostics;
using System.Windows.Forms;
using System.Drawing;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

sealed class SessionWindow : Form
{
    readonly SteamClient client = new();
    readonly CallbackManager callbacks;
    readonly SteamUser user;
    readonly CancellationTokenSource cancel = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };
    readonly PictureBox code = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.CenterImage };
    readonly Label status = new() { Dock = DockStyle.Top, Height = 105, TextAlign = ContentAlignment.MiddleCenter };
    readonly Button stop = new() { Text = "Stop and close", Dock = DockStyle.Bottom, Height = 45 };
    readonly uint[] apps;
    readonly ulong account;
    readonly Process parent;
    readonly ListView totals = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    readonly Button check = new() { Dock = DockStyle.Bottom, Height = 38, Text = "Refresh minutes", Enabled = false };
    readonly Button end = new() { Dock = DockStyle.Bottom, Height = 38, Text = "Stop games and check minutes", Enabled = false };
    readonly Dictionary<uint,int> baseline = new();
    bool reading, stopped;
    DateTime nextRead = DateTime.MaxValue;
    static string Delta(int original, int now) => now > original ? "+" + (now-original) + " min" : now == original ? "No change yet" : "Total decreased";
    async Task ReadMinutes()
    {
        if (reading || finished || !signedIn) return;
        reading = true;
        check.Enabled = false;
        check.Text = "Checking Steam…";
        try {
            var player = client.GetHandler<SteamUnifiedMessages>()!.CreateService<SteamKit2.Internal.Player>();
            var query = new CPlayer_GetOwnedGames_Request { steamid = account, include_appinfo = true, include_played_free_games = true };
            query.appids_filter.AddRange(apps);
            var response = await player.GetOwnedGames(query).ToTask().WaitAsync(TimeSpan.FromSeconds(15));
            if (finished || IsDisposed) return;
            if (response.Result != EResult.OK) throw new InvalidOperationException();
            var games = response.Body.games.ToDictionary(g => (uint)g.appid);
            totals.Items.Clear();
            foreach (var id in apps) {
                if (!games.TryGetValue(id, out var game)) {
                    totals.Items.Add(new ListViewItem(new[]{id.ToString(), "Not returned by Steam", "—", "Unknown"}));
                    continue;
                }
                int minutes = (int)game.playtime_forever;
                baseline.TryAdd(id,minutes);
                totals.Items.Add(new ListViewItem(new[]{id.ToString(),game.name ?? "",minutes.ToString(),Delta(baseline[id], minutes)}));
            }
            if (Console.IsOutputRedirected) {
                var rows = totals.Items.Cast<ListViewItem>().Select(row =>
                    string.Join("  |  ", row.SubItems.Cast<ListViewItem.ListViewSubItem>().Select((cell,i) => cell.Text + (i==2 ? " min total" : "")))).ToArray();
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(rows));
                Console.Out.Flush();
            }
            check.Text = "Refresh minutes  ·  " + DateTime.Now.ToShortTimeString();
        } catch {
            if (!finished && !IsDisposed) check.Text = "Steam totals unavailable · Retry (previous values may be stale)";
        } finally {
            reading = false;
            nextRead = DateTime.UtcNow.AddMinutes(5);
            if (!finished && !IsDisposed) { check.Enabled = true; end.Enabled = !stopped && sent; }
        }
    }
    bool sent, finished, signedIn, blocked;
    DateTime readyAt;
    static bool CanRequest(bool signed, bool busy, bool requested, bool ended, bool settled)
        => signed && !busy && !requested && !ended && settled;
    DateTime deadline = DateTime.UtcNow.AddMinutes(3);

    static ClientMsgProtobuf<CMsgClientGamesPlayed> Request(uint[] ids)
    {
        var msg = new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed);
        foreach (uint id in ids)
            msg.Body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed { game_id = id });
        return msg;
    }

    SessionWindow(ulong expected, uint[] ids, Process host)
    {
        account = expected; apps = ids; parent = host;
        callbacks = new CallbackManager(client);
        user = client.GetHandler<SteamUser>()!;
        Text = "SingleBoostr | No-install";
        ClientSize = new Size(665,645);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 11);
        BackColor = Color.FromArgb(30,30,34); ForeColor = Color.White;
        stop.BackColor = Color.FromArgb(126,50,150); stop.FlatStyle = FlatStyle.Flat;
        Controls.Add(code); Controls.Add(status); Controls.Add(stop);
        totals.Columns.Add("AppID",90);
        totals.Columns.Add("Game",275);
        totals.Columns.Add("Total min",95);
        totals.Columns.Add("Since first check",170);
        foreach (var id in apps) totals.Items.Add(new ListViewItem(new[]{id.ToString(),"Requested","—","Checking"}));
        Controls.Add(end); Controls.Add(check);
        check.Click += async (_,_) => await ReadMinutes();
        end.Click += async (_,_) => {
            stopped = true;
            end.Enabled = false;
            if (sent && !blocked) client.Send(Request([]));
            sent = false;
            status.Text = "Stopped. Steam totals may update later. Refresh to check again.";
            await Task.Delay(3000);
            if (!finished) await ReadMinutes();
        };
        stop.Click += (_,_) => Close();
        FormClosing += (_,_) => Finish("Stopped");
        callbacks.Subscribe<SteamClient.ConnectedCallback>(connected => { _ = StartLogin(); });
        callbacks.Subscribe<SteamClient.DisconnectedCallback>(_ => Finish("Steam disconnected. Close and retry."));
        callbacks.Subscribe<SteamUser.LoggedOffCallback>(x => Finish("Steam ended the session: " + x.Result));
        callbacks.Subscribe<SteamUser.LoggedOnCallback>(x => {
            if (finished) return;
            if (x.Result != EResult.OK) { Finish("Steam sign-in failed: " + x.Result); return; }
            if (client.SteamID?.ConvertToUInt64() != account) { Finish("Wrong Steam account. No games requested."); return; }
            signedIn = true;
            readyAt = DateTime.UtcNow.AddSeconds(4);
            if (!blocked) status.Text = "Signed in. Checking for other Steam sessions…";
        });
        callbacks.Subscribe<SteamUser.PlayingSessionStateCallback>(state => {
            if (finished) return;
            if (stopped) return;
            bool wasBlocked = blocked;
            blocked = state.PlayingBlocked;
            if (blocked) {
                sent = false;
                end.Enabled = false;
                status.Text = "Paused. Steam reports another client playing" +
                    (state.PlayingAppID == 0 ? "." : " AppID " + state.PlayingAppID + ".") +
                    "\nWaiting for the other session to end. Close here to cancel.";
            } else if (wasBlocked && signedIn) {
                readyAt = DateTime.UtcNow.AddSeconds(4);
                status.Text = "Other session ended. Checking Steam…";
            }
        });
        timer.Tick += (_,_) => {
            try {
                Text = finished ? "Session ended" : stopped ? "Stopped" : blocked ? "Paused by Steam" : sent ? "Request sent" : signedIn ? "Checking Steam" : "Awaiting sign-in";
                if (parent.HasExited) { Close(); return; }
                if (!signedIn && DateTime.UtcNow > deadline) { Finish("Sign-in timed out. Close and retry."); return; }
                for (int n=0;n<40 && !finished && callbacks.RunCallbacks();n++) {}
                if (signedIn && !finished && DateTime.UtcNow >= nextRead && !reading) _ = ReadMinutes();
                if (!stopped && CanRequest(signedIn, blocked, sent, finished, DateTime.UtcNow >= readyAt)) {
                    client.Send(Request(apps));
                    sent = true;
                    status.Text = "Requested " + apps.Length + " games together. Steam may update totals after stopping.\nChanges are account-wide and do not confirm live activity.";
                    code.Controls.Clear();
                    code.Controls.Add(totals);
                    end.Enabled = true;
                    _ = ReadMinutes();
                }
            } catch { Finish("Steam connection error. Close and try again."); }
        };
        Shown += (_,_) => {
            status.Text = "Connecting to Steam…";
            timer.Start();
            try { client.Connect(); } catch { Finish("Unable to connect to Steam."); }
        };
    }
    void ClearCode() { var old = code.Image; code.Image = null; old?.Dispose(); }
    async Task StartLogin()
    {
        try {
            var auth = await client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails {
                IsPersistentSession = false, DeviceFriendlyName = "SingleBoostr Windows"
            });
            if (finished) return;
            status.Text = "Scan with Steam Guard. Check the device before approving.\nOnly approve your own sign-in. Never share this QR code.";
            var result = auth.PollingWaitForResultAsync(cancel.Token);
            string last = "";
            while (!result.IsCompleted && !finished) {
                string url = auth.ChallengeURL;
                if (url != last) {
                    last = url;
                    using var generator = new QRCodeGenerator();
                    using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
                    using var qr = new PngByteQRCode(data);
                    using var stream = new System.IO.MemoryStream(qr.GetGraphic(Math.Max(1,310/data.ModuleMatrix.Count)));
                    using var image = Image.FromStream(stream);
                    ClearCode();
                    code.Image = new Bitmap(image);
                }
                await Task.WhenAny(result,Task.Delay(300));
            }
            var login = await result;
            if (finished) return;
            ClearCode(); status.Text = "Checking Steam account…";
            user.LogOn(new SteamUser.LogOnDetails { Username = login.AccountName, AccessToken = login.RefreshToken, ShouldRememberPassword = false, LoginID = (uint)Environment.ProcessId });
        } catch (Exception ex) { Finish("Steam approval failed (" + ex.GetType().Name + "). Close and try again."); }
    }

    void Finish(string reason)
    {
        if (finished) return;
        finished = true; timer.Stop(); cancel.Cancel(); ClearCode();
        Text = "Session ended"; code.Controls.Clear(); status.Text = reason;
        try { if (sent && !blocked) client.Send(Request([])); user.LogOff(); } catch {}
        try { client.Disconnect(); } catch {}
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.SequenceEqual(new[]{"--test"})) {
            for (int flags = 0; flags < 32; flags++) {
                if (CanRequest((flags&1)!=0,(flags&2)!=0,(flags&4)!=0,(flags&8)!=0,(flags&16)!=0) != (flags == 17)) return 5;
            }
            foreach (int count in new[]{11,32}) {
                var testIds = Enumerable.Range(1,count-1).Select(i=>(uint)i).Prepend(4000u).ToArray();
                if (!Request(testIds).Body.games_played.Select(g=>(uint)g.game_id).SequenceEqual(testIds)) return 6;
            }
            if (Delta(50,51)!="+1 min" || Delta(50,50)!="No change yet") return 7;
            var request = Request([240,976730]);
            return request.Body.games_played.Select(x=>x.game_id).SequenceEqual(new ulong[]{240,976730}) && Request([]).Body.games_played.Count==0 ? 0 : 1;
        }
        if (args.Length != 3 || !ulong.TryParse(args[0],out ulong expected) || !int.TryParse(args[1],out int pid)) return 2;
        uint[] ids = args[2].Split(',').Select(s=>uint.TryParse(s,out uint id)?id:0u).Distinct().ToArray();
        if (ids.Length < 1 || ids.Length > 32 || ids.Contains(0u)) return 3;
        ApplicationConfiguration.Initialize();
        try {
            using var host = Process.GetProcessById(pid);
            using var window = new SessionWindow(expected, ids, host);
            Application.Run(window);
            return 0;
        } catch { MessageBox.Show("Could not start the Steam session."); return 4; }
    }
}
