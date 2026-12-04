// Shared by overlay.html and settings.html.
// Saved settings (settings page) override LYRIO_DEFAULTS; URL parameters override both,
// e.g. ?theme=neon or ?layout=compact.
window.LYRIO_DEFAULTS = Object.freeze({
  layout: 'card',        // card | compact | lyrics
  background: 'blur',    // blur (blurred cover) | solid | gradient | none
  bgColor: '#141416',    // card color (solid, gradient start, and under the blurred cover)
  bgColor2: '#2a1f3d',   // gradient end
  bgOpacity: 1,          // 0.2 - 1
  radius: 22,            // px
  border: 'none',        // none | line | glow
  font: 'sans',          // sans | serif | mono | condensed | hand | script | heavy
  textColor: '#ffffff',
  accent: 'auto',        // 'auto' (from cover) or '#rrggbb'
  accentLyrics: false,   // color the active lyric line with the accent
  textGlow: false,       // soft accent glow on the title and the sung line
  effect: 'none',        // see LYRIO_EFFECTS
  showCover: true,
  artRadius: 12,         // album art corners in px; 36 makes it round
  vCover: 30,            // vertical layout: cover width in % of the card; smaller makes the card shorter
  spin: false,           // round cover that spins like a record while playing
  showProgress: true,
  marquee: true,         // scroll long titles instead of cutting them off
  lyrics: true,
  lines: 3,              // visible lyric lines
  lyricSize: 20,         // px
  karaoke: true,         // word-by-word fill when the lyrics have word timing
  translation: true,     // show translation lines from your own .lrc files (same time stamp twice)
  netease: true,         // when LRCLIB has nothing, also look on NetEase Cloud Music
  offset: 0,             // ms, positive = lyrics show earlier
  hideOnPause: false,
  hideDelay: 10,         // seconds paused before hiding
  checkUpdates: true,    // app only: look for a newer Lyrio on GitHub Releases
  spotifyClientId: '',  // app only: Client ID of the user's own Spotify app (optional), see the Spotify section
  liveRequests: false,   // app only, beta: viewers type !sr song name
  liveSkip: false,       // app only, beta: viewers type !skip
  liveSkipVotes: 5,      // app only, beta: !skip votes that skip the song
  liveLayout: 'row',     // app only, beta: requests in a 'row' under the lyrics or a 'side' list next to them
  livePaused: false,     // app only, beta: stop taking new requests for a while
  livePerViewer: 1,      // app only, beta: open requests one viewer may have
  liveBlocked: '',       // app only, beta: words that block a request, separated by commas or lines
  liveCooldown: 0,       // app only, beta: seconds one viewer waits between requests (0 = no wait)
  liveMaxMinutes: 0,     // app only, beta: longest song a viewer may request, in minutes (0 = any length)
  liveNoExplicit: false, // app only, beta: leave out songs Spotify marks explicit
  liveApprove: false,    // app only, beta: requests wait for your OK before they join the line
  liveTwitch: '',        // app only, beta: the Twitch channel (TikTok and YouTube follow the account you sign in with)
  sourceWidth: 600,      // settings page only: the preview width (the overlay itself fills whatever width its source has)
});

window.LYRIO_FONTS = Object.freeze({
  sans: 'Sans', serif: 'Serif', mono: 'Mono', condensed: 'Condensed', hand: 'Handwritten', script: 'Script', heavy: 'Poster',
});

