# Souvenir

A minimalist music player built with **WinUI 3 / Windows App SDK**: one album cover, one column of scrolling lyrics, four buttons — and it remembers where you stopped.

![Souvenir](shots/final.png)

![Souvenir](shots/final2.png)

Compact layout at 720×560:

![Compact layout](shots/final_compact.png)

Playlist:

![Playlist](shots/playlist.png)

## Features

- **Cover as backdrop** — a low-resolution copy of the embedded cover fills the window as a soft background, with a crisp square cover in the foreground
- **Scrolling lyrics** — parses LRC timelines, bolds and highlights the current line, and scrolls it to the middle of the view during playback
- **Playback controls** — play / pause, previous, next, sequential playback, shuffle
- **Playlist** — a slide-out list with cover thumbnails and a white now-playing marker instead of row numbers; search appears once a folder has more than 12 tracks; click a row to switch, the current track scrolls into view
- **It remembers** — the last folder, track and playback position come back on the next launch (paused), alongside the current EQ curve and export choices
- **Studio** — the camera button in the title bar (or `Ctrl+S`) opens a full-stage preview of the clip you are about to keep; one range bar picks the span, its playhead sets where the audition starts, and one `保存这一刻` action exports it in the remembered `导出` (标准 / 高清 / 无损) at 1920×1080; an optional one-second audio fade leaves the picture untouched
- **Souvenir shelf** — every saved clip becomes a card on a wall inside the app: 16:9 thumbnail, the lyric line at its start, length and date. Click a card to replay it in-app with Souvenir's own transport bar; `回到这首歌` jumps back to that moment and `…` renames, reveals or deletes the card
- **Listen mode** — double-click the cover (or press `F`): chrome fades away, the current lyric gets a size step and lines fade at the viewport edge; after three seconds of pointer stillness the cursor hides. Moving the mouse brings the controls back; `Esc` leaves
- **Parametric EQ** — presets up front, a directly draggable six-band response curve, and type chips for peaking / low shelf / high shelf; applied to playback and clip export
- **Seeking** — click or drag the progress bar (it thickens on hover); the jump is applied when you release the mouse
- **Opening music** — the folder icon in the top right (or the welcome screen) opens an in-app directory browser; you can also drop a folder or file onto the main stage, or pass a path argument at launch
- **Metadata** — reads embedded covers and lyrics automatically; falls back to a sidecar `.lrc` file when there are no embedded lyrics
- **Responsive layout** — cover, font sizes, margins and button sizes are recalculated as the window resizes; minimum 600×400 DIP

## Responsive layout

The window opens centered at 1180×730 DIP and reflows in real time as you resize it ([ApplyLayout](MainWindow.xaml.cs)). There are three modes:

| Mode | Condition | What changes |
| --- | --- | --- |
| Wide | width ≥ 1020 and height ≥ 620 DIP | 60 DIP margins, cover up to 340, title 24, lyrics 20 |
| Standard | everything else | 44 DIP margins, cover 150–300 depending on height, title 21, lyrics 18.5 |
| Compact | width < 760 or height < 500 DIP | 24 DIP margins, "Now Playing" and album name hidden, title 18, lyrics 17, smaller buttons |

Key details:

- The cover side is derived from the available height (`height − title bar − transport − text block`), clamped by 34% of the width and its min/max bounds, so it never squeezes the lyrics off-screen
- Window dimensions are scaled with `GetDpiForWindow / 96`, so nothing gets squashed at high DPI
- Above 1360 DIP the side margins grow to center the content block, so it does not hug the left edge on ultrawide monitors
- The minimum size is limited to 600×400 DIP via `OverlappedPresenter.PreferredMinimumWidth/PreferredMinimumHeight`
- On the main stage the narrow title bar keeps only the four icons: Souvenir shelf, Studio, playlist and music folder; leaf screens hide them

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| `Space` | Play / pause; in Studio, start or pause the audition |
| `←` / `→` | Back / forward 5 seconds; with a Studio range handle focused, move it 1 second |
| `Ctrl + ←` / `Ctrl + →` | Previous / next track (main stage only) |
| `Ctrl + O` | Open music folder (main stage only) |
| `Ctrl + L` | Open / close the playlist drawer (main stage) |
| `Ctrl + S` | Open Studio (main stage only) |
| `F` | Toggle listen mode (also: double-click the cover) |
| `Esc` | Step back one screen: Studio → main stage; shelf player → shelf → main stage; drawer or listen mode → main stage |

Navigation is a tree, not a web of shortcuts. The four title-bar entries belong to the main stage and are hidden while Studio, the shelf (or its player), the playlist drawer or listen mode is open. Each of those screens has a single way out — its back/close control or `Esc` — stepping up one level. `Ctrl+O` and `Ctrl+S` do nothing outside the main stage, `Ctrl+L` only toggles the drawer, and `F` only toggles listen mode. Dropping a folder or files is accepted on the main stage only. Two content actions intentionally cross over: `回到这首歌` leaves the shelf to play the source song, and the empty shelf's `去 Studio` goes straight to Studio.

