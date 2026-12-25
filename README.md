# Souvenir

A minimalist music player built with **WinUI 3 / Windows App SDK**: one album cover, one column of scrolling lyrics, four buttons.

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
- **Playlist** — a slide-out list on the right with track number, title and artist; click to switch tracks, with the current track highlighted and scrolled into view
- **Focus clip export** — pick a range in the "Clip" tab of the playlist drawer, preview it and render a 1920×1080 MP4
- **Parametric EQ** — six-band PEQ (peaking, low shelf, high shelf) with a live response curve; applied to playback and clip export
- **Seeking** — click or drag the progress bar; the jump is applied when you release the mouse
- **Opening music** — choose a folder from the top right (built-in directory browser, the current folder can be confirmed directly), drop a folder or file onto the window, or pass a path argument at launch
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
- In narrow windows the "Open folder" button collapses to an icon

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| `Space` | Play / pause |
| `←` / `→` | Back / forward 5 seconds |
| `Ctrl + ←` / `Ctrl + →` | Previous / next track |
| `Ctrl + O` | Open music folder |
| `Ctrl + L` | Toggle playlist |
| `Esc` | Close playlist |

On wide windows the playlist is a 320–380 DIP drawer on the right; below 760 DIP wide it fills the content area. The list highlights the current track as playback advances and scrolls it to the top when opened.

## Choosing a folder

The system folder dialog disables its confirm button until an item is selected, so you cannot confirm the folder you are already in. Souvenir uses an in-app directory browser instead: ↑ goes up a level, double-click enters a subfolder, and `Select this folder` is always clickable to confirm the current folder. It reopens at the folder you used last time.

![Folder picker](shots/picker.png)

## Focus clip export

Two tabs sit at the top of the playlist drawer: `Playlist` and `Clip`. Switch to `Clip` to pick a range of the current song:

![Clip tab](shots/clip_tab.png)

- A thumbnail previews the rendered frame (cover card + lyrics + highlighted line) and refreshes as soon as you change the start time
- Two sliders set start / end; clip length is limited to 3 seconds – 5 minutes
- `Preview` plays the chosen range from its start and stops automatically at the end
- `Generate video` renders a 1920×1080 MP4; progress is shown in the panel and you can open the output folder when it finishes
- The output includes the original audio for that range; lyrics advance along the LRC timeline with a 0.5 s scroll transition rendered frame by frame at 30 fps
- Files are saved to `%USERPROFILE%\Videos\Souvenir`

Rendering: each frame is drawn with GDI+ into a 1920×1080 PNG, then Windows `MediaComposition` muxes the image sequence and the trimmed audio into an MP4 — no ffmpeg required.

![Clip frame](shots/clip.png)

## Parametric EQ

The third tab in the playlist drawer is a six-band parametric equalizer:

![Parametric EQ](shots/peq.png)

- Each band is a biquad filter — peaking, low shelf or high shelf — with editable frequency (20 Hz – 20 kHz), gain (−12 … +12 dB) and Q (0.3 – 6)
- The response curve is drawn live while you drag and reflects every enabled band in the cascade
- Changes take effect immediately during playback; the switch bypasses the whole EQ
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
├─ Services/AudioEngine.cs        NAudio playback: decode → PEQ → WASAPI
├─ Services/Peq.cs                RBJ biquads, PEQ processor, response curve, JSON store
├─ FolderPickerDialog.cs          In-app directory browser
├─ DialogTheme.cs                 Shared dialog theming
├─ Models/Track.cs                Track model
├─ Services/TagReader.cs          MP3 / FLAC / M4A / WAV tag reader
├─ Services/LrcParser.cs          LRC parsing (multiple timestamps, offset, plain text)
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

This generates tagged MP3 / FLAC / M4A test files and checks title, artist, album, cover and lyrics parsing, along with the LRC timeline logic. `PeqTests` verifies the biquad frequency responses (peak / low shelf / high shelf), bypass, stereo processing, live coefficient updates, and the offline segment renderer.

## Known limitations

- OGG / Opus / WMA / APE tags are not parsed yet (the player can still play them, just without cover art or lyrics)
- Synchronized lyrics are LRC-only; ID3 `SYLT` is not supported
- No playlist management UI (the folder order is the playlist), no volume control, no repeat-one
- The PEQ has six bands and no preset manager yet; the current curve is the only persisted setting
- There is no output limiter, so a large boost near full scale can clip
- The first scan of a large folder parses tags on a background thread; the UI shows a hint but no progress bar
- Crossing the standard/compact threshold (760×500 DIP) makes the cover size jump once instead of animating
- The top and bottom edges of the lyrics viewport clip half a line; no fade mask yet