// Particle effects drawn from a small SVG tile that scrolls (fall / rise) or twinkles in place.
// Built here once so the overlay and the settings page draw exactly the same thing.
(() => {
  const tile = (w, h, body) => `url("data:image/svg+xml,${encodeURIComponent(`<svg xmlns='http://www.w3.org/2000/svg' width='${w}' height='${h}' viewBox='0 0 ${w} ${h}'>${body}</svg>`)}")`;
  const star = (x, y, s) => `M${x} ${y - s}L${x + s * .22} ${y - s * .22}L${x + s} ${y}L${x + s * .22} ${y + s * .22}L${x} ${y + s}L${x - s * .22} ${y + s * .22}L${x - s} ${y}L${x - s * .22} ${y - s * .22}Z`;
  const heart = (x, y, s) => `M${x} ${y + .3 * s}C${x} ${y - .2 * s} ${x - .8 * s} ${y - .3 * s} ${x - .8 * s} ${y + .2 * s}C${x - .8 * s} ${y + .6 * s} ${x} ${y + .9 * s} ${x} ${y + 1.1 * s}C${x} ${y + .9 * s} ${x + .8 * s} ${y + .6 * s} ${x + .8 * s} ${y + .2 * s}C${x + .8 * s} ${y - .3 * s} ${x} ${y - .2 * s} ${x} ${y + .3 * s}Z`;
  const fx = (move, w, h, dur, drift, body) => ({ move, w, h, dur, drift, img: tile(w, h, body) });
  window.LYRIO_FX = Object.freeze({
    stars: fx('twinkle', 150, 110, 2.6, 0, `<g fill='#fff'><path d='${star(18, 20, 4)}'/><path d='${star(96, 14, 2.6)}'/><path d='${star(60, 64, 3.4)}'/><path d='${star(130, 78, 4.4)}'/><path d='${star(28, 92, 2.4)}'/><circle cx='112' cy='40' r='1'/><circle cx='44' cy='40' r='.9'/><circle cx='84' cy='98' r='1'/></g>`),
    sakura: fx('fall', 170, 150, 13, 60, `<g fill='#ff9fbe'><ellipse cx='20' cy='24' rx='5' ry='3' transform='rotate(30 20 24)'/><ellipse cx='110' cy='40' rx='4' ry='2.6' transform='rotate(-25 110 40)' fill='#ffc2d4'/><ellipse cx='64' cy='96' rx='5.5' ry='3.2' transform='rotate(60 64 96)'/><ellipse cx='150' cy='118' rx='4' ry='2.4' transform='rotate(10 150 118)' fill='#ffc2d4'/><ellipse cx='30' cy='138' rx='3.4' ry='2' transform='rotate(-40 30 138)'/></g>`),
    rain: fx('fall', 90, 140, 1.1, -14, `<g stroke='#bcd8ff' stroke-width='1.2' stroke-linecap='round' stroke-opacity='.75'><line x1='12' y1='10' x2='10' y2='26'/><line x1='54' y1='44' x2='52' y2='62'/><line x1='34' y1='92' x2='32' y2='108'/><line x1='78' y1='118' x2='76' y2='134'/><line x1='70' y1='6' x2='68' y2='18'/></g>`),
    hearts: fx('rise', 170, 160, 12, 30, `<g fill='#ff6b8a'><path d='${heart(24, 20, 7)}'/><path d='${heart(120, 52, 5)}' fill='#ff9eb5'/><path d='${heart(70, 104, 8)}'/><path d='${heart(150, 132, 5.5)}' fill='#ffc2d1'/></g>`),
    confetti: fx('fall', 160, 150, 7, 24, `<rect x='14' y='18' width='7' height='3.4' rx='1' fill='#ffd166' transform='rotate(25 17 20)'/><rect x='96' y='30' width='6' height='3' rx='1' fill='#ef476f' transform='rotate(-35 99 31)'/><rect x='56' y='76' width='7' height='3.4' rx='1' fill='#06d6a0' transform='rotate(60 59 78)'/><rect x='132' y='96' width='6' height='3' rx='1' fill='#4cc9f0' transform='rotate(15 135 97)'/><rect x='30' y='124' width='6' height='3' rx='1' fill='#c77dff' transform='rotate(-60 33 125)'/><circle cx='114' cy='134' r='2' fill='#ffd166'/>`),
    bubbles: fx('rise', 160, 170, 10, -20, `<g fill='none' stroke='#dff6ff' stroke-opacity='.7'><circle cx='24' cy='28' r='6'/><circle cx='112' cy='60' r='4'/><circle cx='62' cy='110' r='8'/><circle cx='142' cy='140' r='3.5'/></g><g fill='#fff' fill-opacity='.7'><circle cx='21' cy='25' r='1.4'/><circle cx='58' cy='106' r='1.8'/></g>`),
    fireflies: fx('twinkle', 190, 140, 2.2, 0, `<defs><filter id='g'><feGaussianBlur stdDeviation='2'/></filter></defs><g fill='#eaff8a'><g filter='url(#g)' fill-opacity='.8'><circle cx='26' cy='30' r='4'/><circle cx='124' cy='22' r='3.4'/><circle cx='80' cy='92' r='4.4'/><circle cx='164' cy='116' r='3.6'/></g><circle cx='26' cy='30' r='1.4'/><circle cx='124' cy='22' r='1.2'/><circle cx='80' cy='92' r='1.5'/><circle cx='164' cy='116' r='1.2'/></g>`),
  });
})();

