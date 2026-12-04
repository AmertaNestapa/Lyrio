using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Lyrio
{
    // The settings page in its own window (WebView2). Closing it frees the browser engine;
    // Lyrio keeps serving the overlay from the tray.
    class SettingsWindow : Form
    {
        static readonly Color Background = Color.FromArgb(15, 14, 13);   // matches the page, so opening never flashes white
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Background };
        readonly string url;

        public SettingsWindow(string url)
        {
            this.url = url;
            Text = "Lyrio";
            Icon = Program.AppIcon(new Size(32, 32));
            BackColor = Background;
            var area = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(1480, area.Width - 80), Math.Min(940, area.Height - 80));
            MinimumSize = new Size(900, 600);
            StartPosition = FormStartPosition.CenterScreen;
            Controls.Add(web);
            Load += async (s, e) =>
            {
                // Keep WebView2's cache with the user data, not next to the exe (which may be read-only).
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lyrio", "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, data);
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                // Links to other sites (LRCLIB, ...) open in the normal browser, not in this window.
                web.CoreWebView2.NewWindowRequested += (o, a) => { a.Handled = true; OpenExternal(a.Uri); };
                // Only Lyrio's own pages load here. The trailing "/" keeps look-alikes such as "localhost:8585.example.com" out.
                string home = url.Substring(0, url.IndexOf("/settings") + 1);
                web.CoreWebView2.NavigationStarting += (o, a) =>
                {
                    if (!a.Uri.StartsWith(home, StringComparison.OrdinalIgnoreCase)) { a.Cancel = true; OpenExternal(a.Uri); }
                };
                web.Source = new Uri(url);
            };
        }

        static void OpenExternal(string uri)
        {
            if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                Process.Start(uri);
        }

        public void ShowAndFocus()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        // Dark title bar to match the page (Windows 10 2004+ / 11; ignored elsewhere).
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
