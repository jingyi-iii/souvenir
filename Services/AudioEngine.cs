using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Souvenir.Services;

/// <summary>
/// Playback engine built on NAudio: Media Foundation decodes the file (WAV / MP3 / FLAC / M4A),
/// the sample stream runs through the PEQ biquad cascade, and WASAPI plays it to the default device.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private readonly object _gate = new();
    private MediaFoundationReader? _reader;
    private WasapiOut? _output;
    private PeqProcessor? _peq;
    private SkipSampleProvider? _skip;
    private PeqSettings _settings = PeqSettings.CreateDefault();
    private bool _disposed;
    private bool _suppressStopped;
    private string? _filePath;
    private bool _needsDiscardSeek;
    private TimeSpan _discardTarget;

    static AudioEngine()
    {
        try
        {
            MediaFoundationApi.Startup();
        }
        catch
        {
            // Media Foundation will report a proper error when a file is loaded.
        }
    }

    /// <summary>Raised when a track plays to its end (not on manual stop/load).</summary>
    public event EventHandler? PlaybackEnded;

    /// <summary>Raised after play/pause state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised for asynchronous playback failures.</summary>
    public event EventHandler<string>? Failed;

    public TimeSpan Duration
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return _reader?.TotalTime ?? TimeSpan.Zero;
                }
                catch
                {
                    return TimeSpan.Zero;
                }
            }
        }
    }

    public TimeSpan Position
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    // While the playback thread is still discarding up to the seek target,
                    // report the target so the UI (and the lyrics) agree with the user's intent.
                    if (_skip != null && _skip.SkipRemaining > 0) return _discardTarget;
                    return _reader?.CurrentTime ?? TimeSpan.Zero;
                }
                catch
                {
                    return TimeSpan.Zero;
                }
            }
        }
        set
        {
            bool resumeAfterRebuild = false;

            lock (_gate)
            {
                if (_reader == null) return;

                var total = _reader.TotalTime;
                if (value < TimeSpan.Zero) value = TimeSpan.Zero;
                if (value > total) value = total;

                if (_needsDiscardSeek)
                {
                    // Media Foundation's FLAC decoder does not honour SetCurrentPosition
                    // reliably: it reports the new time but keeps decoding from the start.
                    // Rebuild the pipeline and let the playback thread discard samples up to
                    // the target (it also runs the reads, as the source reader is bound to
                    // the apartment where it was first used).
                    resumeAfterRebuild = _output?.PlaybackState == PlaybackState.Playing;
                    try
                    {
                        if (_filePath == null) return;

                        DisposePlayback();
                        LoadPipeline(_filePath);

                        _discardTarget = value;
                        if (_skip != null)
                        {
                            var format = _skip.WaveFormat;
                            _skip.Skip((long)(value.TotalSeconds * format.SampleRate) * format.Channels);
                        }
                    }
                    catch
                    {
                        // seeking is best effort
                    }
                }
                else
                {
                    try
                    {
                        _reader.CurrentTime = value;
                    }
                    catch
                    {
                        // seeking is best effort
                    }
                }
            }

            if (resumeAfterRebuild) Play();
        }
    }

    public bool IsPlaying
    {
        get
        {
            lock (_gate)
            {
                return _output?.PlaybackState == PlaybackState.Playing;
            }
        }
    }

    public int SampleRate
    {
        get
        {
            lock (_gate)
            {
                return _reader?.WaveFormat.SampleRate ?? 0;
            }
        }
    }

    /// <summary>Updates the equalizer. Takes effect immediately, including mid-playback.</summary>
    public void ApplyPeq(PeqSettings settings)
    {
        lock (_gate)
        {
            _settings = settings.Clone();
            _peq?.Update(_settings);
        }
    }

    /// <summary>Opens <paramref name="filePath"/> and prepares it for playback. Throws on unsupported files.</summary>
    public void Load(string filePath)
    {
        DisposePlayback();

        lock (_gate)
        {
            LoadPipeline(filePath);
        }
    }

    /// <summary>Opens a file and builds reader → PEQ → skip → WASAPI. Call under the gate.</summary>
    private void LoadPipeline(string filePath)
    {
        MediaFoundationReader? reader = null;
        try
        {
            reader = new MediaFoundationReader(filePath);
            var peq = new PeqProcessor(reader.ToSampleProvider());
            peq.Update(_settings);

            var skip = new SkipSampleProvider(peq);
            var output = new WasapiOut(AudioClientShareMode.Shared, 100);
            output.PlaybackStopped += OnPlaybackStopped;
            output.Init(skip);

            _filePath = filePath;
            _needsDiscardSeek = string.Equals(Path.GetExtension(filePath), ".flac", StringComparison.OrdinalIgnoreCase);
            _reader = reader;
            _peq = peq;
            _skip = skip;
            _output = output;
            _suppressStopped = false;
        }
        catch
        {
            reader?.Dispose();
            throw;
        }
    }

    public void Play()
    {
        WasapiOut? output;
        lock (_gate)
        {
            _suppressStopped = false;
            output = _output;
        }

        if (output == null) return;

        try
        {
            output.Play();
        }
        catch (Exception ex)
        {
            Failed?.Invoke(this, ex.Message);
            return;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        WasapiOut? output;
        lock (_gate)
        {
            output = _output;
        }

        if (output == null) return;

        try
        {
            output.Pause();
        }
        catch
        {
            // ignore pause failures on a disappearing device
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        DisposePlayback();
    }

    private void DisposePlayback()
    {
        WasapiOut? output;
        MediaFoundationReader? reader;

        lock (_gate)
        {
            output = _output;
            reader = _reader;
            _output = null;
            _reader = null;
            _peq = null;
            _skip = null;
            _suppressStopped = true;
        }

        if (output != null)
        {
            output.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                output.Stop();
            }
            catch
            {
                // ignore
            }

            try
            {
                output.Dispose();
            }
            catch
            {
                // ignore
            }
        }

        try
        {
            reader?.Dispose();
        }
        catch
        {
            // ignore
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool suppress;
        lock (_gate)
        {
            if (_disposed && !_suppressStopped)
            {
                return;
            }
            suppress = _suppressStopped;
        }

        if (suppress) return;

        if (e.Exception != null)
        {
            Failed?.Invoke(this, e.Exception.Message);
            return;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        PlaybackEnded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Drops a number of samples at the start of playback. Used for FLAC seeks: the gap is
    /// decoded on the playback thread (right before audio is produced) so the Media
    /// Foundation source reader stays in the apartment where it was first read.
    /// </summary>
    private sealed class SkipSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly object _sync = new();
        private long _remaining;

        public SkipSampleProvider(ISampleProvider source)
        {
            _source = source;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public long SkipRemaining
        {
            get
            {
                lock (_sync) return _remaining;
            }
        }

        public void Skip(long samples)
        {
            lock (_sync) _remaining = Math.Max(0, samples);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            lock (_sync)
            {
                if (_remaining > 0)
                {
                    var scratch = new float[8192];
                    while (_remaining > 0)
                    {
                        int want = (int)Math.Min(scratch.Length, _remaining);
                        int discarded = _source.Read(scratch, 0, want);
                        if (discarded <= 0)
                        {
                            _remaining = 0;
                            return 0;
                        }
                        _remaining -= discarded;
                    }
                }
            }

            return _source.Read(buffer, offset, count);
        }
    }
}
