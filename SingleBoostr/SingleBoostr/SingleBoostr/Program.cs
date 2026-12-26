using System;
using System.IO;
using System.Windows.Forms;
namespace SingleBoostr {
    static class Program {
        internal static bool Smoke;
        internal static void Fail(Exception ex) {
            if (Smoke) { Environment.Exit(3); return; }
            MessageBox.Show(ex.GetBaseException().Message, "SingleBoostr 3.2.1 startup or runtime error");
        }
        [STAThread]
        static void Main(string[] args) {
            Smoke = args.Length == 1 && args[0] == "--smoke-test";
            try {
                var folder = Smoke ? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) :
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SingleBoostr","Repair321");
                Directory.CreateDirectory(folder);
                Directory.SetCurrentDirectory(folder);
                Application.ThreadException += (o,e) => Fail(e.Exception);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new MainForm()) {
                    var test = new Timer { Interval = 2500 };
                    if (Smoke) {
                        test.Tick += (o,e) => { test.Stop(); Environment.ExitCode = form.Visible && form.TestRestartTimer() ? 0 : 4; form.Close(); };
                        form.Shown += (o,e) => test.Start();
                    }
                    Application.Run(form);
                }
            } catch(Exception e) { Fail(e); Environment.ExitCode=1; }
        }
    }
}