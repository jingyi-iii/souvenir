using Souvenir.Models;
using Souvenir.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace Souvenir;

public sealed partial class MainWindow : Window
{
    private const double ClipThumbSize = 28;
    private const double AuditionTailSeconds = 5;
    // The cover tints the stage behind white lyrics, so keep it under half:
    // present enough to feel fresh, dim enough to keep the text in charge.
    private const double BackdropOpacity = 0.48;

    private enum PanelTab
    {
        Playlist,
        Peq,
    }
    private static readonly SolidColorBrush ActiveLyricBrush = new(Colors.White);
    private static readonly SolidColorBrush TrackBrush = new(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TrackHoverBrush = new(Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF));

    private readonly AudioEngine _engine = new();
    private PeqSettings _peq = PeqSettings.CreateDefault();
    private readonly List<Button> _peqTypeButtons = new();
    private bool _studioOpen;
    private int _peqBand;
    private bool _peqSyncing;
    private DispatcherTimer? _peqSaveTimer;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly List<Track> _tracks = new();
    private readonly List<LyricLine> _lyricLines = new();
    private readonly List<TextBlock> _lyricBlocks = new();

    private List<int> _order = new();
    private int _pointer = -1;
    private bool _shuffle;
    private bool _isSeeking;
    private bool _lyricsTimed;
    private bool _started;
    private int _lyricIndex = -1;
    private int _loadVersion;
    private int _failedStreak;
    private bool _applyingLayout;
    private bool _isCompact;
    private bool _playlistOpen;
    private Storyboard? _playlistStoryboard;
    private string? _lastFolder;
    private PanelTab _panelTab = PanelTab.Playlist;
    private Track? _clipTrack;
    private double _clipStart;
    private double _clipEnd;
    private double _auditionStart;
    private bool _clipPreviewing;
    private bool _clipScrubbing;
    private int _clipPreviewVersion;
    private DispatcherTimer? _clipPreviewTimer;
    private double _lyricFontSize = 20;
    private Track? _current;
    private Track? _indicatorTrack;
    private readonly List<Button> _peqPresetButtons = new();
    private readonly List<Microsoft.UI.Xaml.Shapes.Ellipse> _peqMarkers = new();
    private bool _peqDragging;
    private int _stateTickCounter;
    private DispatcherTimer? _toastTimer;
    private string? _toastPath;
    private bool _shelfOpen;
    private bool _shelfPlayerOpen;
    private ClipExportPreset _exportPreset = ClipExportPreset.Standard;
    private bool _audioFade;
    private bool _coverAltActive;
    private bool _backdropAltActive;
    private bool _shelfSeeking;
    private bool _listenMode;
    private bool _listenChromeVisible = true;
    private bool _listenCursorHidden;
    private DispatcherTimer? _listenIdleTimer;
    private List<SouvenirItem> _souvenirs = new();
    private Microsoft.UI.Xaml.Data.CollectionViewSource? _shelfViewSource;

    public string? InitialPath { get; set; }

    private bool IsMainStage => !_studioOpen && !_shelfOpen;

    private bool IsHome => IsMainStage && !_playlistOpen && !_listenMode;

    public MainWindow()
    {
        _peqSyncing = true;
        InitializeComponent();
        _peqSyncing = false;
        Title = "Souvenir";
        ConfigureWindow();

        _peq = PeqStore.Load();
        var savedState = AppStateStore.Load();
        _exportPreset = savedState.HighExport
            ? ClipExportPreset.High
            : savedState.LosslessExport ? ClipExportPreset.Lossless : ClipExportPreset.Standard;
        _audioFade = savedState.AudioFade;
        _engine.PlaybackEnded += (_, _) => DispatcherQueue.TryEnqueue(Next);
        _engine.StateChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdatePlayGlyph);
        _engine.Failed += (_, message) => DispatcherQueue.TryEnqueue(() => HandleMediaFailed(message));
        _engine.ApplyPeq(_peq);

        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        _listenIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _listenIdleTimer.Tick += (_, _) =>
        {
            _listenIdleTimer.Stop();
            if (!_listenMode) return;
            if (_listenChromeVisible) SetListenChromeVisible(false, animate: true);
            HideListenCursor();
        };

        Root.PreviewKeyDown += OnRootPreviewKeyDown;
        Root.PointerMoved += Root_PointerMoved;
        LyricsScroll.ViewChanged += (_, _) => ApplyLyricEdgeFade();
        Root.Loaded += OnRootLoaded;
        Root.SizeChanged += (_, e) =>
        {
            ApplyLayout(e.NewSize.Width, e.NewSize.Height);
            ScrollToLyric(_lyricIndex, false);
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _listenIdleTimer?.Stop();
            ShowListenCursor();
            _peqSaveTimer?.Stop();
            PeqStore.Save(_peq);
            SaveState();
            _engine.Dispose();
        };

