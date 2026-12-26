using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Threading;

namespace SingleBoostr.Game
{
    internal static class Program
    {
        // Use the Steamworks SDK flat C exports rather than old private client vtables.
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SteamAPI_InitFlat(IntPtr error);
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SteamAPI_Shutdown();
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SteamAPI_RunCallbacks();
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamApps_v009();
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamApps_BIsSubscribed(IntPtr self);
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamUtils_v011();
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint SteamAPI_ISteamUtils_GetAppID(IntPtr self);
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr SteamAPI_SteamUser_v023();
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool SteamAPI_ISteamUser_BLoggedOn(IntPtr self);
        [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);

        private static string Check(Func<string> probe, Action wait)
        {
            for (int i = 0; ; ++i)
            {
                string problem = probe();
                if (problem == null || (problem != Offline && problem != Unconfirmed) || i == 16)
                    return problem;
                wait();
            }
        }

        const string Offline = "Steam is offline";
        const string Unconfirmed = "Steam did not confirm a license for this account";
        private static string Probe(IntPtr user, IntPtr apps, IntPtr utils, uint id, ulong steamId)
        {
            SteamAPI_RunCallbacks();
            if (!SteamAPI_ISteamUser_BLoggedOn(user)) return Offline;
            if (SteamAPI_ISteamUser_GetSteamID(user) != steamId) return "Steam account changed";
            if (SteamAPI_ISteamUtils_GetAppID(utils) != id) return "Steam reported a different game ID";
            return SteamAPI_ISteamApps_BIsSubscribed(apps) ? null : Unconfirmed;
        }

        private static int Main(string[] args)
        {
            uint id;
            int parentId;
            ulong steamId;
            if (args.Length != 3 || !uint.TryParse(args[0], out id) || id == 0 ||
                !int.TryParse(args[1], out parentId) || !ulong.TryParse(args[2], out steamId))
            { Console.WriteLine("ERROR Invalid startup arguments"); return 2; }
            bool initialized = false;
            var error = Marshal.AllocHGlobal(1024);
            try
            {
                for (int i = 0; i < 1024; ++i) Marshal.WriteByte(error, i, 0);
                string directory = AppDomain.CurrentDomain.BaseDirectory;
                Directory.SetCurrentDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "steam_appid.txt"), id.ToString());
                // Direct launches use the SDK's steam_appid.txt discovery path.
                // Do not pass launcher context inherited from another game.
                Environment.SetEnvironmentVariable("SteamAppId", null);
                Environment.SetEnvironmentVariable("SteamGameId", null);
                Environment.SetEnvironmentVariable("SteamOverlayGameId", null);

                int session = Process.GetCurrentProcess().SessionId;
                bool localClient = false;
                foreach (Process client in Process.GetProcessesByName("steam"))
                {
                    using (client)
                    {
                        try { if (client.SessionId == session) localClient = true; }
                        catch (InvalidOperationException) { }
                    }
                }
                if (!localClient)
                {
                    Console.WriteLine("ERROR Open Steam on this Windows desktop, sign in and retry. AppID " + id);
                    return 3;
                }
                int result = SteamAPI_InitFlat(error);
                if (result != 0)
                {
                    bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
                    Console.WriteLine("ERROR AppID " + id + " (" + result + ") " +
                        (Marshal.PtrToStringAnsi(error) ?? "").Replace('\r', ' ').Replace('\n', ' ') +
                        (elevated ? " Close SingleBoostr and reopen normally without administrator privileges." :
                        " Start Steam normally under the same Windows user. Launch this game from Steam once, exit it, then retry."));
                    return 3;
                }
                initialized = true;
                IntPtr user = SteamAPI_SteamUser_v023();
                IntPtr apps = SteamAPI_SteamApps_v009();
                IntPtr utils = SteamAPI_SteamUtils_v011();
                if (user == IntPtr.Zero || apps == IntPtr.Zero || utils == IntPtr.Zero)
                {
                    Console.WriteLine("ERROR Steam interfaces unavailable (AppID " + id + ")");
                    return 4;
                }
                using (var parent = Process.GetProcessById(parentId))
                {
                    bool ready = false;
                    while (!parent.HasExited)
                    {
                        string reason = Check(
                            delegate { return parent.HasExited ? "Parent closed" : Probe(user, apps, utils, id, steamId); },
                            delegate { Thread.Sleep(250); });
                        if (reason != null)
                        {
                            Console.WriteLine("ERROR " + reason + " (AppID " + id + ")");
                            return 4;
                        }
                        if (!ready)
                        {
                            Console.WriteLine("READY");
                            Console.Out.Flush();
                            ready = true;
                        }
                        Thread.Sleep(500);
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR " + ex.GetType().Name + ": " + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
                return 6;
            }
            finally
            {
                if (initialized) SteamAPI_Shutdown();
                Marshal.FreeHGlobal(error);
            }
        }
    }
}
