# Souvenir

A minimalist WinUI 3 music player for Windows: one album cover, one column of
scrolling lyrics, four buttons — and it remembers where you stopped.

## Layout

| Path | Purpose |
| --- | --- |
| `App.xaml(.cs)` | Entry point, global styles, monochrome accent |
| `MainWindow.xaml(.cs)` | Player layout, playlist drawer, Studio, EQ tab |
| `ClipExporter.cs` | Clip frames drawn with GDI+ and muxed with MediaComposition |
| `Services/AudioEngine.cs` | NAudio playback: decode → PEQ → WASAPI |
| `Services/Peq.cs` | RBJ biquads, PEQ processor, presets, JSON store |
| `Services/AppStateStore.cs` | Remembers the last folder, track and position |
| `Services/TagReader.cs`, `Services/LrcParser.cs` | Tag and lyric parsing |
| `Models/` | Track model and its UI-only state |
| `FolderPickerDialog.cs`, `DialogTheme.cs` | Folder browser and dialog theming |
| `tests/` | Tag parser tests and PEQ tests |
| `tools/`, `shots/`, `demo/` | Asset scripts, screenshots, demo audio |

## Build and test

- `dotnet build -c Debug -p:Platform=x64` (or `-c Release`)
- `dotnet run --project tests/TagReaderTests -- tests/fixtures`
- `dotnet run --project tests/PeqTests`

## Commit messages

[Conventional Commits](https://www.conventionalcommits.org/), in English, with the subsystem as
the scope:

```
<type>(<scope>): <imperative summary, <= 50 chars, no trailing period>

<body: why the change is needed, not what the diff already shows; wrap at 72>

<footer: BREAKING CHANGE: ..., Closes #12, Refs: ...>
```

- `type`: `feat`, `fix`, `build`, `docs`, `refactor`, `perf`, `test`, `chore`,
  `ci`, `style`, `revert`
- `scope`: `app`, `player`, `library`, `lyrics`, `playlist`, `eq`, `studio`, `export`,
  `ui`, `tools`, `docs`, `repo`
- One logical change per commit.
- Mark incompatible changes with `!` after the scope, or with a `BREAKING CHANGE:` footer.
- `.gitmessage` holds the template; `git config commit.template .gitmessage` makes
  `git commit` open the editor with it.