On wide windows the playlist is a 320–380 DIP drawer on the right; below 760 DIP wide it fills the content area. The drawer opens from the main stage and closes with its ×, `Esc` or `Ctrl+L`. The current track carries a white indicator bar, and the list scrolls it to the top when opened.

## Choosing a folder

The system folder dialog disables its confirm button until an item is selected, so you cannot confirm the folder you are already in. Souvenir uses an in-app directory browser instead: ↑ goes up a level, double-click enters a subfolder, and `Select this folder` is always clickable to confirm the current folder. It reopens at the folder you used last time.

Souvenir remembers that folder, the track you were on and how far into it you got (`%LOCALAPPDATA%\Souvenir\state.json`), and restores them paused on the next launch. The welcome screen is just an invitation: drop music anywhere on the window, or pick a folder.

![Folder picker](shots/picker.png)

## Studio — keep this moment

The camera button in the title bar (or `Ctrl+S`) opens Studio for the current song, paused. The main transport gives way to one large 16:9 preview of the rendered clip, with a single range rail and one action row underneath:

![Studio](shots/studio.png)

- The preview is the real rendered frame (cover card + lyrics + highlighted line) and refreshes as soon as you change the start time
- One range rail shows the whole song; drag either round handle to move that end (the bright line is the kept span). The default is from where you are to 30 seconds later, and the span cannot be shorter than 3 seconds. A focused handle moves in 1-second steps with `←` / `→`
- A thin playhead inside the kept span marks where the audition starts. Click or drag the rail to move it; clicking outside the span snaps it to the start on the left or to the last 5 seconds on the right. Moving the end handle parks the playhead 5 seconds before the new end automatically, so after tuning the ending you can rehear just the tail; moving the start handle returns the playhead to the start
- The audition button below the rail plays from the playhead to the end of the selection. It reads `试听这一段` when starting at the beginning, otherwise `试听 mm:ss` for the remaining span, and becomes `暂停试听` while playing. It stops at the clip end; `Space` does the same
- Start, end and selected length are shown under the rail. During export, progress replaces the length readout
- `保存这一刻` sits next to the small `导出` toggle: `标准` is a 1920×1080 MP4 (AAC 192 kbps); `高清` keeps the same 1920×1080 H.264 stream but asks for a 40 Mbps video target and an AAC 320 kbps / 48 kHz stereo track in MP4 — the compatible choice for WeChat Moments, which still recompresses uploads; `无损` writes a Matroska `.mkv` whose H.264 frames are the same but whose audio is a FLAC track (libFLAC, original sample rate, 16- or 24-bit, 24-bit when the PEQ is engaged) muxed by a small built-in writer — no ffmpeg required. For 16- and 24-bit sources, with the EQ flat and audio fade off, the FLAC samples are bit-exact to the source segment. The chosen option is remembered across launches
- the confirmation toast sits above the controls (so it no longer covers them) and offers to reveal the file in its folder
- `声音淡入淡出 · 关/开` sits next to `返回` in the title bar. When on, exported audio fades from silence over the first second and back over the last second (up to half the clip on very short clips) in every export preset (both MP4 variants and lossless MKV); the video frames are unchanged. This export-only switch is remembered across launches
- `← 返回` sits at the top-left of the title bar (or press Esc); the four main title-bar shortcuts are hidden while Studio is open
- The output includes the selected audio for that range (with the EQ and/or audio fade when enabled); lyrics advance along the LRC timeline with a 0.5 s scroll transition rendered frame by frame at 30 fps
- Files are saved to `%USERPROFILE%\Videos\Souvenir`

Rendering: each frame is drawn with GDI+ into a 1920×1080 PNG, then Windows `MediaComposition` muxes the image sequence and the trimmed audio into an MP4 — no ffmpeg required. `高清` starts from the same 1080p profile but raises the video target to 40 Mbps and encodes AAC at 320 kbps / 48 kHz stereo; Media Foundation adapts the actual average bitrate to the content. When the EQ or audio fade is on, the selected audio segment is rendered to a temporary WAV first (raised-cosine fade envelope, 1 s per end). For a lossless clip that MP4 is read back for its H.264 samples and `avcC`, the audio is decoded again, passed through the same optional EQ/fade chain, encoded as FLAC with libFLAC, and `MkvWriter` writes both as keyframe-aligned Matroska Clusters with Cues. The audio fade never touches the video frames.

![Clip frame](shots/clip.png)

## Souvenir shelf — the moments you kept

The first button in the title bar (the library/books glyph) opens the shelf: the reason the app is called Souvenir.

