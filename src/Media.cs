using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace Lyrio
{
    // Reads the current song from Spotify. By default from Windows' own media controls (the volume/media
    // flyout): the Spotify app on this PC, no login. With the user's own Spotify app connected, from the
    // Spotify Web API instead (any device), falling back to this PC whenever Spotify can't be asked.
    class Media
    {
        GlobalSystemMediaTransportControlsSessionManager manager;

        // Spotify's session on this PC (other players are ignored).
        async Task<GlobalSystemMediaTransportControlsSession> Session()
        {
            if (manager == null) manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            return manager.GetSessions().FirstOrDefault(s => (s.SourceAppUserModelId ?? "").IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public async Task<string> NowPlayingJson()
        {
            var api = await Spotify.Now();
            if (api != null) return Json(api.Active, api.Title, api.Artist, api.Album, api.Duration, api.Position, api.Playing, api.Uri);
            var session = await Session();
            if (session == null) return "{\"active\":false}";
            var props = await session.TryGetMediaPropertiesAsync();
            var time = session.GetTimelineProperties();
            bool playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            double duration = time.EndTime.TotalMilliseconds;
            double position = time.Position.TotalMilliseconds;
            // Windows only updates the position now and then; move it forward by the time since then.
            if (playing) position += (DateTimeOffset.Now - time.LastUpdatedTime).TotalMilliseconds;
            if (duration > 0) position = Math.Min(position, duration);
            return Json(!string.IsNullOrEmpty(props.Title), props.Title, props.Artist, props.AlbumTitle, (long)duration, (long)Math.Max(0, position), playing, null);
        }

        static string Json(bool active, string title, string artist, string album, long duration, long position, bool playing, string uri)
        {
            // Song history: a song counts once it has played for 30 s (or half of a shorter one), so skipped songs don't.
            if (active && playing && position >= Math.Min(30000, duration > 0 ? duration / 2 : 30000))
                AppData.AddToHistory(title, artist);
            string requestedBy = active ? LiveChat.OnTrack(title, artist, uri, duration, position, playing) : null;
            return AppData.Json.Serialize(new Dictionary<string, object>
            {
                ["active"] = active,
                ["title"] = title,
                ["artist"] = artist,
                ["album"] = album,
                ["duration"] = duration,
                ["position"] = position,
                ["playing"] = playing,
                ["requestedBy"] = requestedBy,
            });
        }

        // Vote skip: Spotify's own "next" when your Spotify app is connected (any device), else the same
        // "next" as the media keys on this PC.
        public async Task SkipNext()
        {
            if (Spotify.Connected && await Spotify.Next()) return;
            var session = await Session();
            if (session != null) await session.TrySkipNextAsync();
        }

        public async Task<(byte[] Bytes, string Type)> Cover()
        {
            if (Spotify.Connected && await Spotify.Cover() is byte[] art) return (art, "image/jpeg");
            var session = await Session();
            if (session == null) return (null, null);
            var props = await session.TryGetMediaPropertiesAsync();
            if (props.Thumbnail == null) return (null, null);
            using (var winStream = await props.Thumbnail.OpenReadAsync())
            using (var stream = winStream.AsStreamForRead())
            using (var ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms);
                string type = string.IsNullOrEmpty(winStream.ContentType) ? "image/jpeg" : winStream.ContentType;   // browsers sniff images anyway
                return (ms.ToArray(), type);
            }
        }
    }
}
