using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace Lyrio
{
    // Looks for a newer release on GitHub now and then. Sends nothing about you: one request to the
    // public GitHub API. Switch it off in Settings → App → Check for updates.
    static class Updates
    {
        public const string Repo = "AmertaNestapa/Lyrio";   // github.com/<owner>/<repo>, whose Releases are checked

        public static string LatestVersion { get; private set; }
        public static string LatestUrl { get; private set; }
        static string installerUrl;

        // Installed with the installer (not the zip)? Then an update can install itself.
        static bool Installed => System.IO.File.Exists(System.IO.Path.Combine(System.Windows.Forms.Application.StartupPath, "unins000.exe"));
        public static bool CanInstall => installerUrl != null && Installed;

        // The release's LyrioSetup-*.exe, only when it is a download from this repo's own releases.
        static string Installer(Dictionary<string, object> release)
        {
            if (!(release.TryGetValue("assets", out object a) && a is object[] assets)) return null;
            foreach (var asset in assets.OfType<Dictionary<string, object>>())
            {
                string name = asset.Get("name") ?? "", url = asset.Get("browser_download_url") ?? "";
                if (name.StartsWith("LyrioSetup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.Ordinal)) return url;
            }
            return null;
        }

        // Downloads the installer and runs it. It closes Lyrio, updates it in place (settings and lyrics are
        // elsewhere, so they stay) and starts it again. Returns null when it started, or what went wrong.
        public static async Task<string> Install()
        {
            if (!CanInstall) return "This copy of Lyrio wasn't installed with the installer. Download the new version from GitHub.";
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"LyrioSetup-{LatestVersion}.exe");
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Lyrio-update";
                    await wc.DownloadFileTaskAsync(installerUrl, file);
                }
                System.Diagnostics.Process.Start(file, "/SILENT /SUPPRESSMSGBOXES /NORESTART");
                return null;
            }
            catch (WebException) { return "Couldn't download the update. Check your internet connection."; }
            catch (System.ComponentModel.Win32Exception) { return "Windows didn't start the installer."; }
        }

        public static async Task Loop()
        {
            await Task.Delay(TimeSpan.FromSeconds(15));   // let startup finish first
            while (true)
            {
                if (AppData.CheckUpdates) await CheckOnce();
                await Task.Delay(TimeSpan.FromHours(12));
            }
        }

        static async Task CheckOnce()
        {
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Lyrio-update-check";   // GitHub rejects requests without one
                    wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                    string json = await wc.DownloadStringTaskAsync($"https://api.github.com/repos/{Repo}/releases/latest");
                    if (!(AppData.Json.DeserializeObject(json) is Dictionary<string, object> release)) return;
                    string tag = release.Get("tag_name");
                    if (tag == null || !Version.TryParse(tag.TrimStart('v', 'V'), out Version latest)) return;
                    if (latest <= Version.Parse(Program.Version) || latest.ToString() == LatestVersion) return;
                    LatestVersion = latest.ToString();
                    // The link is opened on click, so only a GitHub page is accepted.
                    string page = release.Get("html_url");
                    LatestUrl = page != null && page.StartsWith("https://github.com/", StringComparison.Ordinal) ? page : $"https://github.com/{Repo}/releases/latest";
                    installerUrl = Installer(release);
                    Program.NotifyUpdate(LatestVersion, LatestUrl);
                }
            }
            catch (WebException) { }   // offline, or no release published yet
        }
    }
}