        BuildPeqUi();
        UpdateShuffleUi();
        UpdatePlayGlyph();
        SetTransportEnabled(false);
        UpdateQualityUi();
        UpdateAudioFadeUi();
    }

    // ------------------------------------------------------------------ window

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragArea);

        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(handle) / 96.0;
        if (scale <= 0) scale = 1;

        var appWindow = AppWindow;
        try
        {
            appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Souvenir.ico"));
        }
        catch
        {
            // the executable icon still applies if the loose file is missing
        }

        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);

        int width = (int)Math.Min(1180 * scale, area.WorkArea.Width * 0.94);
        int height = (int)Math.Min(730 * scale, area.WorkArea.Height * 0.94);

        appWindow.MoveAndResize(new RectInt32(
            area.WorkArea.X + (area.WorkArea.Width - width) / 2,
            area.WorkArea.Y + (area.WorkArea.Height - height) / 2,
            width,
            height));

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(600 * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(400 * scale);
        }

        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = Colors.White;
        titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonHoverForegroundColor = Colors.White;
        titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonPressedForegroundColor = Colors.White;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    // ------------------------------------------------------------------ layout

    private void ApplyLayout(double? newWidth = null, double? newHeight = null)
    {
        double width = newWidth ?? Root.ActualWidth;
        double height = newHeight ?? Root.ActualHeight;
        if (width < 1 || height < 1 || _applyingLayout) return;

        _applyingLayout = true;

        try
        {
            bool compact = width < 760 || height < 500;
            bool wide = !compact && width >= 1020 && height >= 620;
            _isCompact = compact;

            double padH = compact ? 24 : wide ? 60 : 44;
            double padBottom = compact ? 16 : wide ? 28 : 24;
            double gap = compact ? 24 : wide ? 56 : 36;

            // keep the composition centred on very large screens
            padH += Math.Max(0, width - 1360) / 2;

            double playSize = compact ? 46 : wide ? 60 : 54;
            double sideSize = compact ? 34 : wide ? 44 : 40;
            double shuffleSize = compact ? 32 : wide ? 40 : 36;

            PlayButton.Width = PlayButton.Height = playSize;
            PlayButton.CornerRadius = new CornerRadius(playSize / 2);

            foreach (var button in new[] { PrevButton, NextButton })
            {
                button.Width = button.Height = sideSize;
                button.CornerRadius = new CornerRadius(sideSize / 2);
            }

            ShuffleButton.Width = ShuffleButton.Height = shuffleSize;
            ShuffleButton.CornerRadius = new CornerRadius(shuffleSize / 2);

            TransportButtons.Spacing = compact ? 10 : wide ? 16 : 13;
            TransportPanel.Spacing = compact ? 8 : 12;
            TransportPanel.Padding = new Thickness(padH, 0, padH, padBottom);

            ContentGrid.Padding = new Thickness(padH, 4, padH, compact ? 8 : 12);
            ContentGrid.ColumnSpacing = gap;

            SeekRow.Width = Math.Max(220, Math.Min(wide ? 560 : 500, width - padH * 2));
            ShelfSeekRow.Width = SeekRow.Width;

            double transportHeight = TransportPanel.ActualHeight > 20
                ? TransportPanel.ActualHeight
                : compact ? 92 : 124;
            double textHeight = compact ? 62 : wide ? 108 : 96;

            double cover = height - 46 - transportHeight - textHeight;
            cover = Math.Min(cover, width * (compact ? 0.34 : 0.37));
            cover = Math.Clamp(cover, compact ? 84 : 150, wide ? 340 : 300);

            CoverPanel.Width = cover;
            CoverBorder.Width = cover;
            CoverBorder.Height = cover;
            CoverPlaceholderIcon.FontSize = Math.Clamp(cover * 0.16, 20, 56);

            TitleText.FontSize = compact ? 18 : wide ? 24 : 21;
            TitleText.LineHeight = compact ? 24 : wide ? 30 : 27;
            TitleText.Margin = new Thickness(1, compact ? 14 : wide ? 26 : 20, 0, 0);

            ArtistText.FontSize = compact ? 11.5 : wide ? 13 : 12.5;
            ArtistText.Margin = new Thickness(1, compact ? 5 : 8, 0, 0);
            AlbumText.Margin = new Thickness(1, compact ? 3 : 5, 0, 0);
            AlbumText.Visibility = compact || string.IsNullOrWhiteSpace(AlbumText.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;
            CaptionText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

            double lyricSize = compact ? 17 : wide ? 20 : 18.5;
            if (Math.Abs(lyricSize - _lyricFontSize) > 0.1)
            {
                _lyricFontSize = lyricSize;
                UpdateLyricTypography();
            }

            LyricsPanel.Padding = new Thickness(0, compact ? 24 : 80, 0, compact ? 40 : 80);
            LyricsPanel.MaxWidth = Math.Max(220, Math.Min(620, width - padH * 2 - cover - gap - 24));

            PlaylistPanel.Width = width < 760 ? width : Math.Clamp(width * 0.42, 320, 380);

            ShelfLayer.Padding = new Thickness(padH, 6, padH, 8);
            if (_studioOpen)
            {
                // Preview and controls are one vertically centred block. The star rows
                // above and below keep the controls off the bottom edge, while the gap
                // between them stays larger than the spacing inside the controls.
                double studioPadV = height < 500 ? 8 : width < 760 ? 14 : wide ? 26 : 20;
                double studioGap = height < 500 ? 12 : width < 760 ? 16 : wide ? 26 : 20;
                StudioLayer.Padding = new Thickness(padH, studioPadV, padH, studioPadV);
                StudioControls.Margin = new Thickness(0, studioGap, 0, 0);

                double controlsHeight = StudioControls.ActualHeight > 20 ? StudioControls.ActualHeight : 100;
                double studioAvailHeight = Math.Max(0, height - 46 - studioPadV * 2 - studioGap - controlsHeight);

                // Studio hides the main transport, so the preview owns that height. A width
                // floor (the old 300 DIP) overflowed and clipped the smallest window.
                double studioWidth = Math.Min(width - padH * 2, studioAvailHeight * 16.0 / 9.0);
                studioWidth = Math.Max(120, studioWidth);
                StudioPreviewBorder.Width = studioWidth;
                StudioPreviewBorder.Height = studioWidth * 9.0 / 16.0;
                StudioControls.Width = studioWidth;
                QualityLabel.Visibility = studioWidth >= 520 ? Visibility.Visible : Visibility.Collapsed;
                ToastBar.Margin = new Thickness(0, 0, 0, Math.Max(18, controlsHeight + 28));
            }
            else
            {
                ToastBar.Margin = new Thickness(0, 0, 0, 18);
            }
        }
        finally
        {
            _applyingLayout = false;
        }
    }

    private void UpdateLyricTypography()
    {
        for (int i = 0; i < _lyricBlocks.Count; i++)
        {
            var block = _lyricBlocks[i];
            bool active = i == _lyricIndex;
            double size = _lyricFontSize + (_listenMode ? (active ? 7 : 3) : 0);

            block.FontSize = size;
            block.LineHeight = size * 1.5;
            block.Margin = new Thickness(0, 0, 0, _lyricFontSize * 0.9);

        }

        ApplyLyricEdgeFade();
        DispatcherQueue.TryEnqueue(ApplyLyricEdgeFade);
    }

    /// <summary>
    /// Fades lyrics that sit at the top or bottom edge of the viewport, the same
    /// idea as the safe band in clip frames; the state opacity is the multiplier's base.
    /// </summary>
    private void ApplyLyricEdgeFade()
    {
        if (_lyricBlocks.Count == 0) return;

        double viewport = LyricsScroll.ViewportHeight;
        if (viewport <= 0) return;

        const double fade = 56;

        for (int i = 0; i < _lyricBlocks.Count; i++)
        {
            var block = _lyricBlocks[i];
            double factor = 1;

            try
            {
                double height = block.ActualHeight;
                if (height <= 0) continue; // layout has not measured this new block yet

                double y = block.TransformToVisual(LyricsScroll).TransformPoint(new Point(0, 0)).Y;
                double top = Math.Clamp(y / fade, 0, 1);
                double bottom = Math.Clamp((viewport - (y + height)) / fade, 0, 1);
                factor = Math.Min(top, bottom);

                // An active line that is fully on screen is the thing the eye is
                // following: keep it at full strength even when it sits near the edge.
                if (i == _lyricIndex && y >= 0 && y + height <= viewport) factor = 1;
            }
            catch
            {
                // not in the visual tree yet
            }

            block.Opacity = LyricBaseOpacity(i) * factor;
        }
    }

    private double LyricBaseOpacity(int i)
    {
        if (!_lyricsTimed) return 0.82;
        if (i == _lyricIndex) return 1;
        return _listenMode && _lyricIndex >= 0 ? 0.2 : 0.34;
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_started) return;
        _started = true;

        Root.IsTabStop = true;
        Root.Focus(FocusState.Programmatic);

        // Subscribe before the first Source assignment: a cached clip can fire
        // MediaOpened before a per-open subscription would be attached.
        if (ShelfPlayerElement.MediaPlayer is { } shelfPlayer)
        {
            shelfPlayer.MediaOpened += OnShelfPlayerMediaOpened;
        }

        ApplyLayout();
        DispatcherQueue.TryEnqueue(() => ApplyLayout());

        if (!string.IsNullOrWhiteSpace(InitialPath))
        {
            await OpenPathAsync(InitialPath);
            return;
        }

        var saved = AppStateStore.Load();
        if (!string.IsNullOrWhiteSpace(saved.LastFolder) && Directory.Exists(saved.LastFolder))
        {
            await OpenFolderAsync(saved.LastFolder, saved.LastTrackPath, saved.PositionSeconds);
            return;
        }

        ShowEmptyState();
    }

    private void ShowEmptyState()
    {
        CaptionText.Text = "";
        TitleText.Opacity = 0.55;
        HintPanel.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
    }

    private void SetTransportEnabled(bool enabled)
    {
        TransportPanel.Opacity = enabled ? 1 : 0.35;
        PlayButton.IsEnabled = enabled;
        PrevButton.IsEnabled = enabled;
        NextButton.IsEnabled = enabled;
        ShuffleButton.IsEnabled = enabled;
        SeekBar.IsHitTestVisible = enabled;

        PlaylistButton.IsEnabled = enabled;
        PlaylistButton.Opacity = enabled ? 1 : 0.35;

        StudioButton.IsEnabled = enabled;
        StudioButton.Opacity = enabled ? 1 : 0.35;
    }

    // -------------------------------------------------------------- open media

    private async Task OpenPathAsync(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                await OpenFolderAsync(path);
            }
            else if (File.Exists(path) && TagReader.IsSupported(path))
            {
                await LoadTracksAsync(new List<string> { path });
            }
        }
        catch (Exception ex)
        {
            ShowHint($"打开失败：{ex.Message}");
        }
    }

    private async Task OpenFolderAsync(string folder, string? resumeTrackPath = null, double resumeSeconds = 0)
    {
        ShowHint("正在扫描音乐文件…");

        var files = await Task.Run(() =>
        {
            try
            {
                return Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                    .Where(TagReader.IsSupported)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        });

        if (files.Count == 0)
        {
            ShowHint("这个文件夹里没有找到音频文件");
            return;
        }

        _lastFolder = folder;
        await LoadTracksAsync(files, resumeTrackPath, resumeSeconds);
    }

    private async Task LoadTracksAsync(List<string> files, string? resumeTrackPath = null, double resumeSeconds = 0)
    {
        ShowHint($"正在读取 {files.Count} 首歌曲的信息…");

        var parsed = await Task.Run(() => files.Select(TagReader.Read).ToList());

        _tracks.Clear();
        _tracks.AddRange(parsed);

        for (int i = 0; i < _tracks.Count; i++)
        {
            _tracks[i].Number = i + 1;
        }

        await LoadThumbnailsAsync();
        _indicatorTrack = null;

        _shuffle = false;
        UpdateShuffleUi();
        ResetOrder(0);

        if (!string.IsNullOrEmpty(PlaylistSearch.Text)) PlaylistSearch.Text = "";
        PlaylistList.ItemsSource = null;
        PlaylistList.ItemsSource = _tracks;

        if (_playlistOpen)
        {
            RefreshPlaylist();
        }

        if (_tracks.Count > 0)
        {
            SetTransportEnabled(true);

            int resumeIndex = -1;
            if (!string.IsNullOrWhiteSpace(resumeTrackPath))
            {
                resumeIndex = _tracks.FindIndex(t => string.Equals(t.FilePath, resumeTrackPath, StringComparison.OrdinalIgnoreCase));
            }

            if (resumeIndex >= 0)
            {
                int queueIndex = _order.IndexOf(resumeIndex);
                _pointer = Math.Max(0, queueIndex);
                await LoadTrackAsync(resumeIndex, false);
                if (resumeSeconds > 0) _engine.Position = TimeSpan.FromSeconds(resumeSeconds);
            }
            else
            {
                await LoadTrackAsync(_order[0], true);
            }
        }
    }

    private async Task LoadThumbnailsAsync()
    {
        var tasks = new List<Task>();
        foreach (var track in _tracks)
        {
            if (track.Cover is { Length: > 0 })
            {
                var captured = track;
                var bytes = track.Cover;
                tasks.Add(AssignThumbnailAsync(captured, bytes));
            }
        }

        if (tasks.Count > 0) await Task.WhenAll(tasks);
    }

    private static async Task AssignThumbnailAsync(Track track, byte[] bytes)
    {
        track.CoverThumb = await CreateBitmapAsync(bytes, 72);
    }

    private async Task LoadTrackAsync(int trackIndex, bool play)
    {
        if (trackIndex < 0 || trackIndex >= _tracks.Count) return;

        int version = ++_loadVersion;
        var track = _tracks[trackIndex];
        _current = track;

        if (_indicatorTrack != null && !ReferenceEquals(_indicatorTrack, track))
        {
            _indicatorTrack.IsCurrent = false;
        }
        track.IsCurrent = true;
        _indicatorTrack = track;

        if (_clipPreviewing) StopClipPreview(false);

        if (PlaylistList.ItemsSource is IList<Track> visibleTracks)
        {
            int visibleIndex = visibleTracks.IndexOf(track);
            PlaylistList.SelectedIndex = visibleIndex;

            if (_playlistOpen && visibleIndex >= 0)
            {
                PlaylistList.ScrollIntoView(visibleTracks[visibleIndex]);
            }
        }

        TitleText.Text = track.Title;
        TitleText.Opacity = 0;
        if (!_listenMode) FadeTo(TitleText, 1, 320);
        ArtistText.Text = string.IsNullOrWhiteSpace(track.Artist) ? "未知艺术家" : track.Artist;
        AlbumText.Text = track.Album;
        AlbumText.Visibility = _isCompact || string.IsNullOrWhiteSpace(track.Album)
            ? Visibility.Collapsed
            : Visibility.Visible;
        Title = $"{track.Title} — Souvenir";

        BuildLyrics(track);
        await UpdateArtAsync(track, version);
        if (version != _loadVersion) return;

        try
        {
            _engine.Load(track.FilePath);
            if (version != _loadVersion) return;

            _failedStreak = 0;
            if (_studioOpen)
            {
                RefreshClipTab(resetRange: true);
            }

            if (play) _engine.Play();
            UpdatePlayGlyph();
        }
        catch (Exception ex)
        {
            HandleMediaFailed(ex.Message);
        }
    }

    private async Task UpdateArtAsync(Track track, int version)
    {
        if (track.Cover is { Length: > 0 })
        {
            var cover = await CreateBitmapAsync(track.Cover, 900);
            var backdrop = await CreateBitmapAsync(track.Cover, 24);
            if (version != _loadVersion) return;

            // Cross-fade using the hidden layer: put the new image there and fade it in
            // while the old layer fades out. No full-brightness frame and no black gap.
            CoverPlaceholder.Visibility = Visibility.Collapsed;

            bool useAltCover = !_coverAltActive;
            Border coverIn = useAltCover ? CoverArtAlt : CoverArt;
            Border coverOut = useAltCover ? CoverArt : CoverArtAlt;
            ImageBrush brushIn = useAltCover ? CoverBrushAlt : CoverBrush;

            brushIn.ImageSource = cover;
            coverIn.Opacity = 0;
            FadeTo(coverIn, 1, 360);
            FadeTo(coverOut, 0, 360);
            _coverAltActive = useAltCover;

            bool useAltBackdrop = !_backdropAltActive;
            Image backdropIn = useAltBackdrop ? BackdropAlt : Backdrop;
            Image backdropOut = useAltBackdrop ? Backdrop : BackdropAlt;

            backdropIn.Source = backdrop;
            backdropIn.Opacity = 0;
            FadeTo(backdropIn, BackdropOpacity, 480);
            FadeTo(backdropOut, 0, 480);
            _backdropAltActive = useAltBackdrop;
        }
        else
        {
            CoverPlaceholder.Visibility = Visibility.Visible;
            CoverBrush.ImageSource = null;
            CoverBrushAlt.ImageSource = null;
            CoverArt.Opacity = 0;
            CoverArtAlt.Opacity = 0;
            Backdrop.Source = null;
            BackdropAlt.Source = null;
            Backdrop.Opacity = 0;
            BackdropAlt.Opacity = 0;
            _coverAltActive = false;
            _backdropAltActive = false;
        }
    }

    private static async Task<BitmapImage?> CreateBitmapAsync(byte[] bytes, int decodeWidth)
    {
        try
        {
            var bitmap = new BitmapImage { DecodePixelWidth = decodeWidth };
            using var stream = new MemoryStream(bytes);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ lyrics

    private void BuildLyrics(Track track)
    {
        LyricsPanel.Children.Clear();
        _lyricBlocks.Clear();
        _lyricLines.Clear();
        _lyricIndex = -1;

        var lines = LrcParser.Parse(track.Lyrics, out _lyricsTimed);
        if (lines.Count == 0)
        {
            ShowHint("暂无歌词", "在歌曲旁放一个同名 .lrc 文件即可显示歌词");
            return;
        }

        HideHint();
        _lyricLines.AddRange(lines);
        LyricsPanel.Opacity = 0;

        foreach (var line in lines)
        {
            var block = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(line.Text) ? " " : line.Text,
                FontSize = _lyricFontSize,
                FontWeight = FontWeights.Normal,
                Foreground = ActiveLyricBrush,
                Opacity = _lyricsTimed ? 0.34 : 0.82,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = _lyricFontSize * 1.5,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(0, 0, 0, _lyricFontSize * 0.9),
                IsTextSelectionEnabled = false,
            };

            LyricsPanel.Children.Add(block);
            _lyricBlocks.Add(block);
        }

        LyricsScroll.ChangeView(null, 0, null, true);
        FadeTo(LyricsPanel, 1, 320);
        if (_listenMode) UpdateLyricTypography();
        ApplyLyricEdgeFade();
    }

    private void OnTick()
    {
        var duration = _engine.Duration;
        var position = _engine.Position;

        if (_clipPreviewing && position >= TimeSpan.FromSeconds(_clipEnd))
        {
            StopClipPreview(true);
        }

        if (_shelfPlayerOpen)
        {
            UpdateShelfPlayerUi();
            EnsureShelfPlayerFocus();
        }

        // Layout can finish after the last fade pass (new lyric blocks start at ActualHeight 0,
        // and a paused track never scrolls). Re-apply the edge fade once geometry is real.
        if (_lyricBlocks.Count > 0) ApplyLyricEdgeFade();

        if (duration.TotalSeconds > 0.5)
        {
            if (!_isSeeking)
            {
                double ratio = Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1);
                UpdateSeekUi(ratio);
                PositionText.Text = FormatTime(position);
            }

            DurationText.Text = FormatTime(duration);
        }

        _stateTickCounter++;
        if (_stateTickCounter >= 40)
        {
            _stateTickCounter = 0;
            SaveState();
        }

        if (!_lyricsTimed || _lyricLines.Count == 0) return;

        int index = -1;
        for (int i = 0; i < _lyricLines.Count; i++)
        {
            if (_lyricLines[i].Time <= position) index = i;
            else break;
        }

        SetLyricIndex(index);
    }

    private void SetLyricIndex(int index)
    {
        if (index == _lyricIndex) return;

        if (_lyricIndex >= 0 && _lyricIndex < _lyricBlocks.Count)
        {
            var previous = _lyricBlocks[_lyricIndex];
            previous.FontWeight = FontWeights.Normal;
            previous.Opacity = _listenMode ? 0.2 : 0.34;
        }

        _lyricIndex = index;

        if (index < 0 || index >= _lyricBlocks.Count)
        {
            ApplyLyricEdgeFade();
            return;
        }

        var current = _lyricBlocks[index];
        current.FontWeight = FontWeights.SemiBold;
        current.Opacity = 1;
        if (_listenMode) UpdateLyricTypography();
        ApplyLyricEdgeFade();
        ScrollToLyric(index, true);

        if (_listenMode)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_listenMode && _lyricIndex >= 0) ScrollToLyric(_lyricIndex, false);
            });
        }
    }

    private void ScrollToLyric(int index, bool animate)
    {
        if (index < 0 || index >= _lyricBlocks.Count) return;

        var block = _lyricBlocks[index];
        if (block.ActualHeight <= 0 || LyricsScroll.ViewportHeight <= 0) return;

        try
        {
            var point = block.TransformToVisual(LyricsScroll).TransformPoint(new Point(0, 0));
            double target = LyricsScroll.VerticalOffset + point.Y - (LyricsScroll.ViewportHeight - block.ActualHeight) * 0.42;
            LyricsScroll.ChangeView(null, Math.Max(0, target), null, !animate);
        }
        catch
        {
            // element not yet in the visual tree
        }
    }

    // --------------------------------------------------------------- navigation

    /// <summary>
    /// The four title-bar shortcuts belong to the home stage only. Leaf screens
    /// (Studio, shelf, shelf player, playlist drawer, listen mode) keep just
    /// their own back action, so there is never a jump between siblings.
    /// </summary>
    private void UpdateTitleBarEntries()
    {
        TitleBarButtons.Visibility = IsHome ? Visibility.Visible : Visibility.Collapsed;
        StudioTitleBarGroup.Visibility = _studioOpen ? Visibility.Visible : Visibility.Collapsed;
        Root.Focus(FocusState.Programmatic);
    }

    /// <summary>Esc / 返回: close the innermost leaf and go one step up.</summary>
    private void GoBack()
    {
        if (_shelfOpen)
        {
            if (_shelfPlayerOpen) CloseShelfPlayer();
            else ExitShelf();
        }
        else if (_studioOpen) ExitStudio();
        else if (_listenMode) ExitListen();
        else if (_playlistOpen) ClosePlaylist();
    }

    // -------------------------------------------------------------- listen mode

    private void CoverBorder_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ToggleListenMode();
    }

    private void ToggleListenMode()
    {
        if (_listenMode) ExitListen();
        else EnterListen();
    }

    private void EnterListen()
    {
        if (_current == null || !IsHome) return;

        _listenMode = true;
        UpdateTitleBarEntries();
        HideToast();
        UpdateLyricTypography();
        SetListenChromeVisible(false, animate: true);
        ScrollToLyric(_lyricIndex, false);

        _listenIdleTimer?.Stop();
        _listenIdleTimer?.Start();

        // Font sizes just changed, so scroll again after the layout pass has happened.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_listenMode) return;
            ScrollToLyric(_lyricIndex, false);
            ApplyLyricEdgeFade();
        });
    }

    private void ExitListen()
    {
        if (!_listenMode) return;

        _listenMode = false;
        UpdateTitleBarEntries();
        _listenIdleTimer?.Stop();
        ShowListenCursor();
        SetListenChromeVisible(true, animate: true);
        UpdateLyricTypography();
        if (_lyricIndex >= 0) ScrollToLyric(_lyricIndex, false);

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_listenMode) return;
            ScrollToLyric(_lyricIndex, false);
            ApplyLyricEdgeFade();
        });
    }

    private void SetListenChromeVisible(bool visible, bool animate)
    {
        UIElement[] chrome =
        {
            CaptionText, TitleText, ArtistText, AlbumText,
            TransportButtons, PositionText, DurationText,
        };

        foreach (var element in chrome)
        {
            element.IsHitTestVisible = visible;
            if (animate) FadeTo(element, visible ? 1 : 0, visible ? 240 : 320);
            else element.Opacity = visible ? 1 : 0;
        }

        _listenChromeVisible = visible;
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_listenMode) return;
        if (!_listenChromeVisible) SetListenChromeVisible(true, animate: true);
        ShowListenCursor();
        _listenIdleTimer?.Stop();
        _listenIdleTimer?.Start();
    }

    private void HideListenCursor()
    {
        if (_listenCursorHidden) return;
        ShowCursor(false);
        _listenCursorHidden = true;
    }

    private void ShowListenCursor()
    {
        if (!_listenCursorHidden) return;
        ShowCursor(true);
        _listenCursorHidden = false;
    }

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);
    // -------------------------------------------------------------- transport

    private void TogglePlay()
    {
        if (_current == null) return;

        if (_engine.IsPlaying)
        {
            _engine.Pause();
        }
        else if (_studioOpen)
        {
            // Studio's audition starts at the preview head; pause/resume keeps
            // _clipPreviewing, while reaching the end clears it so the next press
            // replays the same head-to-end span. The main transport stays hidden.
            if (_clipPreviewing)
            {
                _engine.Play();
            }
            else
            {
                StartClipPreview();
            }
        }
        else
        {
            _engine.Play();
        }

        UpdatePlayGlyph();
    }

    private void StartClipPreview()
    {
        if (_current == null) return;
        if (_engine.Duration.TotalSeconds < 5) return;

        _engine.Position = TimeSpan.FromSeconds(_auditionStart);
        _engine.Play();
        _clipPreviewing = true;
    }

    private void UpdateStudioTransport()
    {
        bool playing = _engine.IsPlaying;
        double from = _clipPreviewing
            ? Math.Clamp(_engine.Position.TotalSeconds, _clipStart, _clipEnd)
            : _auditionStart;
        double remaining = Math.Max(0, _clipEnd - from);
        string idleLabel = from <= _clipStart + 0.05
            ? "试听这一段"
            : $"试听 {FormatClock(Math.Max(1, Math.Ceiling(remaining - 0.001)))}";
        string label = playing ? "暂停试听" : idleLabel;

        StudioAuditionIcon.Glyph = playing ? "\uE769" : "\uE768";
        StudioAuditionLabel.Text = label;
        AutomationProperties.SetName(StudioAuditionButton, label);
        ToolTipService.SetToolTip(
            StudioAuditionButton,
            playing ? "暂停试听 (空格)" : "从试听起点播到选区结尾 (空格)");
    }

    private void Next()
    {
        if (_order.Count == 0) return;
        _pointer = (_pointer + 1) % _order.Count;
        _ = LoadTrackAsync(_order[_pointer], true);
    }

    private void Previous()
    {
        if (_order.Count == 0) return;

        if (_engine.Position > TimeSpan.FromSeconds(3))
        {
            _engine.Position = TimeSpan.Zero;
            return;
        }

        _pointer = (_pointer - 1 + _order.Count) % _order.Count;
        _ = LoadTrackAsync(_order[_pointer], true);
    }

    private void ResetOrder(int currentTrack)
    {
        _order = Enumerable.Range(0, _tracks.Count).ToList();

        if (_shuffle && _tracks.Count > 1)
        {
            var rest = _order.Where(i => i != currentTrack).ToList();
            ShuffleInPlace(rest);
            _order = new List<int> { currentTrack };
            _order.AddRange(rest);
        }

        _pointer = Math.Max(0, _order.IndexOf(currentTrack));
    }

    private static void ShuffleInPlace(List<int> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private void UpdateShuffleUi()
    {
        ShuffleIcon.Foreground = new SolidColorBrush(_shuffle ? Colors.White : Color.FromArgb(0x61, 0xFF, 0xFF, 0xFF));
        ShuffleButton.Background = new SolidColorBrush(_shuffle ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Colors.Transparent);
    }

    private void UpdatePlayGlyph()
    {
        bool playing = _engine.IsPlaying;
        PlayIcon.Glyph = playing ? "\uE769" : "\uE768";
        if (_current != null) CaptionText.Text = playing ? "正在播放" : "已暂停";
        UpdateStudioTransport();
    }

    private void HandleMediaFailed(string message)
    {
        _failedStreak++;

        if (_order.Count <= 1 || _failedStreak >= _order.Count)
        {
            ShowHint($"无法播放：{message}");
            return;
        }

        Next();
    }

    private void CommitSeek(PointerRoutedEventArgs e, bool apply = true)
    {
        var duration = _engine.Duration;
        if (duration.TotalSeconds <= 0.5) return;

        double width = SeekBar.ActualWidth;
        if (width <= 0) return;

        double ratio = Math.Clamp(e.GetCurrentPoint(SeekBar).Position.X / width, 0, 1);
        var target = TimeSpan.FromSeconds(duration.TotalSeconds * ratio);

        // While dragging, only move the thumb and time; the seek is applied on release
        // (a FLAC seek rebuilds the decode pipeline, so doing it on every move would lag).
        if (apply) _engine.Position = target;

        UpdateSeekUi(ratio);
        PositionText.Text = FormatTime(target);
    }

    private void UpdateSeekUi(double ratio)
    {
        double width = SeekBar.ActualWidth;
        if (width <= 0) return;

        double x = width * ratio;
        SeekFill.Width = x;
        SeekThumbDot.Margin = new Thickness(Math.Clamp(x - 5, 0, Math.Max(0, width - 10)), 0, 0, 0);
        SeekThumbDot.Opacity = _isSeeking ? 1 : 0;
    }

    // ------------------------------------------------------------------ events

    private void PlayButton_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void StudioAuditionButton_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void NextButton_Click(object sender, RoutedEventArgs e) => Next();

    private void PrevButton_Click(object sender, RoutedEventArgs e) => Previous();

    private void ShuffleButton_Click(object sender, RoutedEventArgs e)
    {
        _shuffle = !_shuffle;
        UpdateShuffleUi();

        if (_tracks.Count == 0) return;

        int currentTrack = _pointer >= 0 && _pointer < _order.Count ? _order[_pointer] : 0;
        ResetOrder(currentTrack);
    }

    private async void OpenButton_Click(object sender, RoutedEventArgs e) => await PickAndOpenAsync();

    private async Task PickAndOpenAsync()
    {
        if (!IsHome) return;

        string? folder = await FolderPickerDialog.ShowAsync(Root.XamlRoot, _lastFolder);
        if (string.IsNullOrEmpty(folder)) return;

        await OpenFolderAsync(folder);
    }

    // --------------------------------------------------------------- playlist

    private void PlaylistButton_Click(object sender, RoutedEventArgs e) => TogglePlaylist();

    private void PlaylistCloseButton_Click(object sender, RoutedEventArgs e) => ClosePlaylist();

    private void TogglePlaylist()
    {
        if (_playlistOpen)
        {
            ClosePlaylist();
            return;
        }

        if (!IsHome) return;
        OpenPlaylist();
    }

    private void OpenPlaylist()
    {
        _playlistOpen = true;
        UpdateTitleBarEntries();
        PlaylistPanel.Visibility = Visibility.Visible;
        PlaylistPanel.Opacity = 1;
        PlaylistTransform.X = 24;

        SetPanelTab(_panelTab);
        DrawerScrim.Visibility = Visibility.Visible;
        DrawerScrim.Opacity = 0;
        AnimatePlaylist(true);
    }

    private void DrawerScrim_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_playlistOpen) ClosePlaylist();
    }

    private void ClosePlaylist()
    {
        _playlistOpen = false;
        UpdateTitleBarEntries();
        StopClipPreview(false);
        AnimatePlaylist(false);
    }

    private void RefreshPlaylist()
    {
        int count = _tracks.Count;
        PlaylistCount.Text = count == 0 ? "" : $"{count} 首";
        PlaylistSearch.Visibility = count > 12 ? Visibility.Visible : Visibility.Collapsed;

        if (count == 0)
        {
            PlaylistEmpty.Text = "还没有歌曲";
            PlaylistEmpty.Visibility = Visibility.Visible;
            PlaylistList.Visibility = Visibility.Collapsed;
            return;
        }

        ApplyPlaylistFilter();
    }

    private void PlaylistSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyPlaylistFilter();

    private void ApplyPlaylistFilter()
    {
        string query = PlaylistSearch.Text.Trim();
        List<Track> list;

        if (query.Length == 0)
        {
            list = _tracks;
        }
        else
        {
            list = _tracks.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Album.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        PlaylistList.ItemsSource = list;
        PlaylistEmpty.Text = query.Length > 0 ? "没有找到匹配的歌曲" : "还没有歌曲";
        PlaylistEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PlaylistList.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        int currentTrackIndex = _pointer >= 0 && _pointer < _order.Count ? _order[_pointer] : -1;
        if (currentTrackIndex >= 0 && currentTrackIndex < _tracks.Count)
        {
            int visibleIndex = list.IndexOf(_tracks[currentTrackIndex]);
            PlaylistList.SelectedIndex = visibleIndex;
            if (visibleIndex >= 0 && _playlistOpen)
            {
                PlaylistList.ScrollIntoView(list[visibleIndex], ScrollIntoViewAlignment.Leading);
            }
        }
    }

    private void AnimatePlaylist(bool open)
    {
        _playlistStoryboard?.Stop();

        var storyboard = new Storyboard();

        var slide = new DoubleAnimation
        {
            From = open ? 24 : 0,
            To = open ? 0 : 18,
            Duration = new Duration(TimeSpan.FromMilliseconds(open ? 220 : 130)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(slide, PlaylistTransform);
        Storyboard.SetTargetProperty(slide, "X");
        storyboard.Children.Add(slide);

        var dim = new DoubleAnimation
        {
            From = open ? 0 : 1,
            To = open ? 1 : 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(open ? 220 : 130)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(dim, DrawerScrim);
        Storyboard.SetTargetProperty(dim, "Opacity");
        storyboard.Children.Add(dim);

        if (!open)
        {
            storyboard.Completed += (_, _) =>
            {
                if (!_playlistOpen)
                {
                    PlaylistPanel.Visibility = Visibility.Collapsed;
                    DrawerScrim.Visibility = Visibility.Collapsed;
                }
            };
        }

        _playlistStoryboard = storyboard;
        storyboard.Begin();
    }

    private async void PlaylistList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not Track track) return;

        int trackIndex = _tracks.IndexOf(track);
        if (trackIndex < 0) return;

        int queueIndex = _order.IndexOf(trackIndex);
        if (queueIndex >= 0) _pointer = queueIndex;

        await LoadTrackAsync(trackIndex, true);
    }

    // ------------------------------------------------------------------- clip

    private void PlaylistTabButton_Click(object sender, RoutedEventArgs e) => SetPanelTab(PanelTab.Playlist);

    private void PeqTabButton_Click(object sender, RoutedEventArgs e) => SetPanelTab(PanelTab.Peq);

    private void SetPanelTab(PanelTab tab)
    {
        _panelTab = tab;

        PlaylistView.Visibility = tab == PanelTab.Playlist ? Visibility.Visible : Visibility.Collapsed;
        PeqView.Visibility = tab == PanelTab.Peq ? Visibility.Visible : Visibility.Collapsed;

        StylePanelTab(PlaylistTabButton, PlaylistTabLabel, tab == PanelTab.Playlist);
        StylePanelTab(PeqTabButton, PeqTabLabel, tab == PanelTab.Peq);

        if (tab == PanelTab.Peq)
        {
            SyncPeqUi();
        }
        else
        {
            RefreshPlaylist();
        }
    }

    private static void StylePanelTab(Button button, TextBlock label, bool active)
    {
        button.Background = new SolidColorBrush(active ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Colors.Transparent);
        label.Foreground = new SolidColorBrush(active ? Colors.White : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    }

    private void RefreshClipTab(bool resetRange = false)
    {
        if (_current == null)
        {
            _auditionStart = 0;
            ClipPreviewHint.Text = "先选一首歌";
            ClipPreviewHint.Visibility = Visibility.Visible;
            GenerateClipButton.IsEnabled = false;
            StudioAuditionButton.IsEnabled = false;
            return;
        }

        var duration = _engine.Duration;
        double total = Math.Max(1, duration.TotalSeconds);
        ClipStatus.Visibility = Visibility.Collapsed;
        ClipSummary.Visibility = Visibility.Visible;

        bool trackChanged = !ReferenceEquals(_clipTrack, _current);
        _clipTrack = _current;

        if (trackChanged || resetRange || _clipEnd <= 0.5)
        {
            double start = Math.Clamp(Math.Floor(_engine.Position.TotalSeconds), 0, Math.Max(0, total - 3));
            _clipStart = start;
            _clipEnd = Math.Min(total, start + 30);
        }
        else
        {
            _clipStart = Math.Clamp(_clipStart, 0, Math.Max(0, total - 3));
            _clipEnd = Math.Clamp(_clipEnd, _clipStart + 3, total);
        }

        _auditionStart = _clipStart;
        UpdateClipLabels();
        UpdateStudioTransport();

        bool ready = total >= 5;
        GenerateClipButton.IsEnabled = ready;
        StudioAuditionButton.IsEnabled = ready;
        ClipPreviewHint.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        if (!ready) ClipPreviewHint.Text = "正在读取时长…";

        if (ready) _ = RenderClipThumbnailAsync();
    }

    private void UpdateClipLabels()
    {
        ClipStartText.Text = $"开始 {FormatClock(_clipStart)}";
        ClipEndText.Text = $"结束 {FormatClock(_clipEnd)}";
        ClipSummary.Text = $"选中 {FormatClock(Math.Max(0, _clipEnd - _clipStart))}";
        AutomationProperties.SetName(ClipStartThumb, $"选区起点 {FormatClock(_clipStart)}");
        AutomationProperties.SetName(ClipEndThumb, $"选区终点 {FormatClock(_clipEnd)}");
        UpdateClipRangeUi();
    }

    private void UpdateClipRangeUi()
    {
        if (_current == null) return;

        double width = ClipRangeBar.ActualWidth;
        if (width <= 0) return;

        double total = Math.Max(1, _engine.Duration.TotalSeconds);
        double inset = ClipThumbSize / 2;
        double span = Math.Max(1, width - ClipThumbSize);
        double startX = inset + span * Math.Clamp(_clipStart / total, 0, 1);
        double endX = inset + span * Math.Clamp(_clipEnd / total, 0, 1);

        Canvas.SetLeft(ClipStartThumb, startX - inset);
        Canvas.SetLeft(ClipEndThumb, endX - inset);
        Canvas.SetLeft(ClipRangeFill, startX);
        ClipRangeFill.Width = Math.Max(0, endX - startX);

        double playX = inset + span * Math.Clamp(_auditionStart / total, 0, 1);
        Canvas.SetLeft(ClipPlayhead, playX - ClipPlayhead.Width / 2);
        ClipPlayhead.Visibility = _auditionStart > _clipStart + 0.05
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ClipRangeBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateClipRangeUi();

    private static double AuditionTailStartFor(double start, double end) =>
        Math.Max(start, end - AuditionTailSeconds);

    private void ClipRangeBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_studioOpen || _current == null || _engine.Duration.TotalSeconds < 5) return;
        if (IsInsideClipThumb(e.OriginalSource as DependencyObject)) return;

        var point = e.GetCurrentPoint(ClipRangeBar);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse &&
            !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _clipScrubbing = true;
        ClipRangeBar.CapturePointer(e.Pointer);
        StopClipPreview(true);
        SetAuditionStartFromX(point.Position.X);
        UpdatePlayGlyph();
        e.Handled = true;
    }

    private void ClipRangeBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_clipScrubbing) return;
        SetAuditionStartFromX(e.GetCurrentPoint(ClipRangeBar).Position.X);
        e.Handled = true;
    }

    private void ClipRangeBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_clipScrubbing) return;
        _clipScrubbing = false;
        ClipRangeBar.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void ClipRangeBar_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _clipScrubbing = false;

    private static bool IsInsideClipThumb(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is Thumb) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void SetAuditionStartFromX(double x)
    {
        if (_current == null) return;

        double total = _engine.Duration.TotalSeconds;
        double width = ClipRangeBar.ActualWidth;
        if (total < 5 || width <= 0) return;

        double inset = ClipThumbSize / 2;
        double span = Math.Max(1, width - ClipThumbSize);
        double startX = inset + span * Math.Clamp(_clipStart / total, 0, 1);
        double endX = inset + span * Math.Clamp(_clipEnd / total, 0, 1);
        double target;

        if (x <= startX)
        {
            target = _clipStart;
        }
        else if (x >= endX)
        {
            // Clicking after the kept span is still useful: audition its tail.
            target = AuditionTailStartFor(_clipStart, _clipEnd);
        }
        else
        {
            target = (x - inset) / span * total;
        }

        target = Math.Clamp(target, _clipStart, Math.Max(_clipStart, _clipEnd - 0.25));
        if (Math.Abs(target - _auditionStart) < 0.001) return;

        _auditionStart = target;
        UpdateClipRangeUi();
        UpdateStudioTransport();
    }

    private void ClipStartThumb_PointerEntered(object sender, PointerRoutedEventArgs e) => BringClipThumbToFront(start: true);

    private void ClipEndThumb_PointerEntered(object sender, PointerRoutedEventArgs e) => BringClipThumbToFront(start: false);

    // At the 3-second minimum the two 28 DIP hit targets can overlap. Keep the
    // handle under the pointer on top so either one stays grabbable.
    private void BringClipThumbToFront(bool start)
    {
        Canvas.SetZIndex(ClipStartThumb, start ? 1 : 0);
        Canvas.SetZIndex(ClipEndThumb, start ? 0 : 1);
    }

    private void ClipStartThumb_DragDelta(object sender, DragDeltaEventArgs e) => DragClipHandle(start: true, e.HorizontalChange);

    private void ClipEndThumb_DragDelta(object sender, DragDeltaEventArgs e) => DragClipHandle(start: false, e.HorizontalChange);

    private void DragClipHandle(bool start, double horizontalChange)
    {
        double total = _engine.Duration.TotalSeconds;
        if (total < 5) return;

        double span = Math.Max(1, ClipRangeBar.ActualWidth - ClipThumbSize);
        NudgeClipHandle(start, horizontalChange * total / span);
    }

    private void NudgeClipHandle(bool start, double seconds)
    {
        double total = _engine.Duration.TotalSeconds;
        if (total < 5) return;

        double newStart = _clipStart;
        double newEnd = _clipEnd;

        if (start)
        {
            newStart = Math.Clamp(_clipStart + seconds, 0, Math.Max(0, _clipEnd - 3));
        }
        else
        {
            newEnd = Math.Clamp(_clipEnd + seconds, Math.Min(total, _clipStart + 3), total);
        }

        if (Math.Abs(newStart - _clipStart) < 0.001 && Math.Abs(newEnd - _clipEnd) < 0.001) return;

        _clipStart = newStart;
        _clipEnd = newEnd;
        _auditionStart = start
            ? newStart
            : AuditionTailStartFor(newStart, newEnd);
        UpdateClipLabels();
        StopClipPreview(true);
        UpdatePlayGlyph();
        ScheduleClipThumbnail();
    }

    private static string FormatClock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
    }

    private void ScheduleClipThumbnail()
    {
        _clipPreviewTimer ??= CreatePreviewTimer();
        _clipPreviewTimer.Stop();
        _clipPreviewTimer.Start();
    }

    private DispatcherTimer CreatePreviewTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _ = RenderClipThumbnailAsync();
        };
        return timer;
    }

    private async Task RenderClipThumbnailAsync()
    {
        if (_current == null || !_studioOpen) return;

        int version = ++_clipPreviewVersion;
        var track = _current;
        double at = _clipStart;

        try
        {
            byte[] bytes = await Task.Run(() => ClipExporter.RenderStill(track, TimeSpan.FromSeconds(at)));
            if (version != _clipPreviewVersion) return;

            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());

            if (version != _clipPreviewVersion) return;

            ClipPreviewImage.Source = bitmap;
            ClipPreviewHint.Visibility = Visibility.Collapsed;
        }
        catch
        {
            if (version != _clipPreviewVersion) return;
            ClipPreviewHint.Text = "预览生成失败";
            ClipPreviewHint.Visibility = Visibility.Visible;
        }
    }

    private void StopClipPreview(bool pause)
    {
        if (!_clipPreviewing) return;

        _clipPreviewing = false;

        if (pause && _engine.IsPlaying)
        {
            _engine.Pause();
        }

        UpdateStudioTransport();
    }

    private async void GenerateClipButton_Click(object sender, RoutedEventArgs e) => await SaveClipAsync(_exportPreset);

    private void QualityButton_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, LosslessQualityButton)) _exportPreset = ClipExportPreset.Lossless;
        else if (ReferenceEquals(sender, HighQualityButton)) _exportPreset = ClipExportPreset.High;
        else _exportPreset = ClipExportPreset.Standard;
        UpdateQualityUi();
        SaveState();
    }

    private void UpdateQualityUi()
    {
        StyleQualityButton(StandardQualityButton, StandardQualityLabel, _exportPreset == ClipExportPreset.Standard);
        StyleQualityButton(HighQualityButton, HighQualityLabel, _exportPreset == ClipExportPreset.High);
        StyleQualityButton(LosslessQualityButton, LosslessQualityLabel, _exportPreset == ClipExportPreset.Lossless);
    }

    private static void StyleQualityButton(Button button, TextBlock label, bool active)
    {
        button.Background = new SolidColorBrush(active ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Colors.Transparent);
        label.Foreground = new SolidColorBrush(active ? Colors.White : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    }

    private void AudioFadeButton_Click(object sender, RoutedEventArgs e)
    {
        _audioFade = !_audioFade;
        UpdateAudioFadeUi();
        SaveState();
    }

    private void UpdateAudioFadeUi()
    {
        AudioFadeLabel.Text = _audioFade ? "声音淡入淡出 · 开" : "声音淡入淡出 · 关";
        AutomationProperties.SetName(AudioFadeButton, _audioFade ? "声音淡入淡出，开" : "声音淡入淡出，关");
        StyleQualityButton(AudioFadeButton, AudioFadeLabel, _audioFade);
    }

    private static string FormatSampleRate(int sampleRate) =>
        sampleRate % 1000 == 0 ? $"{sampleRate / 1000} kHz" : $"{sampleRate / 1000.0:0.0#} kHz";

    private async Task SaveClipAsync(ClipExportPreset preset)
    {
        if (_current == null) return;

        var duration = _engine.Duration;
        if (duration.TotalSeconds < 5)
        {
            await ShowMessageAsync("暂时无法导出", "这首歌的时长还没准备好，等播放开始后再试。");
            return;
        }

        StopClipPreview(false);

        var track = _current;
        var start = TimeSpan.FromSeconds(_clipStart);
        var end = TimeSpan.FromSeconds(_clipEnd);
        string outputDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Souvenir");

        GenerateClipButton.IsEnabled = false;
        ClipSummary.Visibility = Visibility.Collapsed;
        ClipStatus.Visibility = Visibility.Visible;
        ClipStatus.Text = preset switch
        {
            ClipExportPreset.Lossless => "正在制作无损版…",
            ClipExportPreset.High => "正在制作高清版…",
            _ => "正在制作…",
        };

        try
        {
            string path;
            string audioQuality = "";

            if (preset == ClipExportPreset.Lossless)
            {
                var result = await ClipExporter.RenderLosslessAsync(
                    track, duration, start, end, outputDirectory, text => ClipStatus.Text = text, _peq,
                    _audioFade ? AudioFade.DefaultSeconds : 0);
                path = result.Path;
                audioQuality = $"FLAC · {result.BitsPerSample}-bit / {FormatSampleRate(result.SampleRate)}";
            }
            else
            {
                path = await ClipExporter.RenderAsync(
                    track, duration, start, end, outputDirectory, text => ClipStatus.Text = text, _peq,
                    _audioFade ? AudioFade.DefaultSeconds : 0, preset);
                if (preset == ClipExportPreset.High)
                {
                    audioQuality = $"AAC · {ClipExporter.HighAudioBitrate / 1000} kbps";
                }
            }

            ClipStatus.Visibility = Visibility.Collapsed;
            ClipSummary.Visibility = Visibility.Visible;
            await AddSouvenirAsync(track, path, start.TotalSeconds, end.TotalSeconds, audioQuality);
            string qualityMark = preset switch
            {
                ClipExportPreset.Lossless => "（无损）",
                ClipExportPreset.High => "（高清）",
                _ => "",
            };
            ShowToast($"已收进纪念品{qualityMark} · {Path.GetFileName(path)}", path);
        }
        catch (Exception ex)
        {
            ClipStatus.Text = $"导出失败：{ex.Message}";
        }
        finally
        {
            GenerateClipButton.IsEnabled = true;
        }
    }
    // ------------------------------------------------------------------ shelf

    private void ShelfButton_Click(object sender, RoutedEventArgs e) => EnterShelf();

    private void EnterShelf()
    {
        if (!IsHome) return;

        HideToast();
        _shelfOpen = true;
        UpdateTitleBarEntries();
        ContentGrid.Visibility = Visibility.Collapsed;
        StudioLayer.Visibility = Visibility.Collapsed;
        TransportPanel.Visibility = Visibility.Collapsed;
        ShelfLayer.Opacity = 0;
        ShelfLayer.Visibility = Visibility.Visible;
        FadeTo(ShelfLayer, 1, 220);
        ApplyLayout();
        _ = RefreshShelfAsync();
    }

    private void ExitShelf()
    {
        if (!_shelfOpen) return;

        CloseShelfPlayer();
        _shelfOpen = false;
        UpdateTitleBarEntries();
        ShelfLayer.Visibility = Visibility.Collapsed;
        TransportPanel.Visibility = Visibility.Visible;
        ContentGrid.Visibility = Visibility.Visible;
        ContentGrid.Opacity = 0;
        FadeTo(ContentGrid, 1, 200);
        ApplyLayout();
    }

    private void ExitShelfButton_Click(object sender, RoutedEventArgs e) => ExitShelf();

    private void ShelfEmptyStudioButton_Click(object sender, RoutedEventArgs e)
    {
        ExitShelf();
        EnterStudio();
    }

    private async Task RefreshShelfAsync()
    {
        try
        {
            _souvenirs = SouvenirStore.Load();
            if (!_shelfOpen) return;

            foreach (var item in _souvenirs)
            {
                if (item.Thumbnail != null || string.IsNullOrEmpty(item.ThumbnailPath)) continue;
                if (!File.Exists(item.ThumbnailPath)) continue;

                try
                {
                    var bitmap = new BitmapImage();
                    using var stream = File.OpenRead(item.ThumbnailPath);
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                    item.Thumbnail = bitmap;
                }
                catch
                {
                    // leave the card without a picture rather than fail the shelf
                }
            }

            if (!_shelfOpen) return;

            var groups = new List<SouvenirGroup>();
            foreach (var group in _souvenirs.GroupBy(i => (i.CreatedAt.LocalDateTime.Year, i.CreatedAt.LocalDateTime.Month)))
            {
                groups.Add(new SouvenirGroup($"{group.Key.Year} 年 {group.Key.Month} 月", group));
            }

            var viewSource = new Microsoft.UI.Xaml.Data.CollectionViewSource
            {
                IsSourceGrouped = true,
                Source = groups,
            };
            _shelfViewSource = viewSource;
            ShelfGrid.ItemsSource = viewSource.View;

            bool empty = _souvenirs.Count == 0;
            ShelfGrid.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            ShelfEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ShelfEmptyStudioButton.IsEnabled = _current != null;

            var today = DateTime.Now;
            bool onThisDay = _souvenirs.Any(i =>
            {
                var d = i.CreatedAt.LocalDateTime;
                return d.Year == today.Year - 1 && d.Month == today.Month && d.Day == today.Day;
            });
            ShelfSubtitle.Text = empty
                ? "把这一刻，收作纪念。"
                : onThisDay
                    ? $"{_souvenirs.Count} 段时光 · 去年的今天，你也曾留下一刻。"
                    : $"{_souvenirs.Count} 段时光，收在你自己的墙上。";
        }
        catch
        {
            // a broken shelf must never break the player
        }
    }

    private async void ShelfGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SouvenirItem item) return;

        if (!File.Exists(item.FilePath))
        {
            ShowToast("找不到这个纪念品的视频文件。");
            return;
        }

        try
        {
            if (_engine.IsPlaying) _engine.Pause();

            var file = await StorageFile.GetFileFromPathAsync(item.FilePath);
            ShelfPlayerTitle.Text = $"{item.Title} · {item.LengthText}" +
                (string.IsNullOrEmpty(item.AudioQualityText) ? "" : $" · {item.AudioQualityText}");
            ShelfPlayerRevealButton.Tag = item.FilePath;
            ShelfPlayerElement.Source = MediaSource.CreateFromStorageFile(file);
            ShelfPlayerLayer.Visibility = Visibility.Visible;
            _shelfPlayerOpen = true;
            ShelfPlayerPositionText.Text = "0:00";
            ShelfPlayerDurationText.Text = "0:00";
            ShelfSeekFill.Width = 0;

            // A GridView item click can leave WinUI focus on the window, outside
            // Root's visual tree, so PreviewKeyDown never sees Esc or Space. Focus
            // the back button now and once more after the layer has laid out.
            ShelfPlayerBackButton.Focus(FocusState.Programmatic);
            await Task.Delay(180);
            if (_shelfPlayerOpen) ShelfPlayerBackButton.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            ShowToast("无法播放这个纪念品：" + ex.Message);
        }
    }

    private void OnShelfPlayerMediaOpened(MediaPlayer sender, object args)
    {
        // MediaPlayerElement can take window focus while a clip opens; put it
        // back on the back button once playback is ready.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_shelfPlayerOpen) ShelfPlayerBackButton.Focus(FocusState.Programmatic);
        });
    }

    // The shelf player can lose keyboard focus to the window while the media
    // element settles. Re-assert whichever player button owns focus, or put
    // focus back on the back button, so Esc / Space reach Root.PreviewKeyDown.
    private void EnsureShelfPlayerFocus()
    {
        object? focused = FocusManager.GetFocusedElement(Root.XamlRoot);
        if (ReferenceEquals(focused, ShelfPlayerBackButton) ||
            ReferenceEquals(focused, ShelfPlayerRevealButton) ||
            ReferenceEquals(focused, ShelfPlayerPlayButton))
        {
            // The media host can leave keyboard focus on the top-level window
            // even though FocusManager still reports the button as focused.
            ((UIElement)focused).Focus(FocusState.Programmatic);
            return;
        }

        ShelfPlayerBackButton.Focus(FocusState.Programmatic);
    }

    private void ShelfPlayerBack_Click(object sender, RoutedEventArgs e) => CloseShelfPlayer();

    private void CloseShelfPlayer()
    {
        if (!_shelfPlayerOpen) return;

        _shelfPlayerOpen = false;
        _shelfSeeking = false;
        ShelfSeekThumb.Opacity = 0;
        try
        {
            ShelfPlayerElement.MediaPlayer?.Pause();
        }
        catch
        {
            // ignore
        }
        ShelfPlayerElement.Source = null;
        ShelfPlayerLayer.Visibility = Visibility.Collapsed;
        Root.Focus(FocusState.Programmatic);
    }

    private void ToggleShelfVideo()
    {
        var player = ShelfPlayerElement.MediaPlayer;
        if (player == null) return;

        var session = player.PlaybackSession;
        if (session.PlaybackState == MediaPlaybackState.Playing)
        {
            player.Pause();
        }
        else
        {
            if (session.NaturalDuration.TotalSeconds > 0.01 &&
                session.Position >= session.NaturalDuration - TimeSpan.FromMilliseconds(60))
            {
                session.Position = TimeSpan.Zero;
            }
            player.Play();
        }

        UpdateShelfPlayerUi();
    }

    private void ShelfPlayerPlayButton_Click(object sender, RoutedEventArgs e) => ToggleShelfVideo();

    private void UpdateShelfPlayerUi()
    {
        var player = ShelfPlayerElement.MediaPlayer;
        if (player == null) return;

        var session = player.PlaybackSession;
        var duration = session.NaturalDuration;
        var position = session.Position;

        if (duration.TotalSeconds > 0.01)
        {
            ShelfPlayerDurationText.Text = FormatTime(duration);
        }

        if (!_shelfSeeking && duration.TotalSeconds > 0.01)
        {
            double width = ShelfSeekBar.ActualWidth;
            double ratio = Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1);
            ShelfSeekFill.Width = width * ratio;
            ShelfSeekThumb.Margin = new Thickness(Math.Clamp(width * ratio - 5, 0, Math.Max(0, width - 10)), 0, 0, 0);
            ShelfPlayerPositionText.Text = FormatTime(position);
        }

        ShelfPlayerPlayIcon.Glyph = session.PlaybackState == MediaPlaybackState.Playing ? "\uE769" : "\uE768";
    }

    private void SeekShelfVideo(double seconds)
    {
        var session = ShelfPlayerElement.MediaPlayer?.PlaybackSession;
        if (session == null || session.NaturalDuration.TotalSeconds <= 0.01) return;

        var target = session.Position + TimeSpan.FromSeconds(seconds);
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (target > session.NaturalDuration) target = session.NaturalDuration;
        session.Position = target;
        UpdateShelfPlayerUi();
    }

    private void ShelfSeekBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_shelfPlayerOpen) return;

        _shelfSeeking = true;
        ShelfSeekBar.CapturePointer(e.Pointer);
        PreviewShelfSeek(e);
        e.Handled = true;
    }

    private void ShelfSeekBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_shelfSeeking) PreviewShelfSeek(e);
    }

    private void ShelfSeekBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_shelfSeeking) return;

        var session = ShelfPlayerElement.MediaPlayer?.PlaybackSession;
        if (session != null && session.NaturalDuration.TotalSeconds > 0.01)
        {
            double ratio = ShelfSeekRatio(e);
            session.Position = TimeSpan.FromSeconds(session.NaturalDuration.TotalSeconds * ratio);
        }

        _shelfSeeking = false;
        ShelfSeekBar.ReleasePointerCapture(e.Pointer);
        ShelfSeekThumb.Opacity = 0;
        UpdateShelfPlayerUi();
    }

    private double ShelfSeekRatio(PointerRoutedEventArgs e)
    {
        double width = ShelfSeekBar.ActualWidth;
        if (width <= 0) return 0;
        return Math.Clamp(e.GetCurrentPoint(ShelfSeekBar).Position.X / width, 0, 1);
    }

    private void PreviewShelfSeek(PointerRoutedEventArgs e)
    {
        var session = ShelfPlayerElement.MediaPlayer?.PlaybackSession;
        if (session == null) return;

        var duration = session.NaturalDuration;
        if (duration.TotalSeconds <= 0.01) return;

        double width = ShelfSeekBar.ActualWidth;
        double ratio = ShelfSeekRatio(e);
        ShelfSeekFill.Width = width * ratio;
        ShelfSeekThumb.Margin = new Thickness(Math.Clamp(width * ratio - 5, 0, Math.Max(0, width - 10)), 0, 0, 0);
        ShelfSeekThumb.Opacity = 1;
        ShelfPlayerPositionText.Text = FormatTime(TimeSpan.FromSeconds(duration.TotalSeconds * ratio));
    }

    // ---------------------------------------------------------------- souvenir actions

    private async void ShelfReturnToSong_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is SouvenirItem item)
        {
            await ReturnToSongAsync(item);
        }
    }

    private async Task ReturnToSongAsync(SouvenirItem item)
    {
        int index = _tracks.FindIndex(t => string.Equals(t.FilePath, item.SourcePath, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && !string.IsNullOrWhiteSpace(item.Title))
        {
            index = _tracks.FindIndex(t => t.Title == item.Title && t.Artist == item.Artist);
        }

        if (index < 0)
        {
            ShowToast("这首歌不在当前的播放列表里。");
            return;
        }

        ExitShelf();

        int queueIndex = _order.IndexOf(index);
        if (queueIndex >= 0) _pointer = queueIndex;

        await LoadTrackAsync(index, false);
        _engine.Position = TimeSpan.FromSeconds(Math.Clamp(item.StartSeconds, 0, Math.Max(0, _engine.Duration.TotalSeconds)));
        _engine.Play();
        UpdatePlayGlyph();
        ShowToast("回到《" + _tracks[index].Title + "》这一刻");
    }

    private void ShelfMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.DataContext is not SouvenirItem item) return;

        var menu = new MenuFlyout();

        var returnItem = new MenuFlyoutItem { Text = "回到这首歌" };
        returnItem.Click += (_, _) => _ = ReturnToSongAsync(item);
        menu.Items.Add(returnItem);

        var renameItem = new MenuFlyoutItem { Text = "重命名…" };
        renameItem.Click += (_, _) => _ = RenameSouvenirAsync(item);
        menu.Items.Add(renameItem);

        var revealItem = new MenuFlyoutItem { Text = "在文件夹中显示" };
        revealItem.Click += (_, _) => RevealInExplorer(item.FilePath);
        menu.Items.Add(revealItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var deleteItem = new MenuFlyoutItem { Text = "删除纪念品…" };
        deleteItem.Click += (_, _) => _ = DeleteSouvenirAsync(item);
        menu.Items.Add(deleteItem);

        menu.ShowAt(anchor);
    }

    private async Task RenameSouvenirAsync(SouvenirItem item)
    {
        var input = new TextBox
        {
            Text = item.Title,
            PlaceholderText = "标题",
            SelectionStart = 0,
            SelectionLength = item.Title.Length,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "重命名纪念品",
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        DialogTheme.Apply(dialog);

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string title = input.Text.Trim();
        if (title.Length == 0) return;

        item.Title = title;
        SouvenirStore.Save(_souvenirs);
        await RefreshShelfAsync();
        ShowToast("已重命名为「" + title + "」");
    }

    private async Task DeleteSouvenirAsync(SouvenirItem item)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "删除这件纪念品？",
            Content = new TextBlock
            {
                Text = $"「{item.Title}」会从纪念品墙移除，对应的视频文件也会一并删除。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF)),
            },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        DialogTheme.Apply(dialog);

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            if (!string.IsNullOrEmpty(item.FilePath) && File.Exists(item.FilePath)) File.Delete(item.FilePath);
        }
        catch
        {
            // the shelf entry still goes away
        }

        try
        {
            if (!string.IsNullOrEmpty(item.ThumbnailPath) && File.Exists(item.ThumbnailPath)) File.Delete(item.ThumbnailPath);
        }
        catch
        {
            // ignore an orphaned thumbnail
        }

        _souvenirs.RemoveAll(x => string.Equals(x.Id, item.Id, StringComparison.Ordinal));
        SouvenirStore.Save(_souvenirs);
        await RefreshShelfAsync();
        ShowToast("已删除纪念品");
    }

    private void ShelfPlayerReveal_Click(object sender, RoutedEventArgs e)
    {
        if (ShelfPlayerRevealButton.Tag is string path) RevealInExplorer(path);
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // explorer is best effort
        }
    }

    private async Task AddSouvenirAsync(Track track, string clipPath, double start, double end, string audioQuality = "")
    {
        try
        {
            string id = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(SouvenirStore.ThumbnailDirectory);
            string thumbnailPath = Path.Combine(SouvenirStore.ThumbnailDirectory, id + ".png");

            byte[]? thumbnail = null;
            try
            {
                thumbnail = await Task.Run(() => ClipExporter.RenderThumbnail(track, TimeSpan.FromSeconds(start)));
                File.WriteAllBytes(thumbnailPath, thumbnail);
            }
            catch
            {
                thumbnailPath = "";
            }

            var item = new SouvenirItem
            {
                Id = id,
                FilePath = clipPath,
                ThumbnailPath = thumbnailPath,
                SourcePath = track.FilePath,
                Title = track.Title,
                Artist = track.Artist,
                LyricLine = LyricLineAt(track, start),
                AudioQualityText = audioQuality,
                StartSeconds = start,
                EndSeconds = end,
                CreatedAt = DateTimeOffset.Now,
            };

            if (thumbnail != null)
            {
                try
                {
                    var bitmap = new BitmapImage();
                    using var stream = new MemoryStream(thumbnail);
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                    item.Thumbnail = bitmap;
                }
                catch
                {
                    // the card falls back to the plain cover block
                }
            }

            var list = SouvenirStore.Load();
            list.RemoveAll(x => string.Equals(x.FilePath, clipPath, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, item);
            SouvenirStore.Save(list);
            _souvenirs = list;
        }
        catch
        {
            // the clip is already saved; failing to shelve it must not surface as an export error
        }
    }

    private static string LyricLineAt(Track track, double seconds)
    {
        try
        {
            var lines = LrcParser.Parse(track.Lyrics, out bool timed);
            if (!timed || lines.Count == 0) return "";

            string text = "";
            foreach (var line in lines)
            {
                if (line.Time.TotalSeconds <= seconds) text = line.Text;
                else break;
            }

            return text.Trim();
        }
        catch
        {
            return "";
        }
    }
    // ------------------------------------------------------------------ studio

    private void StudioButton_Click(object sender, RoutedEventArgs e) => EnterStudio();

    private void StudioBackButton_Click(object sender, RoutedEventArgs e) => ExitStudio();

    private void EnterStudio()
    {
        if (_current == null || !IsHome) return;

        // Studio is a quiet workbench: the main transport gives way to the clip
        // range, so there is no half-hidden playback running behind it.
        if (_engine.IsPlaying) _engine.Pause();
        TransportPanel.Visibility = Visibility.Collapsed;
        _studioOpen = true;
        UpdateTitleBarEntries();
        ContentGrid.Visibility = Visibility.Collapsed;
        StudioLayer.Opacity = 0;
        StudioLayer.Visibility = Visibility.Visible;
        FadeTo(StudioLayer, 1, 220);
        UpdatePlayGlyph();
        ApplyLayout();

        _clipTrack = null;
        RefreshClipTab(resetRange: true);
        DispatcherQueue.TryEnqueue(() => ApplyLayout());
    }

    private void ExitStudio()
    {
        if (!_studioOpen) return;

        StopClipPreview(true);
        _studioOpen = false;
        UpdateTitleBarEntries();
        TransportPanel.Visibility = Visibility.Visible;
        _clipTrack = null;
        StudioLayer.Visibility = Visibility.Collapsed;
        ContentGrid.Visibility = Visibility.Visible;
        ContentGrid.Opacity = 0;
        FadeTo(ContentGrid, 1, 200);
        UpdatePlayGlyph();
        ApplyLayout();
        DispatcherQueue.TryEnqueue(() => ApplyLayout());
    }

    // --------------------------------------------------------------- equalizer

    private void BuildPeqUi()
    {
        for (int p = 0; p < PeqPresets.All.Count; p++)
        {
            var preset = PeqPresets.All[p];
            var presetLabel = new TextBlock
            {
                Text = preset.Name,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var presetButton = new Button
            {
                Width = 68,
                Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15),
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                Content = presetLabel,
            };
            AutomationProperties.SetName(presetButton, $"预设：{preset.Name}");
            presetButton.Click += (_, _) => ApplyPeqPreset(preset);

            _peqPresetButtons.Add(presetButton);
            PeqPresetBar.Children.Add(presetButton);
        }

        var typeNames = new[] { "峰值", "低架", "高架" };
        var types = new[] { PeqFilterType.Peak, PeqFilterType.LowShelf, PeqFilterType.HighShelf };
        for (int t = 0; t < types.Length; t++)
        {
            var type = types[t];
            var typeLabel = new TextBlock
            {
                Text = typeNames[t],
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var typeButton = new Button
            {
                Width = 64,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                Content = typeLabel,
            };
            AutomationProperties.SetName(typeButton, $"滤波器类型：{typeNames[t]}");
            typeButton.Click += (_, _) => SelectPeqType(type);

            _peqTypeButtons.Add(typeButton);
            PeqTypeBar.Children.Add(typeButton);
        }

        for (int i = 0; i < _peq.Bands.Count; i++)
        {
            var marker = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(Colors.White),
                IsHitTestVisible = false,
            };
            _peqMarkers.Add(marker);
            PeqCanvas.Children.Add(marker);
        }

        _peqBand = 0;
        SyncPeqUi();
    }

    private void SelectPeqBand(int index)
    {
        _peqBand = Math.Clamp(index, 0, _peq.Bands.Count - 1);
        SyncPeqUi();
    }

    private void SelectPeqType(PeqFilterType type)
    {
        if (_peq.Bands.Count == 0) return;

        var band = _peq.Bands[_peqBand];
        if (band.Type == type) return;

        band.Type = type;
        SyncPeqUi();
        CommitPeqChange();
    }

    private void ApplyPeqPreset(PeqPresets.Preset preset)
    {
        _peq.Enabled = true;
        _peq.Bands = preset.CreateBands().ToList();
        SyncPeqUi();
        CommitPeqChange();
    }

    private void UpdatePeqPresetHighlight()
    {
        var match = PeqPresets.Match(_peq);
        for (int i = 0; i < _peqPresetButtons.Count; i++)
        {
            bool active = _peq.Enabled && ReferenceEquals(PeqPresets.All[i], match);
            _peqPresetButtons[i].Background = new SolidColorBrush(active ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Colors.Transparent);
            if (_peqPresetButtons[i].Content is TextBlock text)
            {
                text.Foreground = new SolidColorBrush(active ? Colors.White : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
            }
        }
    }

    private void UpdatePeqTypeHighlight()
    {
        if (_peq.Bands.Count == 0) return;

        var current = _peq.Bands[_peqBand].Type;
        for (int i = 0; i < _peqTypeButtons.Count; i++)
        {
            bool active = i switch
            {
                0 => current == PeqFilterType.Peak,
                1 => current == PeqFilterType.LowShelf,
                _ => current == PeqFilterType.HighShelf,
            };

            _peqTypeButtons[i].Background = new SolidColorBrush(active ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Colors.Transparent);
            if (_peqTypeButtons[i].Content is TextBlock text)
            {
                text.Foreground = new SolidColorBrush(active ? Colors.White : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
            }
        }
    }

    private void UpdatePeqBandInfo()
    {
        if (_peq.Bands.Count == 0) return;

        var band = _peq.Bands[_peqBand];
        string type = band.Type switch
        {
            PeqFilterType.LowShelf => "低架",
            PeqFilterType.HighShelf => "高架",
            _ => "峰值",
        };
        string gain = $"{(band.GainDb >= 0 ? "+" : "")}{band.GainDb:0.0} dB";
        PeqBandInfo.Text = $"频段 {_peqBand + 1} · {type} · {FormatPeqFrequency(band.Frequency)} · {gain} · Q {band.Q:0.0}";
    }

    private void PeqCurve_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_peq.Bands.Count == 0) return;

        var point = e.GetCurrentPoint(PeqCanvas).Position;

        // the handle closest to the pointer (in curve space) becomes the selected band
        int nearest = 0;
        double best = double.MaxValue;
        for (int i = 0; i < _peq.Bands.Count; i++)
        {
            double x = FrequencyToSlider(_peq.Bands[i].Frequency) / 1000.0 * 300.0;
            double y = 55 - Math.Clamp(_peq.Bands[i].GainDb, -15, 15) / 15.0 * 37;
            double dx = x - point.X;
            double dy = y - point.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < best)
            {
                best = distance;
                nearest = i;
            }
        }

        _peqBand = nearest;
        _peqDragging = true;
        PeqCurveArea.CapturePointer(e.Pointer);
        SyncPeqUi();
        ApplyPeqCurveDrag(point);
        e.Handled = true;
    }

    private void PeqCurve_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_peqDragging) return;

        ApplyPeqCurveDrag(e.GetCurrentPoint(PeqCanvas).Position);
        e.Handled = true;
    }

    private void PeqCurve_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_peqDragging) return;

        _peqDragging = false;
        PeqCurveArea.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void PeqCurve_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_peq.Bands.Count == 0) return;

        int delta = e.GetCurrentPoint(PeqCanvas).Properties.MouseWheelDelta;
        if (delta == 0) return;

        var band = _peq.Bands[_peqBand];
        double factor = delta > 0 ? 1.12 : 1 / 1.12;
        band.Q = Math.Round(Math.Clamp(band.Q * factor, PeqSettings.MinQ, PeqSettings.MaxQ), 2);

        SyncPeqUi();
        CommitPeqChange();
        e.Handled = true;
    }

    private void ApplyPeqCurveDrag(Point point)
    {
        if (_peq.Bands.Count == 0) return;

        var band = _peq.Bands[_peqBand];

        double db = Math.Clamp(Math.Round((55 - point.Y) / 37.0 * 15.0 * 2) / 2, -12, 12);
        double frequency = Math.Round(SliderToFrequency(Math.Clamp(point.X / 300.0 * 1000.0, 0, 1000)));

        if (Math.Abs(band.GainDb - db) < 0.01 && Math.Abs(band.Frequency - frequency) < 0.5) return;

        band.GainDb = db;
        band.Frequency = frequency;
        _peq.Enabled = true;

        SyncPeqUi();
        CommitPeqChange();
    }

    private void SyncPeqUi()
    {
        if (_peq.Bands.Count == 0) return;

        _peqBand = Math.Clamp(_peqBand, 0, _peq.Bands.Count - 1);
        _peqSyncing = true;

        try
        {
            PeqEnableSwitch.IsOn = _peq.Enabled;
            UpdatePeqPresetHighlight();
            UpdatePeqTypeHighlight();
            UpdatePeqBandInfo();
        }
        finally
        {
            _peqSyncing = false;
        }

        UpdatePeqCurve();
    }

    private static string FormatPeqFrequency(double frequency) =>
        frequency >= 1000 ? $"{frequency / 1000:0.0} kHz" : $"{frequency:0} Hz";

    private static double SliderToFrequency(double value) =>
        PeqSettings.MinFrequency * Math.Pow(
            PeqSettings.MaxFrequency / PeqSettings.MinFrequency,
            Math.Clamp(value, 0, 1000) / 1000.0);

    private static double FrequencyToSlider(double frequency) =>
        Math.Clamp(
            1000.0 * Math.Log(Math.Clamp(frequency, PeqSettings.MinFrequency, PeqSettings.MaxFrequency) / PeqSettings.MinFrequency) /
            Math.Log(PeqSettings.MaxFrequency / PeqSettings.MinFrequency),
            0, 1000);

    private void PeqEnableSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_peqSyncing) return;

        _peq.Enabled = PeqEnableSwitch.IsOn;
        CommitPeqChange();
    }

    private void PeqResetButton_Click(object sender, RoutedEventArgs e)
    {
        _peq.ResetBands();
        SyncPeqUi();
        CommitPeqChange();
    }

    private void CommitPeqChange()
    {
        _engine.ApplyPeq(_peq);
        UpdatePeqPresetHighlight();
        UpdatePeqTypeHighlight();
        UpdatePeqBandInfo();
        UpdatePeqCurve();
        SavePeqSoon();
    }

    private void SavePeqSoon()
    {
        if (_peqSaveTimer == null)
        {
            _peqSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _peqSaveTimer.Tick += (_, _) =>
            {
                _peqSaveTimer!.Stop();
                PeqStore.Save(_peq);
            };
        }

        _peqSaveTimer.Stop();
        _peqSaveTimer.Start();
    }

    private void UpdatePeqCurve()
    {
        const int pointCount = 140;
        const double canvasWidth = 300;
        const double centerY = 55;
        const double rangeY = 37; // pixels for ±15 dB

        double sampleRate = _engine.SampleRate > 0 ? _engine.SampleRate : 48000;

        var points = new PointCollection();
        for (int i = 0; i < pointCount; i++)
        {
            double t = i / (double)(pointCount - 1);
            double frequency = PeqSettings.MinFrequency *
                Math.Pow(PeqSettings.MaxFrequency / PeqSettings.MinFrequency, t);
            double db = Math.Clamp(PeqResponse.Db(_peq, frequency, sampleRate), -15, 15);
            points.Add(new Point(t * canvasWidth, centerY - db / 15 * rangeY));
        }

        PeqCurve.Points = points;
        PeqCurve.Opacity = _peq.Enabled ? 1 : 0.28;

        for (int i = 0; i < _peqMarkers.Count && i < _peq.Bands.Count; i++)
        {
            var band = _peq.Bands[i];
            double x = FrequencyToSlider(band.Frequency) / 1000.0 * canvasWidth;
            double db = Math.Clamp(band.GainDb, -15, 15);
            double y = centerY - db / 15 * rangeY;
            double size = i == _peqBand ? 9.0 : 7.0;

            var marker = _peqMarkers[i];
            marker.Width = size;
            marker.Height = size;
            marker.Fill = new SolidColorBrush(i == _peqBand ? Colors.White : Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
            marker.Opacity = _peq.Enabled && band.Enabled ? 1 : 0.3;
            Canvas.SetLeft(marker, x - size / 2);
            Canvas.SetTop(marker, y - size / 2);
        }
    }

    private void SaveState()
    {
        if (string.IsNullOrEmpty(_lastFolder)) return;

        AppStateStore.Save(new AppState
        {
            LastFolder = _lastFolder,
            LastTrackPath = _current?.FilePath,
            PositionSeconds = _engine.Position.TotalSeconds,
            LosslessExport = _exportPreset == ClipExportPreset.Lossless,
            HighExport = _exportPreset == ClipExportPreset.High,
            AudioFade = _audioFade,
        });
    }

    private void ShowToast(string text, string? revealPath = null)
    {
        ToastText.Text = text;
        _toastPath = revealPath;
        ToastRevealButton.Visibility = string.IsNullOrEmpty(revealPath) ? Visibility.Collapsed : Visibility.Visible;

        if (_toastTimer == null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
            _toastTimer.Tick += (_, _) => HideToast();
        }

        _toastTimer.Stop();
        _toastTimer.Start();

        ToastBar.Visibility = Visibility.Visible;
        ToastBar.Opacity = 0;
        FadeTo(ToastBar, 1, 200);
    }

    private void HideToast()
    {
        _toastTimer?.Stop();
        ToastBar.Visibility = Visibility.Collapsed;
        ToastBar.Opacity = 0;
    }

    private void ToastCloseButton_Click(object sender, RoutedEventArgs e) => HideToast();

    private void ToastRevealButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_toastPath))
        {
            RevealInExplorer(_toastPath);
        }

        HideToast();
    }

    private async Task ShowMessageAsync(string title, string message, string? primaryText = null, string? revealPath = null)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                IsTextSelectionEnabled = true,
            },
            CloseButtonText = "完成",
            PrimaryButtonText = primaryText,
            DefaultButton = primaryText == null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };

        DialogTheme.Apply(dialog);

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || string.IsNullOrEmpty(revealPath)) return;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{revealPath}\"") { UseShellExecute = true });
        }
        catch
        {
            // ignore explorer failures
        }
    }

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool control = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            GoBack();
            return;
        }

        if (_studioOpen && !control && (e.Key == VirtualKey.Left || e.Key == VirtualKey.Right))
        {
            bool startFocused = ClipStartThumb.FocusState != FocusState.Unfocused;
            bool endFocused = ClipEndThumb.FocusState != FocusState.Unfocused;
            if (startFocused || endFocused)
            {
                e.Handled = true;
                NudgeClipHandle(startFocused, e.Key == VirtualKey.Right ? 1 : -1);
                return;
            }
        }

        if (_shelfOpen)
        {
            switch (e.Key)
            {
                case VirtualKey.Space:
                    e.Handled = true;
                    if (_shelfPlayerOpen) ToggleShelfVideo();
                    else TogglePlay();
                    break;
                case VirtualKey.Left when _shelfPlayerOpen:
                    e.Handled = true;
                    SeekShelfVideo(-5);
                    break;
                case VirtualKey.Right when _shelfPlayerOpen:
                    e.Handled = true;
                    SeekShelfVideo(5);
                    break;
            }
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.F when !control && IsMainStage && !_playlistOpen:
                e.Handled = true;
                ToggleListenMode();
                break;
            case VirtualKey.Space when !control:
                e.Handled = true;
                TogglePlay();
                break;
            case VirtualKey.Right when control && !_studioOpen:
                e.Handled = true;
                Next();
                break;
            case VirtualKey.Left when control && !_studioOpen:
                e.Handled = true;
                Previous();
                break;
            case VirtualKey.Right when !_studioOpen:
                e.Handled = true;
                SeekBy(5);
                break;
            case VirtualKey.Left when !_studioOpen:
                e.Handled = true;
                SeekBy(-5);
                break;
            case VirtualKey.O when control && IsHome:
                e.Handled = true;
                _ = PickAndOpenAsync();
                break;
            case VirtualKey.L when control && IsMainStage && !_listenMode:
                e.Handled = true;
                TogglePlaylist();
                break;
            case VirtualKey.S when control && IsHome:
                e.Handled = true;
                EnterStudio();
                break;
        }
    }

    private void SeekBar_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SeekTrack.Background = TrackHoverBrush;
        SeekTrack.Height = 6;
        SeekFill.Height = 6;
    }

    private void SeekBar_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isSeeking) return;

        SeekTrack.Background = TrackBrush;
        SeekTrack.Height = 4;
        SeekFill.Height = 4;
    }

    private void SeekBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var duration = _engine.Duration;
        if (duration.TotalSeconds <= 0.5) return;

        _isSeeking = true;
        SeekBar.CapturePointer(e.Pointer);
        CommitSeek(e, apply: false);
        e.Handled = true;
    }

    private void SeekBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking) return;
        CommitSeek(e, apply: false);
    }

    private void SeekBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking) return;

        CommitSeek(e);
        _isSeeking = false;
        SeekBar.ReleasePointerCapture(e.Pointer);
        SeekThumbDot.Opacity = 0;
    }

    private void SeekBy(double seconds)
    {
        var duration = _engine.Duration;
        if (duration.TotalSeconds <= 0.5) return;

        var target = _engine.Position + TimeSpan.FromSeconds(seconds);
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (target > duration) target = duration;
        _engine.Position = target;

        PositionText.Text = FormatTime(target);
        UpdateSeekUi(Math.Clamp(target.TotalSeconds / duration.TotalSeconds, 0, 1));
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        e.AcceptedOperation = DataPackageOperation.Copy;

        if (e.DragUIOverride != null)
        {
            e.DragUIOverride.Caption = "添加音乐";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsContentVisible = true;
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!IsHome) return;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();

        var folder = items.OfType<StorageFolder>().FirstOrDefault();
        if (folder != null)
        {
            await OpenFolderAsync(folder.Path);
            return;
        }

        var files = items.OfType<StorageFile>()
            .Select(f => f.Path)
            .Where(TagReader.IsSupported)
            .ToList();

        if (files.Count > 0)
        {
            await LoadTracksAsync(files);
        }
    }

    // ----------------------------------------------------------------- helpers

    private void ShowHint(string text, string? detail = null)
    {
        EmptyState.Visibility = Visibility.Collapsed;
        LyricsHint.Text = text;
        LyricsHintSub.Text = detail ?? "";
        LyricsHintSub.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        HintPanel.Visibility = Visibility.Visible;
    }

    private void HideHint() => HintPanel.Visibility = Visibility.Collapsed;

    private static void FadeTo(UIElement element, double opacity, int milliseconds)
    {
        var animation = new DoubleAnimation
        {
            To = opacity,
            Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };

        Storyboard.SetTarget(animation, element);
        Storyboard.SetTargetProperty(animation, "Opacity");

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }
}
