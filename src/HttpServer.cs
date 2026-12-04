using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Lyrio
{
    // A tiny HTTP server on 127.0.0.1 only. Plain TCP instead of HttpListener so it answers any host
    // name (localhost, 127.0.0.1, localtest.me) without admin rights; nothing is reachable from other machines.
    class HttpServer
    {
        readonly TcpListener listener;
        readonly Media media;

        public HttpServer(int port, Media media)
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            this.media = media;
        }

        public void Start()
        {
            listener.Start();
            _ = AcceptLoop();
        }

        async Task AcceptLoop()
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Serve(client));
            }
        }

        async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;   // browsers open idle "preconnect" sockets; don't wait on them forever
                    var stream = new BufferedStream(client.GetStream(), 8192);
                    var request = Request.Read(stream);
                    if (request == null) return;
                    Response response;
                    try { response = await Route(request); }
                    catch (Exception e) { response = Response.Text(e.Message, 500); }
                    response.Write(stream);
                    stream.Flush();
                }
                catch (IOException) { }               // the browser hung up
                catch (ObjectDisposedException) { }
            }
        }

        // DNS rebinding guard: a website can point its own name at 127.0.0.1 and then talk to this server
        // as if it were the same site. Real requests name this PC; anything else is turned away.
        static bool LocalHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string name = host.StartsWith("[") ? host.Substring(0, host.IndexOf(']') + 1) : host.Split(':')[0];
            name = name.ToLowerInvariant();
            return name == "localhost" || name == "127.0.0.1" || name == "[::1]" || name == "localtest.me" || name.EndsWith(".localtest.me");
        }

        async Task<Response> Route(Request r)
        {
            if (!LocalHost(r.Headers.TryGetValue("Host", out string host) ? host : null)) return Response.Text("unknown host", 403);
            switch (r.Path)
            {
                case "/now":
                    string settings = AppData.ProfileSettingsJson(r.QueryParams().Get("profile")) ?? AppData.SettingsJson;
                    return Response.Json($"{{\"track\":{await media.NowPlayingJson()},\"settings\":{settings},\"rev\":{AppData.LyricsRev},\"live\":{LiveChat.StateJson()}}}");

                case "/api/profiles":   // POST {name, settings} saves, {name, delete: true} removes
                    if (r.Method == "POST")
                    {
                        if (!(r.IsJsonPost && r.JsonBody() is Dictionary<string, object> req && req.Get("name") is string profile))
                            return Response.Text("expected JSON {name, settings} or {name, delete}", 400);
                        if (req.TryGetValue("delete", out object del) && del is bool yes && yes) AppData.DeleteProfile(profile);
                        else if (!AppData.SaveProfile(profile, req.TryGetValue("settings", out object s) ? s : null))
                            return Response.Text("a profile needs a name (up to 40 characters) and a settings object", 400);
                    }
                    return Response.Json(AppData.ProfilesJson);

                case "/cover":
                    var cover = await media.Cover();
                    return cover.Bytes == null ? Response.Text("", 404) : new Response { Type = cover.Type, Body = cover.Bytes };

                case "/api/info":
                    return Response.Json(AppData.InfoJson());

                case "/api/lyrics":
                    if (r.Method == "GET")
                    {
                        var q = r.QueryParams();
                        string lrc = AppData.ReadLyrics(q.Get("artist"), q.Get("title"));
                        return lrc == null ? Response.Text("", 204) : Response.Text(lrc);   // 204: the normal "no file" case, not an error
                    }
                    if (r.IsJsonPost && r.JsonBody() is Dictionary<string, object> song && song.Get("title") != null && song.Get("lrc") != null)
                        return Response.Json(AppData.Json.Serialize(new Dictionary<string, object> { ["file"] = AppData.SaveLyrics(song.Get("artist") ?? "", song.Get("title"), song.Get("lrc")) }));
                    return Response.Text("expected JSON {artist, title, lrc}", 400);

                case "/api/settings":
                    if (r.Method == "GET") return Response.Json(AppData.SettingsJson);
                    string saved = r.IsJsonPost ? AppData.SaveSettings(r.Body) : null;
                    return saved != null ? Response.Json(saved) : Response.Text("expected a JSON object", 400);

                case "/api/autostart":
                    if (!(r.IsJsonPost && r.JsonBody() is Dictionary<string, object> a && a.TryGetValue("enabled", out object on) && on is bool enabled))
                        return Response.Text("expected JSON {enabled}", 400);
                    AppData.SetAutostart(enabled);
                    return Response.Json(AppData.InfoJson());

                case "/api/open-lyrics":
                    if (!r.IsJsonPost) return Response.Text("", 400);
                    AppData.OpenLyricsFolder();
                    return Response.Text("", 204);

                case "/api/fetch":   // lyric lookups: names the app to LRCLIB (as it asks) and gets past NetEase's missing CORS
                    if (!Uri.TryCreate(r.QueryParams().Get("url"), UriKind.Absolute, out Uri url) || url.Scheme != "https"
                        || !(url.Host == "lrclib.net" || url.Host == "music.163.com"))
                        return Response.Text("only LRCLIB and NetEase lookups", 400);
                    return await Fetch(url);

                case "/api/backup":   // {action: "export" | "import"}; the file is picked in a Windows dialog
                    if (!(r.IsJsonPost && r.JsonBody() is Dictionary<string, object> backup && (backup.Get("action") == "export" || backup.Get("action") == "import")))
                        return Response.Text("expected JSON {action: export or import}", 400);
                    return Response.Json(await Program.OnUiAsync(() => Program.BackupDialog(backup.Get("action") == "export")));

                case "/api/update":   // install the newer release that the update check found
                    if (!r.IsJsonPost) return Response.Text("", 400);
                    string error = await Updates.Install();
                    return Response.Json(AppData.Json.Serialize(new Dictionary<string, object> { ["ok"] = error == null, ["message"] = error }));

                case "/api/spotify":   // your own Spotify app: state; POST {connect: true} or {disconnect: true}
                    if (r.Method == "POST")
                    {
                        if (!(r.IsJsonPost && r.JsonBody() is Dictionary<string, object> sp)) return Response.Text("expected JSON", 400);
                        bool flag(string key) => sp.TryGetValue(key, out object v) && v is bool b && b;
                        if (flag("disconnect")) Spotify.Disconnect();
                        else if (flag("connect") && Spotify.Connect() is string problem)
                            return Response.Json(AppData.Json.Serialize(new Dictionary<string, object> { ["message"] = problem }));
                    }
                    return Response.Json(Spotify.StateJson());

                case "/callback":   // Spotify's sign-in page sends the browser back here
                    return new Response { Type = "text/html; charset=utf-8", Body = Encoding.UTF8.GetBytes(await Spotify.Callback(r.QueryParams())) };

                case "/api/live":   // live chat state; POST {remove: index} or {clear: true} edits the request list
                    if (r.Method == "POST")
                    {
                        if (!(r.IsJsonPost && r.JsonBody() is Dictionary<string, object> edit)) return Response.Text("expected JSON", 400);
                        LiveChat.Edit(edit);
                    }
                    return Response.Json(LiveChat.StateJson());

                case "/api/levels":   // the visualizer's band levels, asked for many times a second
                    return Response.Json(AudioLevels.Json());

                case "/api/history":   // songs played; POST {} clears the list
                    if (r.Method == "POST")
                    {
                        if (!r.IsJsonPost) return Response.Text("", 400);
                        AppData.ClearHistory();
                    }
                    return Response.Json(AppData.HistoryJson);

                case "/api/show":   // a second Lyrio.exe asks this one to show its window
                    if (!r.IsJsonPost) return Response.Text("", 400);
                    Program.ShowSettings();
                    return Response.Text("", 204);

                default:
                    string name = r.Path == "/" ? "overlay.html" : r.Path == "/settings" ? "settings.html" : r.Path.TrimStart('/');
                    var asset = WebAssets.Get(name);
                    return asset.Bytes == null ? Response.Text("not found", 404) : new Response { Type = asset.Type, Body = asset.Bytes };
            }
        }

        // GET the url as Lyrio (LRCLIB asks apps to name themselves) and hand back its status and body as they are.
        static async Task<Response> Fetch(Uri url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = $"Lyrio {Program.Version} (https://github.com/{Updates.Repo})";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (url.Host == "music.163.com") req.Referer = "https://music.163.com/";
            var get = req.GetResponseAsync();
            if (await Task.WhenAny(get, Task.Delay(10000)) != get)
            {
                req.Abort();
                return Response.Text("timed out", 504);
            }
            HttpWebResponse res;
            try { res = (HttpWebResponse)await get; }
            catch (WebException e) when (e.Response is HttpWebResponse error) { res = error; }   // 404, 429...
            using (res)
            using (var body = new MemoryStream())
            {
                await res.GetResponseStream().CopyToAsync(body);
                return new Response { Status = (int)res.StatusCode, Type = res.ContentType ?? "application/json", Body = body.ToArray() };
            }
        }
    }

    class Request
    {
        public string Method, Path, Query = "", Body = "";
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Only our own pages may write: a JSON content type makes other websites send a CORS
        // preflight first, which this server never answers.
        public bool IsJsonPost => Method == "POST" && Headers.TryGetValue("Content-Type", out string type)
            && type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);

        public object JsonBody()
        {
            try { return AppData.Json.DeserializeObject(Body); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public Dictionary<string, string> QueryParams()
        {
            var q = new Dictionary<string, string>();
            foreach (string pair in Query.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                string key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                q[key] = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            }
            return q;
        }

        // Headers up to the blank line, then exactly Content-Length bytes of body, read as UTF-8.
        public static Request Read(Stream s)
        {
            var head = new MemoryStream();
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0 || head.Length > 16384) return null;
                head.WriteByte((byte)b);
                long n = head.Length;
                if (b == '\n' && n >= 4)
                {
                    byte[] buf = head.GetBuffer();
                    if (buf[n - 2] == '\r' && buf[n - 3] == '\n' && buf[n - 4] == '\r') break;
                }
            }
            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var r = new Request { Method = first[0] };
            int qm = first[1].IndexOf('?');
            r.Path = qm < 0 ? first[1] : first[1].Substring(0, qm);
            if (qm >= 0) r.Query = first[1].Substring(qm + 1);
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) r.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }
            if (r.Headers.TryGetValue("Content-Length", out string lenText) && int.TryParse(lenText, out int len) && len > 0 && len <= 262144)
            {
                var body = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int got = s.Read(body, read, len - read);
                    if (got <= 0) break;
                    read += got;
                }
                r.Body = Encoding.UTF8.GetString(body, 0, read);
            }
            return r;
        }
    }

    class Response
    {
        public int Status = 200;
        public string Type = "text/plain; charset=utf-8";
        public byte[] Body = new byte[0];

        static readonly Dictionary<int, string> Reasons = new Dictionary<int, string>
        {
            [200] = "OK", [204] = "No Content", [400] = "Bad Request", [403] = "Forbidden", [404] = "Not Found", [500] = "Internal Server Error",
        };

        public static Response Text(string text, int status = 200) =>
            new Response { Status = status, Body = Encoding.UTF8.GetBytes(text ?? "") };

        public static Response Json(string json) =>
            new Response { Type = "application/json; charset=utf-8", Body = Encoding.UTF8.GetBytes(json) };

        public void Write(Stream s)
        {
            string head = $"HTTP/1.1 {Status} {(Reasons.TryGetValue(Status, out string reason) ? reason : "Status")}\r\nContent-Type: {Type}\r\nContent-Length: {Body.Length}\r\n" +
                          "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(Body, 0, Body.Length);
        }
    }

    static class Extensions
    {
        public static string Get(this Dictionary<string, string> d, string key) => d.TryGetValue(key, out string v) ? v : null;
        public static string Get(this Dictionary<string, object> d, string key) => d.TryGetValue(key, out object v) ? v as string : null;
    }
}