window.LYRIO_EFFECTS = Object.freeze({
  none: 'None', snow: 'Snow', embers: 'Embers', stars: 'Stars', sakura: 'Sakura', rain: 'Rain', hearts: 'Hearts',
  confetti: 'Confetti', bubbles: 'Bubbles', fireflies: 'Fireflies', aurora: 'Aurora', pulse: 'Pulse bars',
  christmas: 'Christmas', halloween: 'Halloween',
});

// Theme catalog, ordered from plain to wow. Every theme sets the same look keys, so switching
// themes never leaves a stray color behind. level: 1 calm, 2 lively, 3 wow.
window.LYRIO_THEME_META = Object.freeze(['name', 'level', 'tags', 'desc']);
window.LYRIO_THEMES = (() => {
  const base = { layout: 'card', background: 'solid', bgColor: '#141416', bgColor2: '#2a1f3d', bgOpacity: 1, radius: 22, border: 'none',
    font: 'sans', textColor: '#ffffff', accent: 'auto', accentLyrics: false, textGlow: false, effect: 'none', lines: 3, lyricSize: 20,
    showCover: true, artRadius: 12, spin: false };
  const T = {};
  const t = (id, name, level, tags, desc, o) => { T[id] = { name, level, tags, desc, ...base, ...o }; };
  const grad = (a, b) => ({ background: 'gradient', bgColor: a, bgColor2: b });

  // ---- calm ----
  t('classic', 'Classic', 1, ['simple'], 'Blurred album art behind white text.', { background: 'blur' });
  t('minimal', 'Minimal', 1, ['simple', 'compact'], 'One small row, nothing else.', { layout: 'compact', bgOpacity: 0.85, radius: 14, accent: '#ffffff', artRadius: 8 });
  t('graphite', 'Graphite', 1, ['simple'], 'Flat dark gray, no frills.', { bgColor: '#1c1c1f', accent: '#ffffff', radius: 12, artRadius: 8 });
  t('frost', 'Frost', 1, ['simple', 'light'], 'Bright white card with dark text.', { bgColor: '#f7f7f8', textColor: '#17171a', accent: '#2563eb', radius: 16, bgOpacity: 0.96 });
  t('paper', 'Paper', 1, ['simple', 'light'], 'Warm paper and a serif face.', { bgColor: '#f4efe6', bgOpacity: 0.96, radius: 10, font: 'serif', textColor: '#1f1b16', accent: '#c2410c', artRadius: 6 });
  t('ink', 'Ink', 1, ['simple', 'retro'], 'Black and white, typewriter feel.', { bgColor: '#0a0a0a', textColor: '#f2f2f2', accent: '#ffffff', font: 'mono', radius: 4, artRadius: 2 });
  t('pill', 'Pill', 1, ['simple', 'compact'], 'A small rounded capsule.', { layout: 'compact', radius: 40, artRadius: 36, bgOpacity: 0.9 });
  t('ghost', 'Ghost', 1, ['simple', 'transparent'], 'No card at all, just shadowed text.', { background: 'none', accent: '#ffffff' });
  t('slate', 'Slate', 1, ['simple'], 'Cool blue-gray.', { bgColor: '#1e2530', textColor: '#e6edf5', accent: '#7dd3fc', radius: 14 });
  t('mocha', 'Mocha', 1, ['simple', 'cozy'], 'Warm coffee brown with a serif.', { bgColor: '#2b211c', textColor: '#f3e9df', accent: '#d4a373', font: 'serif', radius: 16 });
  t('sage', 'Sage', 1, ['simple', 'light', 'nature'], 'Soft green, easy on the eyes.', { bgColor: '#e8efe6', textColor: '#1f2a1f', accent: '#4f7a4a', radius: 18 });
  t('sand', 'Sand', 1, ['simple', 'light', 'cozy'], 'Beige and amber, very calm.', { bgColor: '#f1e7d6', textColor: '#2c2418', accent: '#b7791f', font: 'serif' });
  t('editorial', 'Editorial', 1, ['simple', 'cozy'], 'Magazine serif on warm black.', { bgColor: '#1b1915', bgOpacity: 0.94, radius: 4, font: 'serif', textColor: '#f3ede2', accent: '#e8dcc4', lyricSize: 22, artRadius: 2 });
  t('stage', 'Stage', 1, ['lyrics', 'transparent'], 'Big lyrics, no card. Made for vertical streams.', { layout: 'lyrics', background: 'none', radius: 0, accentLyrics: true, lyricSize: 26 });
  t('subtitle', 'Subtitle', 1, ['lyrics', 'simple'], 'One line at a time, like captions.', { layout: 'lyrics', bgColor: '#000000', bgOpacity: 0.6, radius: 6, lines: 1, lyricSize: 22, accent: '#ffffff' });

  // ---- lively ----
  t('karaoke', 'Karaoke', 2, ['lyrics', 'bold'], 'One huge line that fills word by word.', { layout: 'lyrics', bgOpacity: 0.7, radius: 16, accent: '#ffb21e', accentLyrics: true, lines: 1, lyricSize: 28 });
  t('ocean', 'Ocean', 2, ['gradient'], 'Deep blue gradient.', { ...grad('#0b3d5c', '#0a1a2f'), accent: '#4cc9f0' });
  t('sunset', 'Sunset', 2, ['gradient', 'bold'], 'Orange melting into purple.', { ...grad('#ff6a3d', '#8f2d56'), accent: '#ffd166', bgOpacity: 0.95 });
  t('berry', 'Berry', 2, ['gradient'], 'Plum to midnight, pink accent.', { ...grad('#5b1a4a', '#1d0b2b'), accent: '#ff4f9a' });
  t('forest', 'Forest', 2, ['gradient', 'nature'], 'Pine greens with a serif.', { ...grad('#123524', '#0b1d14'), accent: '#9fe870', font: 'serif' });
  t('lavender', 'Lavender', 2, ['gradient', 'light'], 'Pale lilac gradient.', { ...grad('#efe7ff', '#d9ccff'), textColor: '#2a1f47', accent: '#7c3aed' });
  t('peach', 'Peach', 2, ['gradient', 'light'], 'Soft peach, red accent.', { ...grad('#ffe5d9', '#ffcdb2'), textColor: '#4a2c2a', accent: '#e5383b' });
  t('mint', 'Mint', 2, ['light'], 'Fresh mint green.', { bgColor: '#e0fbf1', textColor: '#0f3d32', accent: '#10b981' });
  t('cherry', 'Cherry', 2, ['bold'], 'Deep red with a serif.', { bgColor: '#7a0d1f', textColor: '#fff1f2', accent: '#ffd6dc', font: 'serif' });
  t('cobalt', 'Cobalt', 2, ['bold'], 'Saturated blue, yellow accent.', { bgColor: '#1739a6', accent: '#ffd166', radius: 10 });
  t('lemon', 'Lemon', 2, ['bold', 'light'], 'Loud yellow, condensed type.', { bgColor: '#ffe14d', textColor: '#1a1600', accent: '#1a1600', font: 'condensed', radius: 8 });
  t('tangerine', 'Tangerine', 2, ['bold'], 'Bright orange, condensed type.', { bgColor: '#ff7a1a', textColor: '#1f0f00', accent: '#ffffff', font: 'condensed' });
  t('bubblegum', 'Bubblegum', 2, ['gradient', 'playful'], 'Pink to violet with handwriting.', { ...grad('#ff9ac1', '#c084fc'), textColor: '#2b0a2e', accent: '#ffffff', font: 'hand', radius: 28, artRadius: 20 });
  t('notebook', 'Notebook', 2, ['light', 'playful'], 'Lined-paper feel, handwritten.', { bgColor: '#fdfbf3', textColor: '#1f2a44', accent: '#e63946', font: 'hand', radius: 6, border: 'line' });
  t('diary', 'Diary', 2, ['light', 'cozy'], 'Cream page, flowing script.', { bgColor: '#f6eee3', textColor: '#3b2a20', accent: '#9c6644', font: 'script', lyricSize: 22 });
  t('poster', 'Poster', 2, ['lyrics', 'bold'], 'Heavy poster type on black.', { layout: 'lyrics', bgColor: '#111111', accent: '#ffde00', font: 'heavy', lyricSize: 26, radius: 0, accentLyrics: true });
  t('headline', 'Headline', 2, ['lyrics', 'bold', 'transparent'], 'One giant line, no card.', { layout: 'lyrics', background: 'none', font: 'heavy', lyricSize: 30, lines: 1, accent: '#ffffff' });
  t('broadcast', 'Broadcast', 2, ['compact', 'bold'], 'TV lower-third in red.', { layout: 'compact', bgColor: '#c1121f', accent: '#ffffff', radius: 4, font: 'condensed', artRadius: 2 });
  t('cassette', 'Cassette', 2, ['retro'], 'Tape-deck browns and orange.', { bgColor: '#2d2a32', textColor: '#f5e6c8', accent: '#ff8c42', font: 'condensed', radius: 10, border: 'line' });
  t('pocket', 'Pocket', 2, ['retro'], 'Old handheld console greens.', { bgColor: '#9bbc0f', textColor: '#0f380f', accent: '#306230', font: 'mono', radius: 6, border: 'line', artRadius: 0 });
  t('terminal', 'Terminal', 2, ['retro'], 'Green-on-black command line.', { bgColor: '#0b0f0b', bgOpacity: 0.92, radius: 0, font: 'mono', textColor: '#d6f5cf', accent: '#9fe870', accentLyrics: true, lyricSize: 18, showCover: false, artRadius: 0 });
  t('vinyl', 'Vinyl', 2, ['retro', 'animated'], 'The cover spins like a record.', { bgColor: '#141110', textColor: '#f0e6d6', accent: '#e9c46a', font: 'serif', spin: true, artRadius: 36 });
  t('jazz', 'Jazz Club', 2, ['retro', 'gradient', 'cozy'], 'Smoky gradient and script type.', { ...grad('#1b1b2f', '#3a1c32'), textColor: '#f8f0e3', accent: '#e9c46a', font: 'script', lyricSize: 22 });
  t('gold', 'Gold', 2, ['luxe'], 'Black and gold, thin frame.', { bgColor: '#0c0a07', textColor: '#f5e7c8', accent: '#d4af37', font: 'serif', border: 'line', textGlow: true });
  t('royal', 'Royal', 2, ['luxe', 'gradient'], 'Velvet purple with gold script.', { ...grad('#2b0a3d', '#120320'), accent: '#e6c36a', font: 'script', border: 'line' });
  t('starlight', 'Starlight', 2, ['animated', 'night'], 'Album art with twinkling stars.', { background: 'blur', effect: 'stars' });
  t('rainy', 'Rainy Window', 2, ['animated', 'nature', 'cozy'], 'Rain falling over your album art.', { background: 'blur', bgOpacity: 0.92, effect: 'rain', accent: '#9ad1ff', font: 'serif' });
  t('winter', 'Winter', 2, ['seasonal', 'animated'], 'Icy blues and falling snow.', { ...grad('#1b2a41', '#0d1b2a'), textColor: '#eaf2ff', accent: '#bde0fe', effect: 'snow' });

  // ---- wow ----
  t('neon', 'Neon', 3, ['neon'], 'Glowing cyan frame and text.', { bgColor: '#07070d', textColor: '#f5f5ff', accent: '#00f0ff', border: 'glow', textGlow: true, font: 'condensed', accentLyrics: true });
  t('synthwave', 'Synthwave', 3, ['neon', 'gradient', 'animated'], 'Retro-future pink glow under the stars.', { ...grad('#2b0b3f', '#0a0420'), accent: '#ff2fd0', border: 'glow', textGlow: true, effect: 'stars', font: 'condensed', accentLyrics: true });
  t('cyberpunk', 'Cyberpunk', 3, ['neon', 'animated'], 'Yellow text, cyan glow, neon rain.', { bgColor: '#0d0d0d', textColor: '#fcee0a', accent: '#00f0ff', border: 'glow', font: 'mono', radius: 0, accentLyrics: true, effect: 'rain', artRadius: 0 });
  t('club', 'Club Night', 3, ['neon', 'animated', 'music'], 'Pulsing bars and magenta glow.', { ...grad('#14001f', '#000000'), accent: '#ff2fd0', border: 'glow', textGlow: true, effect: 'pulse', font: 'condensed' });
  t('pulse', 'Pulse', 3, ['animated', 'music'], 'Bars that move with the vibe.', { background: 'blur', effect: 'pulse', border: 'line' });
  t('aurora', 'Aurora', 3, ['animated', 'night'], 'Northern lights drifting behind the lyrics.', { bgColor: '#06121c', bgColor2: '#3a0ca3', accent: '#5eead4', effect: 'aurora', textGlow: true });
  t('hologram', 'Hologram', 3, ['neon', 'animated'], 'See-through teal glass with drifting light.', { ...grad('#0f2027', '#2c5364'), bgOpacity: 0.72, border: 'glow', accent: '#7df9ff', textGlow: true, font: 'mono', effect: 'aurora' });
  t('galaxy', 'Galaxy', 3, ['animated', 'night'], 'Deep space and a sky full of stars.', { ...grad('#120a2a', '#02010a'), effect: 'stars', accent: '#c4b5fd', textGlow: true, accentLyrics: true });
  t('nightdrive', 'Night Drive', 3, ['animated', 'night'], 'Spinning record, city rain, amber glow.', { ...grad('#101523', '#05070d'), accent: '#ffb347', spin: true, artRadius: 36, effect: 'rain', textGlow: true });
  t('sakura', 'Sakura', 3, ['animated', 'nature', 'seasonal'], 'Cherry blossom petals drifting down.', { ...grad('#ffe4ec', '#ffd1dc'), textColor: '#4a1d2b', accent: '#e75480', effect: 'sakura', font: 'serif', radius: 24 });
  t('blossomnight', 'Blossom Night', 3, ['animated', 'nature', 'night'], 'Petals falling through a dark sky.', { ...grad('#2a0f24', '#0e0712'), accent: '#ff9fbe', effect: 'sakura', font: 'serif', textGlow: true, accentLyrics: true });
  t('valentine', 'Valentine', 3, ['animated', 'seasonal'], 'Floating hearts and a love-letter script.', { ...grad('#5c0a24', '#2a0412'), accent: '#ff6b8a', effect: 'hearts', font: 'script', accentLyrics: true, textGlow: true });
  t('party', 'Party', 3, ['animated', 'playful'], 'Confetti everywhere, poster type.', { ...grad('#1d1145', '#3b0a45'), accent: '#ffd166', effect: 'confetti', font: 'heavy', accentLyrics: true });
  t('newyear', 'New Year', 3, ['animated', 'seasonal', 'luxe'], 'Gold confetti on black.', { bgColor: '#0b0b14', accent: '#ffd700', effect: 'confetti', font: 'serif', textGlow: true, border: 'line' });
  t('underwater', 'Underwater', 3, ['animated', 'nature'], 'Bubbles rising through deep blue.', { ...grad('#023e8a', '#03045e'), accent: '#90e0ef', effect: 'bubbles' });
  t('summernight', 'Summer Night', 3, ['animated', 'nature', 'night'], 'Fireflies over a dark field.', { ...grad('#0b1a12', '#050a07'), accent: '#e9ff7a', effect: 'fireflies', font: 'serif', textGlow: true });
  t('campfire', 'Campfire', 3, ['animated', 'cozy', 'nature'], 'Embers rising from a warm glow.', { ...grad('#2a0f05', '#120604'), accent: '#ff9f1c', effect: 'embers', textGlow: true });
  t('christmas', 'Christmas', 3, ['animated', 'seasonal'], 'Twinkling lights, snow and a gold glow.', { bgColor: '#0c2219', bgOpacity: 0.95, radius: 20, font: 'serif', textColor: '#f7f3ea', accent: '#f0c060', accentLyrics: true, effect: 'christmas', lyricSize: 21 });
  t('halloween', 'Halloween', 3, ['animated', 'seasonal'], 'Cobweb, fog, embers and candle flicker.', { bgColor: '#140b16', bgOpacity: 0.95, radius: 18, textColor: '#f6e7d8', accent: '#ff7a1a', accentLyrics: true, effect: 'halloween', lyricSize: 21 });
  t('festival', 'Festival', 3, ['animated', 'music', 'playful'], 'Confetti and a glowing frame over your album art.', { background: 'blur', effect: 'confetti', border: 'glow', accentLyrics: true, font: 'condensed' });
  t('dreamy', 'Dreamy', 3, ['animated', 'gradient', 'light'], 'Pastel aurora with handwriting.', { ...grad('#fde2ff', '#d6e4ff'), textColor: '#2d2350', accent: '#a78bfa', effect: 'aurora', font: 'hand', radius: 28 });
  t('stagelights', 'Stage Lights', 3, ['animated', 'lyrics', 'transparent'], 'Huge glowing lyrics with pulsing bars, no card.', { layout: 'lyrics', background: 'none', effect: 'pulse', textGlow: true, accentLyrics: true, lyricSize: 28, accent: '#ffd166' });
  return Object.freeze(T);
})();
