using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.Internal;
using QRCoder;
using System.Diagnostics;
using System.Windows.Forms;
using System.Drawing;
using System;
using System.Linq;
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
        ClientSize = new Size(490,495);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 11);
        BackColor = Color.FromArgb(30,30,34); ForeColor = Color.White;
        stop.BackColor = Color.FromArgb(126,50,150); stop.FlatStyle = FlatStyle.Flat;
        Controls.Add(code); Controls.Add(status); Controls.Add(stop);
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
            bool wasBlocked = blocked;
            blocked = state.PlayingBlocked;
            if (blocked) {
                sent = false;
                code.Controls.Clear();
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
                Text = finished ? "Session ended" : blocked ? "Paused by Steam" : sent ? "Request sent" : signedIn ? "Checking Steam" : "Awaiting sign-in";
                if (parent.HasExited) { Close(); return; }
                if (!signedIn && DateTime.UtcNow > deadline) { Finish("Sign-in timed out. Close and retry."); return; }
                for (int n=0;n<40 && !finished && callbacks.RunCallbacks();n++) {}
                if (CanRequest(signedIn, blocked, sent, finished, DateTime.UtcNow >= readyAt)) {
                    client.Send(Request(apps));
                    sent = true;
                    status.Text = "Request sent for AppIDs " + string.Join(", ", apps) + ".\nActivity unconfirmed. Use Check Steam Status in SingleBoostr.";
                    code.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                        Text = "Keep both windows open.\nSteam controls profile status and playtime.\nStop here before playing on another device." });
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
