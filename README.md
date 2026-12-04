<p align="center">
  <img src="docs/banner-dark.png" alt="Lyrio: your music, live on stream.">
</p>

<p align="center"><i>Lyrio, said LEER-ee-oh.</i> No hosting, no API keys, everything stays on your PC.</p>

<p align="center">
  <a href="../../releases/latest"><img src="https://img.shields.io/github/v/release/AmertaNestapa/Lyrio?label=version&color=e89a00" alt="Latest version"></a>
  <a href="../../releases"><img src="https://img.shields.io/github/downloads/AmertaNestapa/Lyrio/total?label=downloads&color=e89a00" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/Spotify-supported-1DB954?logo=spotify&logoColor=white" alt="Spotify supported">
  <a href="../../stargazers"><img src="https://img.shields.io/github/stars/AmertaNestapa/Lyrio?style=flat&logo=github&label=stars&color=e89a00" alt="GitHub stars"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-e89a00" alt="MIT license"></a>
</p>

Lyrio shows the song you're playing on your stream: title, artist, album art and progress in a card you style,
with synced lyrics if you want them. Add it to OBS, TikTok LIVE Studio or Streamlabs as a browser source.

It follows **Spotify** for now. By default it reads the Spotify app on your PC, no setup needed. Connecting
your own Spotify app (free, needs Premium) adds live chat song requests and works with any device. Lyrics come
from your own `.lrc` files, [LRCLIB](https://lrclib.net) and NetEase Cloud Music.

<table>
  <tr>
    <td width="50%"><img src="docs/preview-1.png" alt="Style page with the vertical layout and its cover size slider, in the live preview"><br><sub>Four layouts, including vertical for 9:16 streams</sub></td>
    <td width="50%"><img src="docs/preview-2.png" alt="The theme store, trying the Headline theme in the preview"><br><sub>65 themes to try before your stream sees them</sub></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/preview-3.png" alt="Lyrics page with synced lyrics and the sakura effect in the preview"><br><sub>Synced lyrics, found automatically</sub></td>
    <td width="50%"><img src="docs/preview-4.png" alt="Song info page with a round album cover that spins like a record, in the preview"><br><sub>Album art that spins like a record, and more</sub></td>
  </tr>
</table>

> **Tested so far:** the Spotify desktop app with TikTok LIVE Studio. OBS and Streamlabs should work the same
> way but haven't been tested yet. If you try one, please open an issue saying how it went.

## Features

- **Now playing**: four layouts (card, compact row, lyrics only, vertical for 9:16), smooth song changes, a
  clear paused look and a "No music playing" card when Spotify is closed. It can also hide itself instead
- **Theme store**: 65 looks, from calm to wow. Try one in the preview first, apply it with one click
- **Your own style**: colors, gradients, neon frames, a spinning record cover, seven fonts, an accent color
  picked from the album art, and effects (snow, sakura, rain, aurora, Christmas, Halloween and more)
- **A real visualizer** that moves with the music your PC plays
- **Synced lyrics**, line by line or word by word, matched by title, artist and length so a different version
  never shows the wrong words. A **lyrics editor** to time your own, with **translations** under each line
- **Profiles**: save looks for different setups, each with its own URL
- **Song history** per stream, ready to copy into your stream description
- **Live chat (beta)**: viewers request songs with `!sr`, take back their own with `!wrongsong` and vote skip
  with `!skip`, from TikTok, YouTube or Twitch. Requests wait in your list, where you reorder, approve or play
  them right away, with limits for song length, explicit songs and how often one viewer asks. Needs your own
  Spotify app: each request goes to Spotify's queue just before its turn and plays by itself. You sign in for
  TikTok and YouTube on their own page, and Lyrio never posts in your chat
- A small Windows app: installer, tray icon, optional start with Windows, one-click updates and a backup .zip

## Requirements

- Windows 10 or 11. Nothing else to install (.NET Framework 4.8 and WebView2 come with Windows)
- **Spotify** (Free or Premium) in the desktop app on the same PC
- A streaming app that can show a web page as a source

### Spotify: two ways

| | Spotify on this PC (default) | Your own Spotify app (optional) |
|---|---|---|
| Setup | none | about 5 minutes, once |
| Spotify plan | Free or Premium | **Premium** (Spotify's rule) |
| Follows | the Spotify app on this PC | your account on any device |
| Live chat | not available | song requests and vote skip |

To connect your own app (the same steps are in Settings → App → *Music service* → **Advanced**):

1. In the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard), press **Create app**. Name
   and description can be anything.
2. Add the Redirect URI `http://127.0.0.1:8585/callback`, tick **Web API**, and save.
3. Copy the **Client ID** into Lyrio and press **Connect**, then allow Lyrio on Spotify's page.

Lyrio only asks to read what's playing and, for live chat, to add to your queue and skip. It signs in with
PKCE (no secret) and keeps the sign-in encrypted for your Windows user. **Disconnect** removes it.

## Getting started

1. Download **`LyrioSetup-X.Y.Z.exe`** from [Releases](../../releases) and run it (no admin needed). Or unzip
   `Lyrio-vX.Y.Z.zip` anywhere and run `Lyrio.exe`. If Windows warns about an unknown publisher, choose
   **More info → Run anyway**.
2. Add a browser source (OBS, Streamlabs: *Browser*; TikTok LIVE Studio: *Link*) with this URL:

   ```
   http://localtest.me:8585/
   ```

3. Set the source size to the **Source size** shown in the settings (about **600 × 250** for the default card).

The tray icon opens the settings again. Closing the window keeps Lyrio running; quit from the tray icon.

**URL doesn't load?** `localtest.me` always points to your own PC, but some routers and DNS filters block it.
Use `http://127.0.0.1:8585/` instead (works in every app), or `http://localhost:8585/` (not in TikTok LIVE
Studio).

## Your data stays on your PC

Lyrio has no server and no account, and collects nothing. Settings, lyric files and sign-ins stay in
`%APPDATA%\Lyrio` and `%LOCALAPPDATA%\Lyrio`. Only this leaves your PC:

| Goes to | What | When |
|---|---|---|
| LRCLIB, NetEase | title, artist, album and length | looking up lyrics |
| GitHub | a check for a newer release, twice a day | update check (can be turned off) |
| Spotify | what's playing, cover art, song requests | only with your own Spotify app |
| TikTok, YouTube, Twitch | a visit to your live page (signed in as you on TikTok and YouTube) | only if you use live chat |

## Troubleshooting

- **"Port 8585 is already in use"**: close the other app, or start Lyrio with another port
  (`Lyrio.exe --port 9000`) and use that port in the URLs.
- **Nothing shows up**: play a song first. Without your own Spotify app, it must play in the Spotify desktop
  app on this PC (not the web player or your phone).
- **Live chat says "Waiting for you to go live" while you're live**: press **Check now**.
- **Signed in but no channel name**: Lyrio couldn't read your account (a YouTube account needs a channel with a
  handle). Sign out and sign in again.
- **Nothing happens on `!sr`**: check that *Song requests* is on and *Pause requests* is off. With *Approve each
  request* on, it waits at the top of the Requests list for you. The list also says when a song was left out
  (too long, explicit) or Spotify couldn't queue it (Spotify must be playing on one of your devices).
- **A request isn't in Spotify's queue yet**: that's on purpose. Lyrio adds it about 15 seconds before the
  current song ends, so you can still reorder it. Keep the overlay open in your streaming app.
- **Connecting to Spotify fails**: the Redirect URI must match the one in the settings exactly, **Web API** must
  be ticked, and the app's owner needs Premium.
- **Lyrics a bit early or late**: adjust *Timing* in Settings → Lyrics.
- **No lyrics**: nobody has synced this song yet. Make your own in Settings → Lyrics → **Open editor**.

## Credits

Made by **AmertaNestapa**. Lyrics from [LRCLIB](https://lrclib.net), with
[NetEase Cloud Music](https://music.163.com) as a backup.

Lyrio is not affiliated with or endorsed by Spotify, TikTok, YouTube, Twitch, OBS or Streamlabs.

## License

[MIT](LICENSE)
