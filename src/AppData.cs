using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Lyrio
{
    // Settings, your own lyric files and the start-with-Windows entry. User data lives in
    // %APPDATA%\Lyrio, outside the app folder, so updating or moving the app never touches it.
    static class AppData
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lyrio");
        public static readonly string LyricsDir = Path.Combine(Dir, "lyrics");
        static readonly string SettingsFile = Path.Combine(Dir, "settings.json");
        static readonly string ProfilesFile = Path.Combine(Dir, "profiles.json");
        static readonly string HistoryFile = Path.Combine(Dir, "history.json");
        static List<Dictionary<string, object>> history = new List<Dictionary<string, object>>();
        static Dictionary<string, object> profiles = new Dictionary<string, object>();
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly object gate = new object();
        static string settingsJson = "{}";
        static int lyricsRev;   // bumped on every save, so open overlays reload their lyrics

        public static int LyricsRev => Volatile.Read(ref lyricsRev);
        public static string SettingsJson { get { lock (gate) return settingsJson; } }

        public static void Init()
        {
            MigrateFromSungline();
            Directory.CreateDirectory(LyricsDir);
            Load();
            if (GetAutostart()) SetAutostart(true);   // keep the entry pointing here if the app was moved
        }

        // Settings, profiles and song history from their files (at start, and after restoring a backup).
        static void Load()
        {
            lock (gate)
            {
                settingsJson = File.Exists(SettingsFile) ? Normalize(File.ReadAllText(SettingsFile)) ?? "{}" : "{}";
                profiles = File.Exists(ProfilesFile) && Normalize(File.ReadAllText(ProfilesFile)) is string p
                    ? (Dictionary<string, object>)Json.DeserializeObject(p) : new Dictionary<string, object>();
                history = new List<Dictionary<string, object>>();
                try { if (File.Exists(HistoryFile)) history = Json.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(HistoryFile)) ?? history; }
                catch (ArgumentException) { }          // a damaged file: start a new list
                catch (InvalidOperationException) { }
            }
        }

        // ---- backup: everything you made in one .zip, to keep or to move to another PC ----
        public static void ExportBackup(string zipPath)
        {
            lock (gate)
            using (var file = File.Create(zipPath))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                void add(string name, string text)
                {
                    using (var w = new StreamWriter(zip.CreateEntry(name).Open(), Utf8)) w.Write(text);
                }
                add("settings.json", settingsJson);
                add("profiles.json", Json.Serialize(profiles));
                add("history.json", Json.Serialize(history));
                foreach (string lrc in Directory.GetFiles(LyricsDir, "*.lrc")) add("lyrics/" + Path.GetFileName(lrc), File.ReadAllText(lrc));
            }
        }

        // Puts a backup back: settings, profiles and history are replaced, lyric files are added (same name: replaced).
        // Returns how many lyric files came back. Anything that isn't one of those files is left alone.
        public static int ImportBackup(string zipPath)
        {
            int lyrics = 0;
            using (var zip = new ZipArchive(File.OpenRead(zipPath), ZipArchiveMode.Read))
            {
                string read(string name)
                {
                    var e = zip.GetEntry(name);
                    if (e == null) return null;
                    using (var r = new StreamReader(e.Open(), Encoding.UTF8)) return r.ReadToEnd();
                }
                string settings = Normalize(read("settings.json") ?? "");
                if (settings == null) throw new InvalidDataException("That file isn't a Lyrio backup.");
                lock (gate)
                {
                    File.WriteAllText(SettingsFile, settings, Utf8);
                    if (Normalize(read("profiles.json") ?? "") is string p) File.WriteAllText(ProfilesFile, p, Utf8);
                    if (read("history.json") is string h && h.TrimStart().StartsWith("[")) File.WriteAllText(HistoryFile, h, Utf8);
                    Directory.CreateDirectory(LyricsDir);
                    foreach (var e in zip.Entries)
                    {
                        // Only lyrics/<name>.lrc, written by its plain file name: nothing can land outside the folder.
                        string name = Path.GetFileName(e.FullName.Replace('\\', '/'));
                        if (!e.FullName.StartsWith("lyrics/") || !name.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase)
                            || name.IndexOfAny(BadNameChars) >= 0) continue;
                        using (var r = new StreamReader(e.Open(), Encoding.UTF8)) File.WriteAllText(Path.Combine(LyricsDir, name), r.ReadToEnd(), Utf8);
                        lyrics++;
                    }
                }
            }
            Load();
            Interlocked.Increment(ref lyricsRev);
            Program.OnUi(LiveChat.Apply);
            return lyrics;
        }

        // Sungline was this app's earlier (PowerShell) version: bring its settings and lyric files
        // along once, and swap its startup shortcut for Lyrio's own entry.
        static void MigrateFromSungline()
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sungline");
            if (!Directory.Exists(Dir) && Directory.Exists(old))
            {
                Directory.CreateDirectory(LyricsDir);
                string oldSettings = Path.Combine(old, "settings.json");
                if (File.Exists(oldSettings)) File.Copy(oldSettings, SettingsFile);
                string oldLyrics = Path.Combine(old, "lyrics");
                if (Directory.Exists(oldLyrics))
                    foreach (string f in Directory.GetFiles(oldLyrics, "*.lrc"))
                        File.Copy(f, Path.Combine(LyricsDir, Path.GetFileName(f)), false);
            }
            string oldLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Sungline.lnk");
            if (File.Exists(oldLink))
            {
                File.Delete(oldLink);
                SetAutostart(true);
            }
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\AppUserModelId\AmertaNestapa.Sungline", false);
        }

        // ---- settings: one JSON object, saved as the settings page sends it ----
        public static string SaveSettings(string body)
        {
            string json = Normalize(body);
            if (json == null) return null;
            lock (gate)
            {
                settingsJson = json;
                File.WriteAllText(SettingsFile, json, Utf8);
            }
            Program.OnUi(LiveChat.Apply);   // the live chat username or switches may have changed
            return json;
        }

        // "Check for updates" lives with the other settings; on unless switched off.
        public static bool CheckUpdates =>
            !(Json.DeserializeObject(SettingsJson) is Dictionary<string, object> s && s.TryGetValue("checkUpdates", out object v) && v is bool on && !on);

        public static Dictionary<string, object> Settings =>
            Json.DeserializeObject(SettingsJson) as Dictionary<string, object> ?? new Dictionary<string, object>();

        // ---- profiles: named copies of the settings, saved to profiles.json ----
        // An overlay URL with ?profile=Name follows that profile instead of the main settings.
        public static string ProfilesJson { get { lock (gate) return Json.Serialize(profiles); } }

        public static string ProfileSettingsJson(string name)
        {
            lock (gate) return name != null && profiles.TryGetValue(name, out object p) ? Json.Serialize(p) : null;
        }

        public static bool SaveProfile(string name, object settings)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 40 || !(settings is Dictionary<string, object>)) return false;
            lock (gate)
            {
                profiles[name] = settings;
                File.WriteAllText(ProfilesFile, Json.Serialize(profiles), Utf8);
            }
            return true;
        }

        public static void DeleteProfile(string name)
        {
            lock (gate)
            {
                if (name != null && profiles.Remove(name)) File.WriteAllText(ProfilesFile, Json.Serialize(profiles), Utf8);
            }
        }

        // ---- song history: what played, oldest first, the last 1000 songs ----
        public static string HistoryJson { get { lock (gate) return Json.Serialize(history); } }

        public static void AddToHistory(string title, string artist)
        {
            artist = artist ?? "";
            lock (gate)
            {
                var last = history.LastOrDefault();
                if (last != null && last.Get("title") == title && last.Get("artist") == artist) return;
                history.Add(new Dictionary<string, object> { ["time"] = DateTime.Now.ToString("o"), ["title"] = title, ["artist"] = artist });
                if (history.Count > 1000) history.RemoveRange(0, history.Count - 1000);
                File.WriteAllText(HistoryFile, Json.Serialize(history), Utf8);
            }
        }

        public static void ClearHistory()
        {
            lock (gate)
            {
                history.Clear();
                File.Delete(HistoryFile);
            }
        }

        // Returns the object re-serialized, or null when the text isn't a JSON object.
        static string Normalize(string text)
        {
            try { return Json.DeserializeObject(text) is Dictionary<string, object> o ? Json.Serialize(o) : null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        // ---- your own lyric files: lyrics\"Artist - Title.lrc" ----
        static readonly char[] BadNameChars = Path.GetInvalidFileNameChars();
        static string LyricsFile(string name) =>
            Path.Combine(LyricsDir, new string(name.Select(c => BadNameChars.Contains(c) ? '_' : c).ToArray()) + ".lrc");

        public static string ReadLyrics(string artist, string title)
        {
            if (string.IsNullOrEmpty(title)) return null;
            artist = artist ?? "";
            string mainArtist = artist.Split(',')[0].Trim();
            foreach (string name in new[] { $"{artist} - {title}", $"{mainArtist} - {title}", title }.Distinct())
            {
                string file = LyricsFile(name);
                if (File.Exists(file)) return File.ReadAllText(file);
            }
            return null;
        }

        public static string SaveLyrics(string artist, string title, string lrc)
        {
            Directory.CreateDirectory(LyricsDir);
            string file = LyricsFile($"{artist} - {title}");
            File.WriteAllText(file, lrc, Utf8);
            Interlocked.Increment(ref lyricsRev);
            return Path.GetFileName(file);
        }

        public static void OpenLyricsFolder()
        {
            Directory.CreateDirectory(LyricsDir);   // recreate if the user deleted it
            Process.Start("explorer.exe", $"\"{LyricsDir}\"");
        }

        // ---- start with Windows: the user's Run key, no admin needed ----
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool GetAutostart()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key?.GetValue("Lyrio") != null;
        }

        public static void SetAutostart(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (!on) { key.DeleteValue("Lyrio", false); return; }
                string port = Program.Port == Program.DefaultPort ? "" : $" --port {Program.Port}";
                key.SetValue("Lyrio", $"\"{Application.ExecutablePath}\" --autostart{port}");
            }
        }

        public static string InfoJson() => Json.Serialize(new Dictionary<string, object>
        {
            ["version"] = Program.Version,
            ["autostart"] = GetAutostart(),
            ["lyricsDir"] = LyricsDir,
            ["update"] = Updates.LatestVersion == null ? null : new Dictionary<string, object>
            {
                ["version"] = Updates.LatestVersion,
                ["url"] = Updates.LatestUrl,
                ["install"] = Updates.CanInstall,
            },
        });
    }
}