![Souvenir shelf](shots/souvenir.png)

The shelf is a leaf screen: the four title-bar shortcuts are hidden while it is open, and `Esc` leaves the player first, then the shelf. Every export adds a card:

- the 16:9 thumbnail is the first frame of the clip, scaled down to 640×360
- the featured line is the LRC line playing at the clip's start; below it sit the title, length and date
- cards are grouped by month (`2026 年 12 月 · 2 件`); lossless cards carry a `FLAC · 24-bit / 44.1 kHz` badge and high-quality cards carry `AAC · 320 kbps`, repeated in the player header
- click a card to play the clip (MP4 or MKV) right in the app in Souvenir's own transport bar — thin progress line, white play button, 12px time (`返回纪念品` or Esc goes back; Space / ← / → work too)
- `回到这首歌` closes the shelf, loads the track and starts playing at the moment the clip begins; it falls back to title + artist matching for souvenirs saved before source paths were stored
- `…` renames the card, reveals the clip in Explorer, or deletes the souvenir together with its clip and thumbnail
- the empty shelf points you at Studio instead of showing a blank page

The shelf lives in `%LOCALAPPDATA%\Souvenir\souvenirs\` (`souvenirs.json` plus `thumbs/`); the videos themselves stay in `%USERPROFILE%\Videos\Souvenir`.

![Souvenir player](shots/souvenir-player.png)

## Listen mode

![Listen mode](shots/listen.png)

Double-click the cover or press `F` to let the interface recede. The title-bar shortcuts disappear for the whole of listen mode, while the cover caption/title/artist and transport buttons fade out, leaving the cover, the lyrics and one hairline progress bar. The current lyric is set a size larger, the others dim, and lyrics fade as they approach the top or bottom of the viewport (the same safe-band idea as the clip frames, applied per line). After three seconds without pointer movement the cursor hides; moving it brings the player controls back for another three seconds. `Esc` or `F` returns to the normal stage.

## One type system

Text uses three whites — 92 %, 60 % and 38 % (`TextPrimaryBrush`, `TextSecondaryBrush`, `TextTertiaryBrush`) — and four sizes: 11 (caption), 12 (small), 13 (body) and 24 (display). The responsive sizes of the track title and the scrolling lyrics are the only exceptions. The four title-bar icons are 40×40 hit targets.

`Assets/Souvenir.ico` is the app icon: a dark rounded square holding a gold wax seal pressed with three lyric lines. It is embedded in the executable (and set on the window) at 16–256 px.

## Parametric EQ

The playlist drawer has two tabs — `Playlist` and `EQ`. The equalizer is this curve:

![Parametric EQ](shots/peq.png)

- Four presets — `原声` (flat), `温暖` (warm), `人声` (vocal) and `明亮` (bright) — are the front door; the active preset is highlighted
- There are no sliders: drag a handle on the curve to set that band's frequency (horizontal) and gain (vertical); the nearest handle becomes selected. Scroll over the curve to change Q
- The line under the curve reads out the selected band: number, filter type, frequency, gain and Q
- Three chips switch the selected band between peaking, low shelf and high shelf
- Changes take effect immediately during playback; the `启用` switch bypasses the whole EQ
- Settings save automatically to `%LOCALAPPDATA%\Souvenir\peq.json` and are restored on the next launch
- Clip export renders the same EQ into the video's audio track

DSP: RBJ cookbook biquads in transposed direct form II, applied to every channel by a sample-provider chain. Playback uses NAudio — Media Foundation for decoding (same WAV / MP3 / FLAC / M4A support as before) and WASAPI for output.

## Supported formats and tags

| Container | Tag system | Cover | Lyrics |
| --- | --- | --- | --- |
| MP3 | ID3v2.2 / 2.3 / 2.4 (ID3v1 fallback) | `APIC` | `USLT` |
| FLAC | Vorbis Comment + native PICTURE block | `PICTURE` / `METADATA_BLOCK_PICTURE` | `LYRICS` / `UNSYNCEDLYRICS` |
| M4A / MP4 / AAC | iTunes `ilst` | `covr` | `©lyr` |
| WAV | `id3 ` chunk / `LIST-INFO` | ID3 `APIC` | ID3 `USLT` |
| Any format | Sidecar `.lrc` | — | Same-name lyric file |

Text tags are decoded as UTF-16 / UTF-8 / ISO-8859-1, with a GBK fallback for high bytes, to cover common MP3 tagging conventions.

## Running

Requirements: `.NET 8 SDK` (Windows App SDK is self-contained in the output, no separate runtime install needed).

```powershell
# Build and launch
.\run.ps1 -Release

