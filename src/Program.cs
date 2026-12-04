using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Lyrio
{
    // Lyrio: a tray app that serves the overlay on http://localhost:<port>/ for OBS, TikTok LIVE Studio
    // and friends, plus a settings window. Started from Windows' startup list it stays in the tray.
    static class Program
    {
        public const int DefaultPort = 8585;
        public static int Port = DefaultPort;
        public static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);
        public static string OverlayUrl => $"http://localtest.me:{Port}/";

        static NotifyIcon tray;
        static SettingsWindow window;
        static SynchronizationContext ui;

        [STAThread]
        static void Main(string[] args)
        {
            int i = Array.IndexOf(args, "--port");
            if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int port)) Port = port;
            bool quietStart = args.Contains("--autostart");

            using (var mutex = new Mutex(true, "Lyrio.SingleInstance", out bool first))
            {
                if (!first)
                {
                    // Already running: ask that copy to show its window instead of starting twice.
                    try
                    {
                        using (var wc = new WebClient())
                        {
                            wc.Headers[HttpRequestHeader.ContentType] = "application/json";
                            wc.UploadString($"http://127.0.0.1:{Port}/api/show", "{}");
                        }
                    }
                    catch (WebException) { }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ui = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(ui);

                AppData.Init();
                var media = new Media();
                LiveChat.Media = media;
                var server = new HttpServer(Port, media);
                try
                {
                    server.Start();
                }
                catch (SocketException)
                {
                    MessageBox.Show($"Port {Port} is already in use.\nClose the app that uses it (an older Sungline, for example) and start Lyrio again.",
                        "Lyrio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                BuildTray();
                LiveChat.Apply();
                if (!quietStart) ShowSettings();
                _ = Updates.Loop();

                // Installers and Windows updates close running apps through the session-end messages:
                // quit right away instead of making them wait, and come back (quietly, in the tray)
                // when they restart us. Crashes and hangs don't trigger a restart (flags 1 | 2).
                SystemEvents.SessionEnded += (s, e) => OnUi(Quit);
                RegisterApplicationRestart("--autostart" + (Port == DefaultPort ? "" : $" --port {Port}"), 1 | 2);
                Application.Run();
                tray.Visible = false;
            }
        }

        public static void OnUi(Action action) => ui.Post(_ => action(), null);

        public static System.Threading.Tasks.Task<T> OnUiAsync<T>(Func<T> work)
        {
            var done = new System.Threading.Tasks.TaskCompletionSource<T>();
            ui.Post(_ => { try { done.SetResult(work()); } catch (Exception e) { done.SetException(e); } }, null);
            return done.Task;
        }

        // Backup from the settings page: Windows' own save/open dialog picks the file. Returns {ok, message}.
        public static string BackupDialog(bool export)
        {
            string result(bool ok, string message) => AppData.Json.Serialize(new System.Collections.Generic.Dictionary<string, object> { ["ok"] = ok, ["message"] = message });
            var owner = window != null && !window.IsDisposed ? window : null;
            try
            {
                if (export)
                {
                    using (var d = new SaveFileDialog { Title = "Save a Lyrio backup", Filter = "Lyrio backup (*.zip)|*.zip", FileName = $"Lyrio backup {DateTime.Now:yyyy-MM-dd}.zip" })
                    {
                        if (d.ShowDialog(owner) != DialogResult.OK) return result(false, "");
                        AppData.ExportBackup(d.FileName);
                        return result(true, $"Saved {System.IO.Path.GetFileName(d.FileName)}");
                    }
                }
                using (var d = new OpenFileDialog { Title = "Restore a Lyrio backup", Filter = "Lyrio backup (*.zip)|*.zip" })
                {
                    if (d.ShowDialog(owner) != DialogResult.OK) return result(false, "");
                    int lyrics = AppData.ImportBackup(d.FileName);
                    return result(true, $"Restored, with {lyrics} lyric file{(lyrics == 1 ? "" : "s")}");
                }
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException || e is System.IO.InvalidDataException)
            {
                return result(false, e.Message);
            }
        }

        public static void ShowSettings() => OnUi(() =>
        {
            if (window == null || window.IsDisposed) window = new SettingsWindow($"http://localhost:{Port}/settings");
            window.ShowAndFocus();
        });

        public static Icon AppIcon(Size size) => new Icon(WebAssets.Open("assets/icon.ico"), size);

        // A newer release exists: say so once, and keep a menu entry that installs it (or, for a copy from
        // the zip, opens its download page).
        public static void NotifyUpdate(string version, string url) => OnUi(() =>
        {
            bool install = Updates.CanInstall;
            async void act()
            {
                if (!install) { System.Diagnostics.Process.Start(url); return; }
                tray.ShowBalloonTip(4000, $"Updating to Lyrio {version}", "Downloading. Lyrio restarts by itself when it's done.", ToolTipIcon.None);
                string error = await Updates.Install();
                if (error != null) tray.ShowBalloonTip(8000, "Lyrio couldn't update", error, ToolTipIcon.Warning);
            }
            var item = new ToolStripMenuItem(install ? $"Install Lyrio {version}" : $"Update available: Lyrio {version}") { Font = new Font(tray.ContextMenuStrip.Font, FontStyle.Bold) };
            item.Click += (s, e) => act();
            tray.ContextMenuStrip.Items.Insert(0, item);
            tray.ContextMenuStrip.Items.Insert(1, new ToolStripSeparator());
            tray.BalloonTipClicked += (s, e) => { if (tray.BalloonTipTitle.EndsWith("is available")) act(); };
            tray.ShowBalloonTip(8000, $"Lyrio {version} is available", install ? "Click to install it." : "Click to open the download page.", ToolTipIcon.None);
        });

        static void BuildTray()
        {
            tray = new NotifyIcon { Icon = AppIcon(SystemInformation.SmallIconSize), Text = $"Lyrio {Version}", Visible = true };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Settings", null, (s, e) => ShowSettings());
            menu.Items.Add("Copy overlay URL", null, (s, e) => Clipboard.SetText(OverlayUrl));
            menu.Items.Add("Open lyrics folder", null, (s, e) => AppData.OpenLyricsFolder());
            var autostart = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
            autostart.Click += (s, e) => AppData.SetAutostart(autostart.Checked);
            menu.Opening += (s, e) => autostart.Checked = AppData.GetAutostart();
            menu.Items.Add(autostart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => Quit());
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterApplicationRestart(string commandLine, int flags);

        static void Quit()
        {
            if (window != null && !window.IsDisposed) window.Close();
            LiveChat.Stop();
            tray.Visible = false;
            Application.Exit();
        }
    }
}
