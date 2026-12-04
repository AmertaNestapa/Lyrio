using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Lyrio
{
    // Live chat (beta): song requests (!sr) and vote skip (!skip) from your live chat on TikTok, YouTube and Twitch.
    // Needs your own Spotify app connected (and Spotify Premium): a request is looked up on Spotify and added to
    // Spotify's queue, so it plays by itself, and vote skip skips on Spotify. Without it, live chat stays off,
    // since a request nobody plays is no use. Nothing is ever posted in the chat. Twitch has an open chat any app may read. TikTok and YouTube
    // don't, so Lyrio opens your live page in a hidden browser window and reads the chat the way the website
    // shows it; that part can stop working whenever those sites change.
    static class LiveChat
    {
        // A request goes Find -> (Approve, if you approve by hand) -> Waiting -> Sent -> plays and leaves the list.
        // Apps can only add to Spotify's queue, not remove or reorder, so requests wait in Lyrio's own list
        // (where you can reorder, approve, remove or play them now) and each one goes to Spotify's queue only
        // shortly before the current song ends. One is in Spotify's queue at a time.
        enum State { Find, Approve, Waiting, Sent }
        class Request { public int Id; public string User, Viewer, Query, Uri; public State State; public DateTime SentAt; }   // Viewer: who it is, User: the name shown
        static int nextId;
        static DateTime sendAfter;   // after Spotify refused a song, wait a moment before asking again
        const int SendBeforeEnd = 15000;   // ms before the current song ends
        static readonly Dictionary<string, DateTime> lastAsked = new Dictionary<string, DateTime>();   // cooldown per viewer

        static readonly object gate = new object();
        static readonly List<Request> queue = new List<Request>();
        static readonly HashSet<string> skipVotes = new HashSet<string>();
        static string trackKey = "", requestedBy, layout = "row";
        static bool requestsOn, skipOn, paused, approve, noExplicit;
        static int maxMinutes, cooldown;   // 0 = no limit / no wait
        static string problem;   // why the last request didn't make it into Spotify's queue, for the settings page

        // Live chat works only with Spotify ready to take requests: your own app connected, with the queue permission.
        static bool Ready => Spotify.Connected && Spotify.CanQueue;
        static int votesNeeded = 5, perViewer = 1;
        static string[] blocked = new string[0];
        public static Media Media;

        // Each site's live page, the domains it may use, where you sign in, and which cookies mean you're signed in.
        // Plus how a name on that site looks, and how to read which account is signed in.
        const string TikTokName = @"^[A-Za-z0-9._]{2,24}$", YouTubeName = @"^[A-Za-z0-9._-]{3,30}$";
        static readonly WebChat tiktok = new WebChat("TikTok", name => $"https://www.tiktok.com/@{name}/live", TikTokWatcher,
            new[] { "tiktok.com" }, "https://www.tiktok.com/login",
            "https://www.tiktok.com", new[] { "sessionid" }, new[] { "https://www.tiktok.com" }, TikTokName, TikTokAccount);
        static readonly WebChat youtube = new WebChat("YouTube", name => $"https://www.youtube.com/@{name}/live", YouTubeWatcher,
            new[] { "youtube.com", "google.com" }, "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F",
            "https://www.youtube.com", new[] { "SAPISID", "__Secure-3PAPISID", "LOGIN_INFO" },
            new[] { "https://www.youtube.com", "https://accounts.google.com", "https://www.google.com" }, YouTubeName, YouTubeAccount);
        static readonly TwitchChat twitch = new TwitchChat();

        // The account you signed in with on TikTok and YouTube, read from the site after sign-in. It is the channel
        // live chat follows there (there's nothing to type); signing out clears it.
        // Saved in %APPDATA%\Lyrio\accounts.json: just the two names.
        static readonly string AccountsFile = Path.Combine(AppData.Dir, "accounts.json");

        static LiveChat()
        {
            try
            {
                if (File.Exists(AccountsFile) && AppData.Json.DeserializeObject(File.ReadAllText(AccountsFile)) is Dictionary<string, object> a)
                {
                    tiktok.Account = Name(a.Get("tiktok"), TikTokName);
                    youtube.Account = Name(a.Get("youtube"), YouTubeName);
                }
            }
            catch (Exception) { }
        }

        static void SaveAccounts()
        {
            try
            {
                File.WriteAllText(AccountsFile, AppData.Json.Serialize(new Dictionary<string, object> { ["tiktok"] = tiktok.Account, ["youtube"] = youtube.Account }),
                    new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        // Read the settings and connect, reconnect or disconnect each platform to match. Runs on the UI thread.
        public static void Apply()
        {
            var s = AppData.Settings;
            requestsOn = s.TryGetValue("liveRequests", out object r) && r is bool rOn && rOn;
            skipOn = s.TryGetValue("liveSkip", out object k) && k is bool kOn && kOn;
            votesNeeded = s.TryGetValue("liveSkipVotes", out object v) && v is int n ? Math.Max(2, Math.Min(50, n)) : 5;
            layout = s.Get("liveLayout") == "side" ? "side" : "row";
            paused = s.TryGetValue("livePaused", out object p) && p is bool pOn && pOn;
            perViewer = s.TryGetValue("livePerViewer", out object pv) && pv is int pvn ? Math.Max(1, Math.Min(5, pvn)) : 1;
            approve = s.TryGetValue("liveApprove", out object ap) && ap is bool apOn && apOn;
            noExplicit = s.TryGetValue("liveNoExplicit", out object ne) && ne is bool neOn && neOn;
            maxMinutes = s.TryGetValue("liveMaxMinutes", out object mm) && mm is int mmn ? Math.Max(0, Math.Min(20, mmn)) : 0;
            cooldown = s.TryGetValue("liveCooldown", out object cd) && cd is int cdn ? Math.Max(0, Math.Min(600, cdn)) : 0;
            if (!approve) lock (gate) foreach (var q in queue) if (q.State == State.Approve) q.State = State.Waiting;   // switched off: all approved
            blocked = (s.Get("liveBlocked") ?? "").Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(Norm).Where(w => w.Length > 0).Distinct().ToArray();
            bool on = (requestsOn || skipOn) && Ready;
            // TikTok and YouTube: only the account you signed in with, so the channel is always really yours.
            tiktok.Follow(on ? tiktok.Account : "");
            youtube.Follow(on ? youtube.Account : "");
            twitch.Follow(on ? Name(s.Get("liveTwitch"), @"^[A-Za-z0-9_]{3,25}$").ToLowerInvariant() : "");
        }

        static string Name(string value, string pattern)
        {
            string name = (value ?? "").Trim().TrimStart('@');
            return Regex.IsMatch(name, pattern) ? name : "";
        }

        public static void Stop()
        {
            tiktok.Follow("");
            youtube.Follow("");
            twitch.Follow("");
        }

        // who: the name shown. viewer: who it really is, as unique as the platform's chat lets Lyrio tell
        // ("tiktok:" TikTok's user id, else name + profile picture; "youtube:" name as the chat shows it; "twitch:" login).
        // Requests per viewer, the wait between requests and !wrongsong go by viewer.
        public static void Command(string who, string text, string viewer)
        {
            var parts = text.Trim().Split(new[] { ' ' }, 2);
            string cmd = parts[0].ToLowerInvariant(), rest = parts.Length > 1 ? parts[1].Trim() : "";
            if (!Ready) return;
            if (requestsOn && cmd == "!wrongsong")
            {
                // Takes back this viewer's own latest request, never anyone else's, as long as it isn't in Spotify's
                // queue yet. They may ask again right away (it's a correction), so their wait is reset too.
                lock (gate)
                {
                    var mine = queue.LastOrDefault(q => q.Viewer == viewer && q.State != State.Sent);
                    if (mine != null) { queue.Remove(mine); lastAsked.Remove(viewer); }
                }
                return;
            }
            if (requestsOn && !paused && (cmd == "!sr" || cmd == "!request") && rest.Length >= 2)
            {
                // Your rules: blocked words (matched without spaces or punctuation, so "b.a.d" counts as "bad"),
                // open requests per viewer, the wait between one viewer's requests, no repeats, 30 at most.
                string query = Norm(rest);
                if (blocked.Any(w => query.Contains(w) || Norm(who).Contains(w))) return;
                var req = new Request { User = who, Viewer = viewer, Query = rest.Length > 80 ? rest.Substring(0, 80) : rest };
                lock (gate)
                {
                    if (queue.Count >= 30 || queue.Count(q => q.Viewer == viewer) >= perViewer || queue.Any(q => Norm(q.Query) == query)) return;
                    if (cooldown > 0 && lastAsked.TryGetValue(viewer, out DateTime at) && (DateTime.UtcNow - at).TotalSeconds < cooldown) return;
                    lastAsked[viewer] = DateTime.UtcNow;
                    req.Id = ++nextId;
                    queue.Add(req);
                }
                _ = Find(req);
            }
            else if (skipOn && cmd == "!skip")
            {
                bool skip;
                lock (gate)
                {
                    skipVotes.Add(who);   // each viewer counts once per song
                    skip = skipVotes.Count >= votesNeeded;
                    if (skip) skipVotes.Clear();
                }
                if (skip && Media != null) _ = Media.SkipNext();
            }
        }

        // Finds the request on Spotify. The song found is checked against your rules too: blocked words (a request
        // can be worded to dodge them), explicit, length, and a song already asked for isn't added twice. A song
        // left out for being explicit or too long, or not found, is dropped, and the settings page says why.
        static async Task Find(Request req)
        {
            string asked = req.Query;
            var found = await Spotify.Search(asked);
            if (found == null) { Drop(req, $"Spotify didn't find \u201c{asked}\u201d."); return; }
            string name = Norm(found.Title + " " + found.Artist), text = $"{found.Title} \u2014 {found.Artist}";
            if (text.Length > 80) text = text.Substring(0, 80);
            lock (gate)
            {
                if (!queue.Contains(req)) return;   // removed in the meantime
                if (blocked.Any(w => name.Contains(w)) || queue.Any(q => q != req && q.Uri == found.Uri)) { queue.Remove(req); return; }
                if (noExplicit && found.Explicit) { Drop(req, $"Left out \u201c{text}\u201d: it's marked explicit."); return; }
                if (maxMinutes > 0 && found.Duration > maxMinutes * 60000L) { Drop(req, $"Left out \u201c{text}\u201d: longer than {maxMinutes} min."); return; }
                req.Query = text;
                req.Uri = found.Uri;
                req.State = approve ? State.Approve : State.Waiting;
                problem = null;
            }
        }

        static void Drop(Request req, string why)
        {
            lock (gate) { queue.Remove(req); problem = why; }
        }

        // Puts a request in Spotify's queue. Now: also skips to it (it plays right after anything you added to
        // Spotify's queue yourself, since apps can't reorder that queue).
        static async Task Send(Request req, bool now)
        {
            bool queued = await Spotify.Queue(req.Uri), ok = queued && (!now || await Spotify.Next());
            lock (gate)
            {
                if (ok) { problem = null; return; }
                if (!queued && req.State == State.Sent) req.State = State.Waiting;   // queued but not skipped to: it still plays next
                sendAfter = DateTime.UtcNow.AddSeconds(10);
                problem = "Spotify didn't take the next request. Is Spotify playing on one of your devices?";
            }
        }

        // Called with every now-playing read. A new song resets the skip votes, and if a viewer asked for it, takes
        // their request off the list. Near the end of a song, the next request goes to Spotify's queue.
        // Returns who requested the song that's playing.
        public static string OnTrack(string title, string artist, string uri, long duration, long position, bool playing)
        {
            Request next = null;
            string by;
            lock (gate)
            {
                string key = title + "\u0000" + artist;
                if (key != trackKey)
                {
                    trackKey = key;
                    skipVotes.Clear();
                    // Spotify's song id when known (your own Spotify app), else the title.
                    string t = Norm(Regex.Replace(title ?? "", @"\s*[\(\[][^\)\]]*[\)\]]|\s+-\s+.*$", ""));
                    var hit = uri != null ? queue.FirstOrDefault(q => q.Uri == uri) : t.Length < 2 ? null : queue.FirstOrDefault(q =>
                    {
                        if (q.State == State.Find) return false;
                        string n = Norm(q.Query);
                        return n.Length >= 3 && (n.Contains(t) || t.Contains(n));
                    });
                    if (hit != null) queue.Remove(hit);
                    requestedBy = hit?.User;
                }
                // ponytail: a sent song that never plays (you cleared Spotify's queue) is given up after 10 minutes.
                queue.RemoveAll(q => q.State == State.Sent && DateTime.UtcNow - q.SentAt > TimeSpan.FromMinutes(10));
                if (playing && duration > 0 && duration - position <= SendBeforeEnd && DateTime.UtcNow >= sendAfter && !queue.Any(q => q.State == State.Sent))
                {
                    next = queue.FirstOrDefault(q => q.State == State.Waiting);
                    if (next != null) { next.State = State.Sent; next.SentAt = DateTime.UtcNow; }
                }
                by = requestedBy;
            }
            if (next != null) _ = Send(next, false);
            return by;
        }

        static string Norm(string s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        static Dictionary<string, object> Platform(string name, string status, bool? signedIn = null, string account = null) =>
            new Dictionary<string, object> { ["name"] = name, ["status"] = name == "" ? "off" : status, ["signedIn"] = signedIn, ["account"] = account };

        // Signed in as: known from the cookies once the hidden page has looked, else from the saved account.
        static Dictionary<string, object> Platform(WebChat chat)
        {
            var p = Platform(chat.Name, chat.Status, chat.SignedIn ?? (chat.Account != "" ? true : (bool?)null), chat.Account == "" ? null : chat.Account);
            p["reading"] = chat.Reading;   // finding out which account is signed in
            return p;
        }

        public static string StateJson()
        {
            lock (gate) return AppData.Json.Serialize(new Dictionary<string, object>
            {
                ["on"] = (requestsOn || skipOn) && Ready,
                // "ready", or what's missing: "connect" (your own Spotify app) or "reconnect" (connected before Lyrio
                // asked for the queue permission).
                ["spotify"] = Ready ? "ready" : Spotify.Connected ? "reconnect" : "connect",
                ["problem"] = problem,
                ["requestsOn"] = requestsOn,
                ["paused"] = paused,
                ["layout"] = layout,
                // In playing order: the one in Spotify's queue first, then the ones waiting. "approve": waiting for your OK.
                ["requests"] = queue.Where(q => q.State == State.Sent).Concat(queue.Where(q => q.State == State.Waiting)).Select(Item).ToList(),
                ["approve"] = queue.Where(q => q.State == State.Approve).Select(Item).ToList(),
                ["requestedBy"] = requestedBy,
                ["skip"] = new Dictionary<string, object> { ["on"] = skipOn, ["votes"] = skipVotes.Count, ["needed"] = votesNeeded },
                ["platforms"] = new Dictionary<string, object>
                {
                    ["tiktok"] = Platform(tiktok),
                    ["youtube"] = Platform(youtube),
                    ["twitch"] = Platform(twitch.Name, twitch.Status),
                },
            });
        }

        static Dictionary<string, object> Item(Request q) =>
            new Dictionary<string, object> { ["id"] = q.Id, ["user"] = q.User, ["query"] = q.Query, ["sent"] = q.State == State.Sent };

        // From the settings page, by request id: {remove}, {approve}, {play} (now), {move, before} (before = id, or 0
        // for the end), {clear: true}, {refresh: true}, {signin: "tiktok"|"youtube"}, {signout: ...}.
        public static void Edit(Dictionary<string, object> body)
        {
            Request play = null;
            lock (gate)
            {
                Request byId(string key) => body.TryGetValue(key, out object v) && v is int id ? queue.FirstOrDefault(q => q.Id == id && q.State != State.Find) : null;
                if (byId("remove") is Request gone) queue.Remove(gone);
                if (byId("approve") is Request ok && ok.State == State.Approve) ok.State = State.Waiting;
                if (byId("move") is Request moved && moved.State != State.Sent)
                {
                    var before = byId("before");
                    if (before != moved && before?.State != State.Sent)
                    {
                        queue.Remove(moved);
                        queue.Insert(before == null ? queue.Count : queue.IndexOf(before), moved);
                    }
                }
                // Play now: not while another request is already in Spotify's queue (it would play first).
                if (byId("play") is Request pick && pick.State != State.Sent)
                {
                    if (queue.Any(q => q.State == State.Sent)) problem = "Wait until the request in Spotify's queue plays, then try again.";
                    else { pick.State = State.Sent; pick.SentAt = DateTime.UtcNow; queue.Remove(pick); queue.Insert(0, pick); play = pick; }
                }
                if (body.TryGetValue("clear", out object c) && c is bool all && all) queue.Clear();
            }
            if (play != null) _ = Send(play, true);
            if (body.TryGetValue("refresh", out object rf) && rf is bool now && now) Program.OnUi(Refresh);
            string platform(string key) => body.Get(key) is string p && (p == "tiktok" || p == "youtube") ? p : null;
            if (platform("signin") is string inTo) Program.OnUi(() => SignIn(inTo));
            if (platform("signout") is string outOf) Program.OnUi(() => SignOut(outOf));
        }

        // ---------------- TikTok and YouTube: the live page in a hidden browser window ----------------

        // Runs inside the TikTok page. Sends chat lines that start with "!" and whether the chat is there.
        // A message box counts as new when its text changes (TikTok both adds boxes and reuses them).
        // Messages already on screen when the chat appears are history, not commands, so they're skipped.
        const string TikTokWatcher = @"(() => {
  if (location.hostname !== 'www.tiktok.com') return;
  const send = m => window.chrome.webview.postMessage(JSON.stringify(m));
  const sigs = new WeakMap();
  let ready = false, queued = false;
  const scan = () => {
    queued = false;
    for (const msg of document.querySelectorAll('[data-e2e=""chat-message""]')) {
      const text = msg.innerText;
      if (sigs.get(msg) === text) continue;
      sigs.set(msg, text);
      if (!ready) continue;
      const name = (msg.querySelector('[data-e2e=""message-owner-name""]')?.textContent || '').trim();
      const line = text.split('\n').map(s => s.trim()).find(s => s.startsWith('!'));
      // Who sent it: the name shown can be anyone's, so Lyrio uses TikTok's own user id, read from the message the
      // page keeps behind each chat line. If TikTok changes that, the profile picture's file id at least tells two
      // viewers with the same name apart.
      let uid = '', f = msg[Object.keys(msg).find(k => k.startsWith('__reactFiber')) || ''];
      for (let d = 0; f && d < 8 && !uid; d++, f = f.return) {
        const u = f.memoizedProps?.message?.payload?.user;
        if (u) uid = String(u.id_str || u.id || '');
      }
      if (!/^\d{5,25}$/.test(uid)) uid = '';
      const pic = ((msg.querySelector('img')?.getAttribute('src') || '').match(/\/([0-9a-f]{16,})~/) || [])[1] || '';
      if (name && line) send({ type: 'chat', user: name.slice(0, 40), text: line.slice(0, 120), uid, pic });
    }
  };
  new MutationObserver(() => { if (!queued) { queued = true; setTimeout(scan, 150); } })
    .observe(document, { childList: true, subtree: true, characterData: true });
  // Live or not: TikTok keeps an (empty) chat panel and an 'is LIVE' title even when you aren't, so the page
  // data decides: status 2 is live, 4 is ended, and it must be this account's room, not a suggested one.
  // Once live, the 'LIVE has ended' notice (the page is asked for in English) means it's over.
  // (This script runs before the page loads, so the data is read once it's there.) Until it's decided, and while
  // a live room's chat is still loading, nothing is sent, so the settings page says 'Connecting', not 'Waiting'.
  // The page data is from when the page loaded, so while you aren't live TikTok's own room info is asked every
  // 10 s, and the page reloads the moment you go live (instead of at Lyrio's next look a minute later).
  const user = decodeURIComponent(location.pathname.split('/')[1] || '').replace(/^@/, ''), name = user.toLowerCase();
  const t0 = Date.now();
  let roomLive = null, sent = null, sentAt = 0, asked = 0;
  const status = live => {
    if (live === sent && Date.now() - sentAt < 3000) return;
    send({ type: 'status', live });
    sent = live; sentAt = Date.now();
  };
  setInterval(() => {
    document.querySelectorAll('video').forEach(v => { if (v.getAttribute('src')) { v.pause(); v.removeAttribute('src'); v.load(); } });
    const data = document.getElementById('SIGI_STATE');
    if (roomLive === null && data) {
      try {
        const u = JSON.parse(data.textContent).LiveRoom.liveRoomUserInfo;
        roomLive = u.liveRoom.status === 2 && String(u.user.uniqueId).toLowerCase() === name;
      } catch { roomLive = false; }
    }
    if (roomLive === null && Date.now() - t0 > 15000) roomLive = false;   // no page data at all
    if (roomLive === null) return;
    if (roomLive && /LIVE has ended/i.test(document.body?.innerText || '')) roomLive = false;
    const chat = roomLive && document.querySelector('[data-e2e=""live-chat-container""]');
    if (chat && !ready) { scan(); ready = true; }
    if (!chat) ready = false;
    if (chat) return status(true);
    if (roomLive && Date.now() - t0 < 20000) return;   // live: the chat is still loading
    status(false);
    if (Date.now() - asked < 10000) return;
    asked = Date.now();
    fetch('/api-live/user/room/?aid=1988&sourceType=54&uniqueId=' + encodeURIComponent(user), { credentials: 'include' })
      .then(r => r.json()).then(j => { if (j?.data?.liveRoom?.status === 2) location.reload(); }).catch(() => {});
  }, 1000);
})();";

        // Runs inside YouTube. On the channel's /live page: if the channel is live, open that stream's chat
        // (the popout page, chat only). There, switch from 'Top chat' to 'Live chat' so no message is
        // filtered out, then read it like the TikTok one.
        const string YouTubeWatcher = @"(() => {
  if (location.hostname !== 'www.youtube.com') return;
  const send = m => window.chrome.webview.postMessage(JSON.stringify(m));
  const t0 = Date.now();
  if (location.pathname !== '/live_chat') {
    // Decided as soon as the page's data is there. Not live: the same page is asked for again every 15 s (only
    // its start is read: a channel page, or a stream and whether it's live now), and reloads once you are.
    const isLive = async () => {
      const reader = (await fetch(location.pathname, { credentials: 'include', cache: 'no-store' })).body.getReader();
      const text = new TextDecoder();
      let html = '';
      try {
        while (html.length < 4e6) {
          const { done, value } = await reader.read();
          if (done) return false;
          html += text.decode(value, { stream: true });
          if (/rel=""canonical"" href=""https:\/\/www\.youtube\.com\/(channel|@)/.test(html)) return false;
          const m = /""isLiveNow"":(true|false)/.exec(html);
          if (m) return m[1] === 'true';
        }
      } finally { reader.cancel().catch(() => {}); }
      return false;
    };
    let decided = false, sentAt = 0, asked = 0;
    const timer = setInterval(() => {
      if (!decided) {
        const canon = document.querySelector('link[rel=""canonical""]')?.href || '';
        const id = (canon.match(/[?&]v=([\w-]{11})/) || [])[1];
        if (id && /""isLiveNow"":true/.test(document.documentElement.innerHTML)) {
          clearInterval(timer);
          return location.replace('https://www.youtube.com/live_chat?is_popout=1&v=' + id);
        }
        if (document.readyState !== 'complete' && Date.now() - t0 < 15000) return;   // still loading
        decided = true;
      }
      if (Date.now() - sentAt >= 3000) { send({ type: 'status', live: false }); sentAt = Date.now(); }
      if (Date.now() - asked < 15000) return;
      asked = Date.now();
      isLive().then(yes => { if (yes) location.reload(); }).catch(() => {});
    }, 1000);
    return;
  }
  const sigs = new WeakMap();
  let ready = false, queued = false, all = false;
  const scan = () => {
    queued = false;
    for (const msg of document.querySelectorAll('yt-live-chat-text-message-renderer')) {
      const text = (msg.querySelector('#message')?.textContent || '').trim();
      const sig = msg.id + '|' + text;
      if (sigs.get(msg) === sig) continue;
      sigs.set(msg, sig);
      if (!ready || !text.startsWith('!')) continue;
      const name = (msg.querySelector('#author-name')?.textContent || '').trim();
      if (name) send({ type: 'chat', user: name.slice(0, 40), text: text.slice(0, 120) });
    }
  };
  new MutationObserver(() => { if (!queued) { queued = true; setTimeout(scan, 150); } })
    .observe(document, { childList: true, subtree: true, characterData: true });
  setInterval(() => {
    if (!all) {
      const item = [...document.querySelectorAll('tp-yt-paper-listbox a')].find(a => /live chat/i.test(a.innerText));
      if (item) { item.click(); all = true; }
      else document.querySelector('#view-selector #label, #view-selector yt-dropdown-menu')?.click();
    }
    const over = /live event has ended|live stream has ended|chat is disabled/i.test(document.body.innerText);
    const chat = !over && document.querySelector('yt-live-chat-item-list-renderer');
    if (chat && all && !ready) { scan(); ready = true; }
    if (!chat) ready = false;
    if (chat || over || Date.now() - t0 > 20000) send({ type: 'status', live: !!chat });   // not while the chat loads
  }, 3000);
})();";

        // Run in the site's own page, again and again until they return a name: which account is signed in.
        // TikTok: the page data, else the Profile link, else TikTok's own account info. YouTube: the account
        // menu (what the avatar button opens), asked for the way youtube.com asks for it.
        const string TikTokAccount = @"(() => {
  const ok = s => typeof s === 'string' && /^[A-Za-z0-9._]{2,24}$/.test(s) ? s : '';
  try {
    const u = JSON.parse(document.getElementById('__UNIVERSAL_DATA_FOR_REHYDRATION__').textContent).__DEFAULT_SCOPE__['webapp.app-context'].user;
    if (ok(u && u.uniqueId)) return u.uniqueId;
  } catch {}
  const m = /^\/@([^/?#]+)/.exec(document.querySelector('a[data-e2e=""nav-profile""]')?.getAttribute('href') || '');
  if (m && ok(decodeURIComponent(m[1]))) return decodeURIComponent(m[1]);
  if (!window.__lyrioAsked) {
    window.__lyrioAsked = true;
    fetch('/passport/web/account/info/?aid=1988', { credentials: 'include' }).then(r => r.json())
      .then(j => { window.__lyrioName = ok(j && j.data && j.data.username); }).catch(() => {});
  }
  return window.__lyrioName || '';
})()";

        const string YouTubeAccount = @"(() => {
  if (!window.__lyrioAsked && window.ytcfg && ytcfg.get('INNERTUBE_CONTEXT')) {
    window.__lyrioAsked = true;
    (async () => {
      const sid = (document.cookie.match(/(?:^|;\s*)SAPISID=([^;]+)/) || [])[1];
      if (!sid) return;
      const ts = Math.floor(Date.now() / 1000);
      const sha = await crypto.subtle.digest('SHA-1', new TextEncoder().encode(ts + ' ' + sid + ' ' + location.origin));
      const hex = [...new Uint8Array(sha)].map(b => b.toString(16).padStart(2, '0')).join('');
      const r = await fetch('/youtubei/v1/account/account_menu?prettyPrint=false', {
        method: 'POST', credentials: 'include',
        headers: { 'Content-Type': 'application/json', 'Authorization': 'SAPISIDHASH ' + ts + '_' + hex, 'X-Origin': location.origin, 'X-Goog-AuthUser': '0' },
        body: JSON.stringify({ context: ytcfg.get('INNERTUBE_CONTEXT') }),
      });
      const m = /""channelHandle"":\{[^}]*?""(?:simpleText|text)"":""@([^""]+)""/.exec(await r.text());
      window.__lyrioName = m ? m[1] : '';
    })().catch(() => {});
  }
  return window.__lyrioName || '';
})()";

        class HiddenForm : Form
        {
            protected override CreateParams CreateParams
            {
                get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }   // tool window: not in Alt+Tab
            }
        }

        // One browser profile for live chat, shared by the hidden chat pages and the sign-in windows, so a sign-in
        // is what the hidden page uses. It lives only on this PC, in %LOCALAPPDATA%\Lyrio\WebView2-chat.
        static Task<CoreWebView2Environment> profile;
        static Task<CoreWebView2Environment> Profile()
        {
            if (profile == null || profile.IsFaulted)
            {
                // Keep hidden pages awake and silent; pages in English (the "has ended" notices are matched in English).
                var options = new CoreWebView2EnvironmentOptions("--mute-audio --disable-background-timer-throttling " +
                    "--disable-renderer-backgrounding --disable-backgrounding-occluded-windows") { Language = "en-US" };
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lyrio", "WebView2-chat");
                profile = CoreWebView2Environment.CreateAsync(null, data, options);
            }
            return profile;
        }

        // Is this address on one of these sites (the site itself or a subdomain)?
        static bool OnSite(string address, string[] sites)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri u)) return false;
            if (u.Scheme != "https") return u.Scheme == "about" || u.Scheme == "data";
            return sites.Any(s => u.Host == s || u.Host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));
        }

        public static void Refresh() { tiktok.Refresh(); youtube.Refresh(); twitch.Refresh(); }
        public static void SignIn(string platform) => (platform == "youtube" ? youtube : tiktok).SignIn();
        public static void SignOut(string platform) => _ = (platform == "youtube" ? youtube : tiktok).SignOut();

        // A browser page nobody sees, in the live chat profile. Dispose its form (page.FindForm()) when done.
        static async Task<WebView2> HiddenPage()
        {
            var form = new HiddenForm
            {
                ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                Location = new Point(-32000, -32000), Size = new Size(480, 760),
            };
            var web = new WebView2 { Dock = DockStyle.Fill };
            form.Controls.Add(web);
            form.Show();
            try { await web.EnsureCoreWebView2Async(await Profile()); }
            catch (Exception) { form.Dispose(); throw; }
            return web;
        }

        class WebChat
        {
            readonly string title, signInUrl, sessionUrl, pattern, accountScript;
            readonly string[] sites, sessionCookies, signOutUrls;
            readonly Func<string, string> url;
            readonly string watcher;
            Form host, signIn;
            CoreWebView2 core;
            string start;
            System.Windows.Forms.Timer retry;
            public string Name = "", Status = "off";
            public bool? SignedIn;   // null: not checked yet
            public string Account = "";   // the account signed in here, "" if not known
            public bool Reading;

            public WebChat(string title, Func<string, string> url, string watcher, string[] sites, string signInUrl,
                string sessionUrl, string[] sessionCookies, string[] signOutUrls, string pattern, string accountScript)
            {
                this.title = title; this.url = url; this.watcher = watcher; this.sites = sites; this.signInUrl = signInUrl;
                this.sessionUrl = sessionUrl; this.sessionCookies = sessionCookies; this.signOutUrls = signOutUrls;
                this.pattern = pattern; this.accountScript = accountScript;
            }

            void SetAccount(string name)
            {
                if (name == Account) return;
                Account = name;
                SaveAccounts();
                Apply();
            }

            // Reads which account is signed in, from the site itself, in a hidden page of the same browser profile.
            // Lyrio reads only the account name. Not found (the site changed, or a YouTube account without a
            // channel): no channel; signing in again tries again.
            async Task ReadAccount()
            {
                if (Reading) return;
                Reading = true;
                WebView2 web = null;
                try
                {
                    web = await HiddenPage();
                    var page = web.CoreWebView2;
                    page.IsMuted = true;
                    page.Settings.AreDevToolsEnabled = false;
                    page.Settings.AreHostObjectsAllowed = false;
                    page.NavigationStarting += (o, a) => { if (!OnSite(a.Uri, sites)) a.Cancel = true; };
                    page.NewWindowRequested += (o, a) => a.Handled = true;
                    page.Navigate(sessionUrl + "/");
                    for (int i = 0; i < 40; i++)   // up to 20 s
                    {
                        await Task.Delay(500);
                        string found = "";
                        try { found = Name(AppData.Json.DeserializeObject(await page.ExecuteScriptAsync(accountScript)) as string, pattern); }
                        catch (Exception) { }   // the page is still loading
                        if (found != "") { SetAccount(found); break; }
                    }
                }
                catch (Exception) { }
                finally
                {
                    web?.FindForm()?.Dispose();
                    Reading = false;
                }
            }

            public void Follow(string name)
            {
                if (string.Equals(name, Name, StringComparison.OrdinalIgnoreCase) && (host != null || name == "")) return;
                retry?.Dispose();
                retry = null;
                host?.Dispose();
                host = null;
                core = null;
                Name = name;
                Status = "off";
                if (name != "") Start();
            }

            // "Check now": look at the live page again instead of waiting for the next minute.
            public void Refresh()
            {
                if (core == null || start == null) return;
                Status = "connecting";
                core.Navigate(start);
            }

            async Task<bool> HasSession(CoreWebView2 web)
            {
                var cookies = await web.CookieManager.GetCookiesAsync(sessionUrl);
                return cookies.Any(c => sessionCookies.Contains(c.Name) && c.Value.Length > 0);
            }

            // Sign in on the platform's own page, in a window of its own. Lyrio puts nothing into that page and never
            // sees what you type; the address bar shows where you are. It closes once the sign-in is there.
            public async void SignIn()
            {
                if (signIn != null && !signIn.IsDisposed) { signIn.Activate(); return; }
                var form = new Form
                {
                    Text = $"Sign in to {title} · Lyrio", Size = new Size(520, 780), StartPosition = FormStartPosition.CenterScreen,
                    Icon = Program.AppIcon(new Size(32, 32)), BackColor = Color.FromArgb(15, 14, 13),
                };
                var bar = new Label
                {
                    Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 10, 0),
                    BackColor = Color.FromArgb(28, 26, 24), ForeColor = Color.FromArgb(220, 214, 205), Font = new Font("Segoe UI", 9.5f),
                };
                var web = new WebView2 { Dock = DockStyle.Fill };
                form.Controls.Add(web);
                form.Controls.Add(bar);
                web.BringToFront();   // the page fills what the address bar leaves
                signIn = form;
                var watch = new System.Windows.Forms.Timer { Interval = 1500 };
                form.FormClosed += (o, a) => { watch.Dispose(); signIn = null; };
                form.Show();
                try
                {
                    await web.EnsureCoreWebView2Async(await Profile());
                    if (form.IsDisposed) return;
                    var page = web.CoreWebView2;
                    page.Settings.AreDevToolsEnabled = false;
                    page.Settings.AreHostObjectsAllowed = false;
                    page.Settings.IsWebMessageEnabled = false;
                    page.SourceChanged += (o, a) => bar.Text = Uri.TryCreate(page.Source, UriKind.Absolute, out Uri u) ? $"{u.Scheme}://{u.Host}" : "";
                    page.NewWindowRequested += (o, a) => { a.Handled = true; page.Navigate(a.Uri); };   // sign-in pop-ups open here
                    page.Navigate(signInUrl);
                    bool checking = false;
                    watch.Tick += async (o, a) =>
                    {
                        if (checking || form.IsDisposed) return;
                        checking = true;
                        try
                        {
                            if (await HasSession(page))
                            {
                                watch.Stop();
                                SignedIn = true;
                                form.Close();
                                Refresh();   // the hidden page now reads as you
                                _ = ReadAccount();   // and follows your own channel
                            }
                        }
                        catch (Exception) { }
                        checking = false;
                    };
                    watch.Start();
                }
                catch (Exception) { if (!form.IsDisposed) bar.Text = "Couldn't open the sign-in page."; }
            }

            // Removes this platform's sign-in cookies from Lyrio's browser profile. Your account elsewhere isn't touched.
            public async Task SignOut()
            {
                WebView2 temp = null;
                try
                {
                    var page = core;
                    if (page == null)
                    {
                        temp = await HiddenPage();
                        page = temp.CoreWebView2;
                    }
                    foreach (string site in signOutUrls)
                        foreach (var cookie in await page.CookieManager.GetCookiesAsync(site))
                            page.CookieManager.DeleteCookie(cookie);
                    SignedIn = false;
                    SetAccount("");   // and no channel there until you sign in again
                    Refresh();
                }
                catch (Exception) { }
                finally { temp?.FindForm()?.Dispose(); }
            }

            async void Start()
            {
                Status = "connecting";
                var form = new HiddenForm
                {
                    ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-32000, -32000), Size = new Size(480, 760),
                };
                var web = new WebView2 { Dock = DockStyle.Fill };
                form.Controls.Add(web);
                host = form;
                form.Show();
                try
                {
                    await web.EnsureCoreWebView2Async(await Profile());
                    if (host != form) return;   // stopped meanwhile
                    var core = web.CoreWebView2;
                    this.core = core;
                    core.IsMuted = true;
                    core.Settings.AreDevToolsEnabled = false;
                    core.Settings.AreHostObjectsAllowed = false;
                    // The hidden page stays on its own platform: anything that tries to take it elsewhere is stopped.
                    core.NavigationStarting += (o, a) => { if (!OnSite(a.Uri, sites)) a.Cancel = true; };
                    SignedIn = await HasSession(core);
                    if (SignedIn == false && Account != "") { SetAccount(""); if (host != form) return; }   // the sign-in ran out
                    // Chat is text: skip video streams and pictures.
                    core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Media);
                    core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Image);
                    core.AddWebResourceRequestedFilter("*://pull-*", CoreWebView2WebResourceContext.All);
                    core.AddWebResourceRequestedFilter("*googlevideo.com/videoplayback*", CoreWebView2WebResourceContext.All);
                    core.WebResourceRequested += (o, a) => a.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                    core.NewWindowRequested += (o, a) => a.Handled = true;
                    core.WebMessageReceived += (o, a) => OnMessage(a.TryGetWebMessageAsString());
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(watcher);
                    start = url(Name);
                    core.Navigate(start);
                    // Not live yet, or the stream ended: look again every minute.
                    retry = new System.Windows.Forms.Timer { Interval = 60000 };
                    retry.Tick += (o, a) => { if (Status != "live") core.Navigate(start); };
                    retry.Start();
                }
                catch (Exception)
                {
                    Status = "error";
                }
            }

            void OnMessage(string json)
            {
                if (!(AppData.Json.DeserializeObject(json ?? "null") is Dictionary<string, object> m)) return;
                if (m.Get("type") == "status") Status = m.TryGetValue("live", out object l) && l is bool live && live ? "live" : "waiting";
                else if (m.Get("type") == "chat" && m.Get("user") is string who && who != "")
                    Command(who, m.Get("text") ?? "", title.ToLowerInvariant() + ":" +
                        (m.Get("uid") is string uid && uid != "" ? "id " + uid : who + "\n" + (m.Get("pic") ?? "")));
            }
        }

        // ---------------- Twitch: its public chat, read anonymously ----------------
        class TwitchChat
        {
            CancellationTokenSource cts;
            public string Name = "", Status = "off";

            // "Check now": reconnect at once if the chat isn't connected (instead of after the 5 s wait).
            public void Refresh()
            {
                if (Name == "" || Status == "live") return;
                cts?.Cancel();
                cts = new CancellationTokenSource();
                _ = Run(Name, cts.Token);
            }

            public void Follow(string channel)
            {
                if (channel == Name) return;
                cts?.Cancel();
                cts = null;
                Name = channel;
                Status = "off";
                if (channel == "")
                    return;
                cts = new CancellationTokenSource();
                _ = Run(channel, cts.Token);
            }

            async Task Run(string channel, CancellationToken stop)
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        using (var ws = new ClientWebSocket())
                        {
                            Status = "connecting";
                            await ws.ConnectAsync(new Uri("wss://irc-ws.chat.twitch.tv:443"), stop);
                            async Task send(string line)
                            {
                                byte[] b = Encoding.UTF8.GetBytes(line + "\r\n");
                                await ws.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, stop);
                            }
                            // "justinfan" + a number is Twitch's read-only guest login.
                            await send("CAP REQ :twitch.tv/tags");
                            await send("PASS SCHMOOPIIE");
                            await send("NICK justinfan" + new Random().Next(10000, 99999));
                            await send("JOIN #" + channel);
                            var buffer = new byte[16384];
                            var message = new MemoryStream();
                            while (ws.State == WebSocketState.Open)
                            {
                                var r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), stop);
                                if (r.MessageType == WebSocketMessageType.Close) break;
                                message.Write(buffer, 0, r.Count);
                                if (!r.EndOfMessage) continue;
                                string text = Encoding.UTF8.GetString(message.ToArray());
                                message.SetLength(0);
                                foreach (string line in text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                                {
                                    if (line.StartsWith("PING")) await send("PONG" + line.Substring(4));
                                    else if (line.Contains(" 366 ")) Status = "live";   // end of the channel's name list: we're in
                                    else Chat(line, channel);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception) { }
                    if (stop.IsCancellationRequested) return;
                    Status = "connecting";
                    try { await Task.Delay(5000, stop); } catch (OperationCanceledException) { return; }
                }
            }

            // "@display-name=Ana;... :ana!ana@ana.tmi.twitch.tv PRIVMSG #channel :!sr some song"
            static void Chat(string line, string channel)
            {
                string marker = " PRIVMSG #" + channel + " :";
                int at = line.IndexOf(marker, StringComparison.Ordinal);
                if (at < 0) return;
                string text = line.Substring(at + marker.Length);
                if (!text.StartsWith("!")) return;
                string who = Regex.Match(line, @"(?:^@|;)display-name=([^; ]+)").Groups[1].Value;
                if (who == "") who = Regex.Match(line, @":([^! ]+)!").Groups[1].Value;
                string login = Regex.Match(line, @":([^! ]+)!").Groups[1].Value.ToLowerInvariant();
                if (who != "") Command(who.Length > 40 ? who.Substring(0, 40) : who, text.Length > 120 ? text.Substring(0, 120) : text, "twitch:" + (login != "" ? login : who.ToLowerInvariant()));
            }
        }
    }
}