# Build and open a folder directly
.\run.ps1 -Release -Path "D:\Music"
```

Build manually:

```powershell
dotnet build -c Release -p:Platform=x64
.\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\Souvenir.exe "D:\Music"
```

## Project layout

```
Souvenir/
├─ App.xaml, App.xaml.cs          App entry point, global styles (button templates)
├─ MainWindow.xaml                UI layout
├─ MainWindow.xaml.cs             Playback, queue, lyrics scrolling, window behavior
├─ ClipExporter.cs                Frame-by-frame clip rendering + MediaComposition MP4 muxing
├─ Services/FlacEncoder.cs        libFLAC P/Invoke stream encoder (float → FLAC frames)
├─ Services/LosslessAudioSource.cs  Float audio segment (skip, optional PEQ and audio fade) for lossless export
├─ Services/AudioFade.cs          Raised-cosine audio fade envelope + sample provider
├─ Services/Mp4VideoReader.cs     MP4 video sample tables → H.264 packets + avcC
├─ Services/MkvWriter.cs          Minimal Matroska writer (H.264 + A_FLAC, clusters, cues)
├─ Services/AudioEngine.cs        NAudio playback: decode → PEQ → WASAPI
├─ Services/Peq.cs                RBJ biquads, PEQ processor, response curve, JSON store
├─ FolderPickerDialog.cs          In-app directory browser
├─ DialogTheme.cs                 Shared dialog theming
├─ Models/Track.cs                Track model
├─ Models/Track.Visuals.cs        UI-only track state: cover thumbnail and now-playing marker
├─ Services/TagReader.cs          MP3 / FLAC / M4A / WAV tag reader
├─ Services/LrcParser.cs          LRC parsing (multiple timestamps, offset, plain text)
├─ Services/AppStateStore.cs      Remembers last folder, track, position and export choices
├─ Services/SouvenirStore.cs      Saved clips: shelf metadata + JSON store
├─ Assets/Souvenir.ico            App icon (wax seal)
├─ Native/x64/FLAC.dll            libFLAC 1.5.0 shared library (BSD-3-Clause)
├─ Native/libFLAC-COPYING.Xiph    libFLAC license (Xiph.Org BSD-like)
├─ demo/                          Three 52 s demo tracks (with cover art and embedded lyrics)
├─ tests/                         Tag parser tests and console probes
├─ tools/make_demo.py             Demo asset generator
├─ tools/capture.ps1              Window screenshot helper
└─ shots/                         Screenshots
```

## Demo assets

`demo/` contains three 52-second synthesized WAVs (`夜航`, `雨停之后`, `慢速列车`) generated by `tools/make_demo.py`. Cover art and LRC lyrics are embedded in the files, which makes them handy for testing the whole pipeline. Delete the folder if you don't need it.

Regenerate:

```powershell
python tools/make_demo.py
```

## Tests

```powershell
python tests/make_fixtures.py
dotnet run --project tests/TagReaderTests -- tests/fixtures
dotnet run --project tests/PeqTests
```

This generates tagged MP3 / FLAC / M4A test files and checks title, artist, album, cover and lyrics parsing, along with the LRC timeline logic. `PeqTests` verifies the biquad frequency responses (peak / low shelf / high shelf), bypass, stereo processing, live coefficient updates, the offline segment renderer, and the raised-cosine audio fade (envelope shape, clamped length, renderer and lossless-source output).

## Known limitations

- OGG / Opus / WMA / APE tags are not parsed yet (the player can still play them, just without cover art or lyrics)
- Synchronized lyrics are LRC-only; ID3 `SYLT` is not supported
- No playlist management UI (the folder order is the playlist), no volume control, no repeat-one; search only appears above 12 tracks
- The PEQ ships with four fixed presets; a custom curve is remembered but cannot be named or saved as an extra preset
- There is no output limiter, so a large boost near full scale can clip
- The first scan of a large folder parses tags on a background thread; the UI shows a hint but no progress bar
- Crossing the standard/compact threshold (760×500 DIP) makes the cover size jump once instead of animating
- Lossless MKV export expects the MediaComposition H.264 stream to have no B frames (it currently does not); a stream with composition offsets is rejected rather than muxed with the wrong timing
- Lossless MKV only changes the audio: the video is still the same 1080p H.264 stream (about 7.9 Mbps)
- Audio fade is fixed at one second per end, is applied to exports only (not to Studio's in-app audition), and never nudges the picture
- `高清` MP4 is still lossy: it raises the video target to 40 Mbps and AAC to 320 kbps (the Windows encoder's ceiling), but WeChat Moments and similar services recompress uploads

## Third-party

- **libFLAC 1.5.0** — Xiph.Org Foundation, BSD-3-Clause. The unmodified upstream source was built as a shared library (`Native/x64/FLAC.dll`, static C runtime) and is used for the lossless FLAC track. The license text is in `Native/libFLAC-COPYING.Xiph`. https://xiph.org/flac/
