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
    private PeqSettings _settings = PeqSettings.CreateDefault();
    private bool _disposed;
    private bool _suppressStopped;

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
            lock (_gate)
            {
                if (_reader == null) return;
                try
                {
                    var total = _reader.TotalTime;
                    if (value < TimeSpan.Zero) value = TimeSpan.Zero;
                    if (value > total) value = total;
                    _reader.CurrentTime = value;
                }
                catch
                {
                    // seeking is best effort
                }
            }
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

        MediaFoundationReader? reader = null;
        try
        {
            reader = new MediaFoundationReader(filePath);
            var peq = new PeqProcessor(reader.ToSampleProvider());
            peq.Update(_settings);

            var output = new WasapiOut(AudioClientShareMode.Shared, 100);
            output.PlaybackStopped += OnPlaybackStopped;
            output.Init(peq);

            lock (_gate)
            {
                _reader = reader;
                _peq = peq;
                _output = output;
                _suppressStopped = false;
            }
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
}
