using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Lyrio
{
    // Optional: reads Spotify through the user's own Spotify app (the Web API), so Lyrio also follows Spotify
    // playing on a phone, a console or another PC, and live chat song requests go straight into Spotify's queue.
    // Sign-in is Spotify's own page with PKCE: Lyrio only needs the app's Client ID (no secret), never sees the
    // password, and asks to read what's playing and to add to the queue / skip (for song requests and vote skip).
    // The refresh token is stored encrypted for this Windows user (DPAPI) and never leaves Lyrio.exe.
    static class Spotify
    {
        const string Scopes = "user-read-currently-playing user-read-playback-state user-modify-playback-state";
        const string ControlScope = "user-modify-playback-state";
        static readonly string TokenFile = Path.Combine(AppData.Dir, "spotify.token");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Lyrio Spotify token");
        static readonly object gate = new object();
        static readonly SemaphoreSlim reading = new SemaphoreSlim(1, 1);

        static string accessToken, pendingState, pendingVerifier, pendingClient, lastError, grantedScope;
        static bool exchanging;   // between Spotify sending the browser back and the sign-in being saved
        static DateTime accessExpires, pendingUntil, retryAfter, readAt;
        static Track last;
        static string coverUrl, savedClient;
        static bool savedLoaded;
        static byte[] coverBytes;

        public class Track
        {
            public bool Active, Playing;
            public string Title, Artist, Album, Image, Uri;
            public long Duration, Position;
            public Track Copy() => (Track)MemberwiseClone();
        }

        public static string RedirectUri => $"http://127.0.0.1:{Program.Port}/callback";

        // A Spotify Client ID is 32 hex characters; anything else is ignored.
        public static string ClientId
        {
            get
            {
                string id = (AppData.Settings.Get("spotifyClientId") ?? "").Trim();
                return Regex.IsMatch(id, "^[0-9a-fA-F]{32}$") ? id.ToLowerInvariant() : null;
            }
        }

        // Connected = a saved sign-in that belongs to the Client ID in the settings.
        public static bool Connected => ClientId != null && SavedClient() == ClientId;

        public static string StateJson()
        {
            lock (gate) return AppData.Json.Serialize(new Dictionary<string, object>
            {
                ["connected"] = Connected,
                ["clientIdOk"] = ClientId != null,
                ["redirectUri"] = RedirectUri,
                ["error"] = lastError,
                ["waiting"] = exchanging || (pendingState != null && DateTime.UtcNow < pendingUntil),
                ["canQueue"] = CanQueue,
            });
        }

        // Whether the sign-in allows adding to the queue and skipping. A sign-in from before Lyrio asked for
        // that can't; unknown until Spotify says which permissions the sign-in has, so assumed yes until then.
        public static bool CanQueue
        {
            get { lock (gate) return grantedScope == null || grantedScope.Split(' ').Contains(ControlScope); }
        }

        // ---- sign-in ----

        // Opens Spotify's sign-in page in the default browser. Spotify sends the browser back to /callback.
        public static string Connect()
        {
            string client = ClientId;
            if (client == null) return "That doesn't look like a Client ID: it's 32 letters and numbers, from your app's page on the Spotify dashboard.";
            string verifier = Random(48), state = Random(16);
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            lock (gate)
            {
                pendingState = state;
                pendingVerifier = verifier;
                pendingClient = client;
                pendingUntil = DateTime.UtcNow.AddMinutes(10);
                lastError = null;
            }
            Process.Start("https://accounts.spotify.com/authorize?" + Form(
                ("client_id", client), ("response_type", "code"), ("redirect_uri", RedirectUri), ("scope", Scopes),
                ("code_challenge_method", "S256"), ("code_challenge", challenge), ("state", state)));
            return null;
        }

        // GET /callback?code=...&state=... (or ?error=...). Answers with a small page for the browser tab.
        public static async Task<string> Callback(Dictionary<string, string> q)
        {
            string verifier, client;
            lock (gate)
            {
                bool ok = pendingState != null && DateTime.UtcNow < pendingUntil && q.Get("state") == pendingState;
                verifier = pendingVerifier;
                client = pendingClient;
                pendingState = pendingVerifier = pendingClient = null;   // one use only
                if (!ok) return Page("This sign-in link has expired", "Go back to Lyrio and press Connect again.");
                if (q.Get("error") != null)
                {
                    lastError = q.Get("error") == "access_denied" ? "You didn't allow Lyrio on Spotify's page." : "Spotify didn't sign you in. Try again.";
                    return Page("Not connected", lastError);
                }
                exchanging = true;
            }
            try
            {
                var res = await Send("POST", "https://accounts.spotify.com/api/token", Form(
                    ("grant_type", "authorization_code"), ("code", q.Get("code") ?? ""), ("redirect_uri", RedirectUri),
                    ("client_id", client), ("code_verifier", verifier)), null);
                var token = Parse(res.Body);
                if (res.Status != 200 || token?.Get("access_token") == null || token.Get("refresh_token") == null)
                {
                    lock (gate) lastError = "Spotify refused the sign-in. Check that the Redirect URI in your Spotify app is exactly " + RedirectUri;
                    return Page("Not connected", lastError);
                }
                lock (gate)
                {
                    SaveToken(client, token.Get("refresh_token"));
                    accessToken = token.Get("access_token");
                    accessExpires = DateTime.UtcNow.AddSeconds(Number(token, "expires_in", 3600));
                    grantedScope = token.Get("scope");
                    lastError = null;
                    readAt = DateTime.MinValue;
                }
                Program.OnUi(LiveChat.Apply);   // live chat can start now
                return Page("Lyrio is connected to Spotify", "You can close this tab.");
            }
            finally { lock (gate) exchanging = false; }
        }

        public static void Disconnect()
        {
            lock (gate)
            {
                DeleteToken();
                last = null;
                lastError = null;
            }
            Program.OnUi(LiveChat.Apply);   // live chat stops
        }

        // ---- reading what's playing ----

        // The current song, read at most every 1.5 s (the overlay and the settings page ask more often; in between,
        // the position moves on by the clock). Null when Spotify can't be asked, so Lyrio falls back to this PC.
        public static async Task<Track> Now()
        {
            if (!Connected) return null;
            Track fresh = null;
            if (DateTime.UtcNow - readAt >= TimeSpan.FromMilliseconds(1500) && DateTime.UtcNow >= retryAfter && await reading.WaitAsync(0))
            {
                try { fresh = await Read(); }
                finally { reading.Release(); }
            }
            lock (gate)
            {
                if (fresh != null) { last = fresh; readAt = DateTime.UtcNow; }
                if (last == null) return null;
                var t = last.Copy();
                if (t.Playing) t.Position = Math.Min(t.Duration, t.Position + (long)(DateTime.UtcNow - readAt).TotalMilliseconds);
                return t;
            }
        }

        static async Task<Track> Read()
        {
            string token = await AccessToken();
            if (token == null) return null;
            var res = await Send("GET", "https://api.spotify.com/v1/me/player/currently-playing", null, token);
            if (res.Status == 204) return new Track();   // nothing playing
            if (res.Status == 401) { lock (gate) accessToken = null; return null; }
            if (res.Status == 429)
            {
                lock (gate) retryAfter = DateTime.UtcNow.AddSeconds(Math.Max(1, res.RetryAfter));
                return null;
            }
            var o = Parse(res.Body);
            if (res.Status != 200 || o == null) return null;
            // Music only: a podcast episode or an ad shows as nothing playing.
            if (!(o.TryGetValue("item", out object it) && it is Dictionary<string, object> item) || o.Get("currently_playing_type") != "track")
                return new Track();
            var album = item.TryGetValue("album", out object al) ? al as Dictionary<string, object> : null;
            string image = (album != null && album.TryGetValue("images", out object imgs) && imgs is object[] list ? list : new object[0])
                .OfType<Dictionary<string, object>>().Select(i => i.Get("url")).FirstOrDefault(u => u != null);
            return new Track
            {
                Active = !string.IsNullOrEmpty(item.Get("name")),
                Title = item.Get("name"),
                Artist = string.Join(", ", (item.TryGetValue("artists", out object ar) && ar is object[] artists ? artists : new object[0])
                    .OfType<Dictionary<string, object>>().Select(a => a.Get("name")).Where(n => n != null)),
                Album = album?.Get("name"),
                Image = image,
                Uri = item.Get("uri"),
                Duration = Number(item, "duration_ms", 0),
                Position = Number(o, "progress_ms", 0),
                Playing = o.TryGetValue("is_playing", out object p) && p is bool b && b,
            };
        }

        // Spotify's cover for the current song, downloaded once per song. Only from Spotify's own image server.
        public static async Task<byte[]> Cover()
        {
            string url;
            lock (gate)
            {
                url = last?.Image;
                if (url == null) return null;
                if (url == coverUrl) return coverBytes;
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme != "https" || !uri.Host.EndsWith(".scdn.co")) return null;
            var res = await Send("GET", url, null, null, binary: true);
            if (res.Status != 200) return null;
            lock (gate) { coverUrl = url; coverBytes = res.Bytes; }
            return res.Bytes;
        }

        // ---- song requests and vote skip (need Spotify Premium; Spotify refuses them otherwise) ----

        public class Found { public string Uri, Title, Artist; public long Duration; public bool Explicit; }

        // The best match on Spotify for what a viewer typed, or null.
        public static async Task<Found> Search(string query)
        {
            if (!Connected || string.IsNullOrWhiteSpace(query)) return null;
            string token = await AccessToken();
            if (token == null) return null;
            var res = await Send("GET", "https://api.spotify.com/v1/search?" + Form(("q", query), ("type", "track"), ("limit", "1"), ("market", "from_token")), null, token);
            var o = Parse(res.Body);
            if (res.Status != 200 || !(o?.TryGetValue("tracks", out object tr) == true && tr is Dictionary<string, object> tracks)) return null;
            var item = (tracks.TryGetValue("items", out object its) && its is object[] items ? items : new object[0]).OfType<Dictionary<string, object>>().FirstOrDefault();
            string uri = item?.Get("uri");
            if (uri == null || !Regex.IsMatch(uri, "^spotify:track:[0-9A-Za-z]{22}$")) return null;
            return new Found
            {
                Uri = uri,
                Title = item.Get("name"),
                Artist = string.Join(", ", (item.TryGetValue("artists", out object ar) && ar is object[] artists ? artists : new object[0])
                    .OfType<Dictionary<string, object>>().Select(a => a.Get("name")).Where(n => n != null)),
                Duration = Number(item, "duration_ms", 0),
                Explicit = item.TryGetValue("explicit", out object ex) && ex is bool e && e,
            };
        }

        // Adds a song to Spotify's queue (it plays after the current song and anything queued before it).
        public static Task<bool> Queue(string uri) => Control("https://api.spotify.com/v1/me/player/queue?" + Form(("uri", uri)));

        // Skips to the next song on whichever device Spotify is playing on.
        public static Task<bool> Next() => Control("https://api.spotify.com/v1/me/player/next");

        static async Task<bool> Control(string url)
        {
            if (!Connected || !CanQueue) return false;
            string token = await AccessToken();
            if (token == null) return false;
            var res = await Send("POST", url, null, token);
            if (res.Status == 401) lock (gate) accessToken = null;
            return res.Status >= 200 && res.Status < 300;
        }

        // A fresh access token, renewed with the saved refresh token when it's about to run out.
        static async Task<string> AccessToken()
        {
            string client, refresh;
            lock (gate)
            {
                if (accessToken != null && DateTime.UtcNow < accessExpires.AddMinutes(-1)) return accessToken;
                (client, refresh) = LoadToken();
            }
            if (client == null || refresh == null) return null;
            var res = await Send("POST", "https://accounts.spotify.com/api/token", Form(
                ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", client)), null);
            var token = Parse(res.Body);
            lock (gate)
            {
                string code = token?.Get("error") ?? "";
                if (code == "invalid_grant" || code == "invalid_client")
                {
                    // The sign-in was taken back (removed on spotify.com, or the app was deleted): start over.
                    DeleteToken();
                    lastError = "Spotify ended Lyrio's sign-in. Press Connect to sign in again.";
                    Program.OnUi(LiveChat.Apply);
                    return null;
                }
                if (res.Status == 400 || res.Status == 401)
                {
                    // Anything else may pass: keep the sign-in and try again later. Spotify's code says what went wrong.
                    lastError = "Spotify didn't renew the sign-in" + (Regex.IsMatch(code, "^[a-z_]{1,40}$") ? $" ({code})" : "") + ". Lyrio tries again.";
                    return null;
                }
                if (res.Status != 200 || token?.Get("access_token") == null) return null;
                accessToken = token.Get("access_token");
                accessExpires = DateTime.UtcNow.AddSeconds(Number(token, "expires_in", 3600));
                string scope = token.Get("scope") ?? grantedScope;
                if (scope != grantedScope) { grantedScope = scope; Program.OnUi(LiveChat.Apply); }   // may not allow the queue
                if (token.Get("refresh_token") is string next) SaveToken(client, next);   // Spotify may hand out a new one
                lastError = null;
                return accessToken;
            }
        }

        // ---- the saved sign-in: "clientId\nrefreshToken", encrypted for this Windows user ----

        static void SaveToken(string client, string refresh)
        {
            Directory.CreateDirectory(AppData.Dir);
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(client + "\n" + refresh), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(TokenFile, data);
            savedClient = client;
            savedLoaded = true;
        }

        static (string Client, string Refresh) LoadToken()
        {
            try
            {
                string[] parts = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), Entropy, DataProtectionScope.CurrentUser)).Split('\n');
                return parts.Length == 2 ? (parts[0], parts[1]) : (null, null);
            }
            catch (Exception e) when (e is IOException || e is CryptographicException || e is UnauthorizedAccessException) { return (null, null); }
        }

        // Which Client ID the saved sign-in belongs to, read from disk once and then kept in memory.
        static string SavedClient()
        {
            lock (gate)
            {
                if (!savedLoaded) { savedClient = LoadToken().Client; savedLoaded = true; }
                return savedClient;
            }
        }

        static void DeleteToken()
        {
            try { File.Delete(TokenFile); } catch (IOException) { }
            savedClient = null;
            savedLoaded = true;
            accessToken = null;
            grantedScope = null;
        }

        // ---- helpers ----

        class Result { public int Status; public string Body = ""; public byte[] Bytes; public int RetryAfter; }

        static async Task<Result> Send(string method, string url, string form, string bearer, bool binary = false)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = $"Lyrio {Program.Version}";
            req.Timeout = 10000;
            if (bearer != null) req.Headers[HttpRequestHeader.Authorization] = "Bearer " + bearer;
            try
            {
                if (form == null && method == "POST") req.ContentLength = 0;
                if (form != null)
                {
                    req.ContentType = "application/x-www-form-urlencoded";
                    byte[] body = Encoding.ASCII.GetBytes(form);
                    using (var s = await req.GetRequestStreamAsync()) await s.WriteAsync(body, 0, body.Length);
                }
                var get = req.GetResponseAsync();
                if (await Task.WhenAny(get, Task.Delay(10000)) != get) { req.Abort(); return new Result(); }
                HttpWebResponse res;
                try { res = (HttpWebResponse)await get; }
                catch (WebException e) when (e.Response is HttpWebResponse error) { res = error; }
                using (res)
                using (var ms = new MemoryStream())
                {
                    await res.GetResponseStream().CopyToAsync(ms);
                    int.TryParse(res.Headers["Retry-After"], out int wait);
                    return new Result
                    {
                        Status = (int)res.StatusCode, RetryAfter = wait,
                        Bytes = binary ? ms.ToArray() : null, Body = binary ? "" : Encoding.UTF8.GetString(ms.ToArray()),
                    };
                }
            }
            catch (WebException) { return new Result(); }   // offline, DNS, TLS: try again next time
            catch (IOException) { return new Result(); }
        }

        static Dictionary<string, object> Parse(string json)
        {
            try { return AppData.Json.DeserializeObject(json ?? "") as Dictionary<string, object>; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        static long Number(Dictionary<string, object> d, string key, long fallback)
        {
            if (d == null || !d.TryGetValue(key, out object v) || v == null) return fallback;
            try { return Convert.ToInt64(v); } catch (FormatException) { return fallback; } catch (InvalidCastException) { return fallback; }
        }

        static string Form(params (string Key, string Value)[] pairs) =>
            string.Join("&", pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value ?? "")));

        static string Random(int bytes)
        {
            var b = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Base64Url(b);
        }

        static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // The page the browser tab shows after Spotify's sign-in. Only fixed text, never anything from the URL.
        static string Page(string title, string text) =>
            "<!doctype html><meta charset=utf-8><title>Lyrio</title><body style=\"margin:0;display:grid;place-items:center;height:100vh;" +
            "background:#0f0e0d;color:#f3eee6;font:15px/1.5 'Segoe UI',sans-serif;text-align:center\"><div><h1 style=\"font-size:22px\">" +
            WebUtility.HtmlEncode(title) + "</h1><p style=\"color:#a8a196\">" + WebUtility.HtmlEncode(text) + "</p></div>";
    }
}
