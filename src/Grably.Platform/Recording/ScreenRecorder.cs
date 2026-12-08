using System.Diagnostics;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Hotkeys;
using Grably.Platform.Display;
using Grably.Platform.Input;
using Grably.Core.Recording;
using Grably.Core.Settings;
using Microsoft.Extensions.Logging;
using Windows.Win32;

namespace Grably.Platform.Recording;

public sealed record RecorderOptions
{
    /// <summary>What to record; null records a test pattern (colour bars) of <see cref="PatternSize"/>.</summary>
    public CaptureTarget? Target { get; init; }

    public (int Width, int Height) PatternSize { get; init; } = (1280, 720);

    public int FrameRate { get; init; } = 30;

    public VideoQuality Quality { get; init; } = VideoQuality.High;

    /// <summary>Scale taller sources down to this height.</summary>
    public int? MaxHeight { get; init; }

    /// <summary>Convert to NV12 on the GPU (the default); false reads back BGRA and lets ffmpeg convert.</summary>
    public bool PreferNv12 { get; init; } = true;

    /// <summary>Skip the probe and use this encoder.</summary>
    public VideoEncoder? Encoder { get; init; }

    /// <summary>Record what the PC plays (loopback of the default output device, or <see cref="SystemAudioDeviceId"/>).</summary>
    public bool SystemAudio { get; init; }

    public string? SystemAudioDeviceId { get; init; }

    /// <summary>Record the microphone (the default input device, followed when it changes, or <see cref="MicrophoneDeviceId"/>).</summary>
    public bool Microphone { get; init; }

    public string? MicrophoneDeviceId { get; init; }

    /// <summary>
    /// Test pattern only: recording times at which the picture flashes white and a generated audio track beeps, to
    /// measure audio/video sync.
    /// </summary>
    public IReadOnlyList<TimeSpan>? TestSignals { get; init; }

    /// <summary>A soft disc under the pointer.</summary>
    public bool HighlightCursor { get; init; }

    /// <summary>A ring for every click.</summary>
    public bool ShowClicks { get; init; }

    public KeystrokeMode Keystrokes { get; init; } = KeystrokeMode.Off;

    /// <summary>A camera to draw into the video, where <see cref="WebcamScreenRect"/> says (the on-screen bubble's place).</summary>
    public IWebcamFrames? Webcam { get; init; }

    public Func<PixelRect?>? WebcamScreenRect { get; init; }

    public WebcamShape WebcamShape { get; init; } = WebcamShape.Circle;

    /// <summary>Test pattern only: pointer moves, clicks and keys at recording times, for the effects test.</summary>
    public IReadOnlyList<ScriptedInput>? TestInput { get; init; }

    /// <summary>What the user draws on the screen during the recording, drawn into every frame (screen pixels).</summary>
    public DrawTimeline? Drawings { get; init; }

    /// <summary>True while the pointer draws instead of clicking (any thread): those clicks get no click ring.</summary>
    public Func<bool>? DrawingNow { get; init; }

    public required string Ffmpeg { get; init; }

    /// <summary>Where the session folder (session.json and the Matroska intermediate) is created.</summary>
    public required string SessionsFolder { get; init; }

    /// <summary>
    /// Stream live as well (or instead, when <see cref="StreamTarget.KeepLocalCopy"/> is false): H.264 at the target's
    /// constant bitrate. The caller sets <see cref="FrameRate"/> and <see cref="MaxHeight"/> from the stream quality.
    /// A live stream cannot be paused.
    /// </summary>
    public StreamTarget? Stream { get; init; }

    /// <summary>The app being recorded, kept in the session file so a recovered recording still knows it.</summary>
    public CaptureSource? Source { get; init; }
}

/// <summary>A pointer position, and optionally a click or a key, at a recording time (the effects test's input).</summary>
public sealed record ScriptedInput(TimeSpan At, PixelPoint Position, MouseButtonKind? Click = null, int? Key = null, HotkeyModifiers Modifiers = HotkeyModifiers.None);

/// <param name="Composed">Frames actually drawn and read back.</param>
/// <param name="Repeats">Frames written again because the next one was late (the compositor fell behind the clock).</param>
/// <param name="Dropped">Frames not read back because the encoder was behind (the previous frame was written instead).</param>
/// <param name="DroppedAtStart">Of those, the ones in the first second, while the encoder starts up (hidden by the countdown).</param>
public sealed record RecordingResult(
    RecordingSession Session, string SessionFolder, string VideoFile, long Frames, long Composed, long Repeats, long Dropped,
    long DroppedAtStart, TimeSpan Duration, RawPixelFormat Format, double AverageComposeMilliseconds, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>
/// Records the screen (or a test pattern) to a crash-safe Matroska file:
/// Windows.Graphics.Capture, then a compositor thread that makes frame N at time N / fps from one clock, then
/// readback (NV12 converted on the GPU, or BGRA), then a writer thread feeding ffmpeg's stdin. A small pool of frame
/// buffers sits between the two threads: when the encoder falls behind, frames are repeated instead of read back,
/// so capture never waits for the encoder and the video always lasts as long as the recording.
/// </summary>
public sealed class ScreenRecorder : IAsyncDisposable
{
    /// <summary>Frame buffers between the compositor and the encoder: about 128 MB, enough to ride out the encoder's start-up.</summary>
    private const long PoolBytes = 128L * 1024 * 1024;

    private readonly RecorderOptions _options;
    private readonly ILogger _logger;
    private readonly GraphicsDevice _gpu;
    private readonly ScreenCaptureSource? _source;
    private readonly FrameCompositor _compositor;
    private readonly FfmpegProcess _ffmpeg;
    private readonly FramePacer _pacer;
    private readonly RecordingClock _clock;
    private readonly IReadOnlyList<(AudioTrackWriter Writer, IAudioSource Source)> _audio;
    private readonly object _queueLock = new();
    private readonly Queue<Frame> _queue = new();
    private readonly Stack<byte[]> _free = new();
    private readonly Thread _composeThread;
    private readonly Thread _writeThread;
    private Frame? _lastQueued;
    private Frame? _writing;
    private int _extraForWriting;
    private volatile bool _stopping;
    private Timer? _silence;
    private EffectTimeline? _effects;
    private InputMonitor? _input;
    private volatile System.Runtime.CompilerServices.StrongBox<PixelRect> _lastArea = new(default); // swapped whole between threads
    private int _scripted;
    private PixelPoint? _scriptedCursor;
    private int _disposed;
    private int _failedRaised;
    private bool _composeDone;
    private long _composed;
    private long _dropped;
    private long _droppedAtStart;
    private double _composeMilliseconds;
    private string? _error;
    private LiveAudioFeed? _feed;
    private StreamHealth? _health;
    private Thread? _progressThread;

    private ScreenRecorder(
        RecorderOptions options, ILogger logger, GraphicsDevice gpu, ScreenCaptureSource? source, FrameCompositor compositor,
        FfmpegProcess ffmpeg, RecordingSession session, string folder, RecordingClock clock,
        IReadOnlyList<(AudioTrackWriter Writer, IAudioSource Source)> audio)
    {
        _clock = clock;
        _audio = audio;
        _options = options;
        _logger = logger;
        _gpu = gpu;
        _source = source;
        _compositor = compositor;
        _ffmpeg = ffmpeg;
        Session = session;
        SessionFolder = folder;
        _pacer = new FramePacer(options.FrameRate);
        var poolSize = (int)Math.Clamp(PoolBytes / compositor.FrameBytes, 4, options.FrameRate);
        for (var i = 0; i < poolSize; i++)
        {
            _free.Push(new byte[compositor.FrameBytes]);
        }

        if (source is not null)
        {
            source.Closed += (_, _) =>
            {
                if (!_stopping)
                {
                    SourceClosed?.Invoke(this, EventArgs.Empty);
                }
            };
        }

        _composeThread = new Thread(ComposeLoop) { Name = "Grably compositor", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _writeThread = new Thread(WriteLoop) { Name = "Grably encoder feed", IsBackground = true };
    }

    /// <summary>
    /// The recorded window was closed; the caller should stop. A window closed while recording was starting has no
    /// listener yet: check <see cref="IsSourceClosed"/> after subscribing.
    /// </summary>
    public event EventHandler? SourceClosed;

    public bool IsSourceClosed => _source?.IsClosed == true;

    /// <summary>
    /// Recording stopped by itself (ffmpeg exited, frames could not be made). Raised once, on a background thread;
    /// the caller should call <see cref="StopAsync"/>, which keeps what was recorded.
    /// </summary>
    public event EventHandler<string>? Failed;

    public RecordingSession Session { get; private set; }

    public string SessionFolder { get; }

    public string VideoFile => Path.Combine(SessionFolder, RecordingSession.VideoFileName);

    /// <summary>Something went wrong that the user should know, but recording goes on (raised on a background thread).</summary>
    public event EventHandler<string>? Warning;

    /// <summary>Recording time so far, not counting pauses.</summary>
    public TimeSpan Elapsed => _clock.Elapsed;

    public bool IsPaused => _clock.IsPaused;

    /// <summary>The recording's clock now (pauses left out), or null before it starts and while paused.</summary>
    public TimeSpan? RecordingTime => _clock.At(_clock.Now());

    /// <summary>Audio tracks that could not be started (no microphone, for example); the recording goes on without them.</summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>How the live stream is doing, or null when not streaming.</summary>
    public StreamState? StreamState => _health?.State;

    /// <summary>The last problem ffmpeg reported about the live stream (the key masked), for the control bar.</summary>
    public string? StreamProblem => _health?.LastProblem;

    /// <summary>Failed connection attempts since the stream was last live; many without ever being live suggests a wrong key.</summary>
    public int StreamFailuresSinceLive => _health?.FailuresSinceLive ?? 0;

    /// <summary>The stream has been live at least once.</summary>
    public bool StreamWasLive => _health?.WasLive ?? false;

    /// <summary>The live stream's state changed (raised on a background thread).</summary>
    public event EventHandler<StreamState>? StreamStateChanged;

    /// <summary>
    /// Freezes the recording: no frames, and audio captured meanwhile is left out. Ignored while streaming: a live
    /// stream's time cannot stand still.
    /// </summary>
    public void Pause()
    {
        if (_options.Stream is null)
        {
            _clock.Pause();
        }
    }

    public void Resume() => _clock.Resume();

    /// <summary>The microphone track records silence while muted (the timeline goes on).</summary>
    public bool MicrophoneMuted
    {
        get => _audio.Any(a => a.Writer.Kind == AudioTrackKind.Microphone && a.Writer.Muted);
        set
        {
            foreach (var (writer, _) in _audio.Where(a => a.Writer.Kind == AudioTrackKind.Microphone))
            {
                writer.Muted = value;
            }
        }
    }

    /// <summary>Opens the capture, picks the encoder at the output size, starts ffmpeg and the frame clock.</summary>
    /// <exception cref="InvalidOperationException">Nothing to record, or no encoder works at any size.</exception>
    public static async Task<ScreenRecorder> StartAsync(RecorderOptions options, EncoderProbe probe, ILogger logger, CancellationToken cancellationToken = default)
    {
        if (options.Stream is not null && options.Encoder is { Codec: not "h264" } forced)
        {
            throw new ArgumentException($"A live stream needs an H.264 encoder, not {forced.Name}.", nameof(options));
        }

        var gpu = GraphicsDevice.Create();
        ScreenCaptureSource? source = null;
        FrameCompositor? compositor = null;
        try
        {
            int sourceWidth, sourceHeight;
            if (options.Target is { } target)
            {
                source = await ScreenCaptureSource.StartAsync(gpu, target);
                if (!await source.WaitForFirstFrameAsync(TimeSpan.FromSeconds(3)))
                {
                    throw new InvalidOperationException("Nothing arrived to record. Is the window minimised?");
                }

                lock (gpu.Lock)
                {
                    var content = new PixelRect(0, 0, (int)source.Latest!.Description.Width, (int)source.Latest.Description.Height);
                    var area = target.Crop is { } crop ? crop.Intersect(content) : content;
                    (sourceWidth, sourceHeight) = (area.Width, area.Height);
                }
            }
            else
            {
                (sourceWidth, sourceHeight) = options.PatternSize;
            }

            var (width, height, encoder) = await ChooseSizeAndEncoderAsync(options, probe, sourceWidth, sourceHeight, cancellationToken);
            lock (gpu.Lock)
            {
                compositor = new FrameCompositor(gpu, width, height, options.FrameRate, options.PreferNv12);
            }

            var now = DateTime.Now;
            var session = new RecordingSession
            {
                Id = RecordingSession.NewId(now),
                StartedUtc = now.ToUniversalTime(),
                Target = options.Target?.Description ?? "Test pattern",
                Width = width,
                Height = height,
                FrameRate = options.FrameRate,
                Encoder = encoder.Name,
                Source = options.Source,
            };
            var folder = Path.Combine(options.SessionsFolder, session.Id);
            Directory.CreateDirectory(folder);
            var clock = new RecordingClock();
            var relay = new WarningRelay();
            List<(AudioTrackWriter Writer, IAudioSource Source)> audio = [];
            FfmpegProcess? ffmpeg = null;
            LiveAudioFeed? feed = null;
            try
            {
                List<string> warnings;
                (audio, warnings) = StartAudio(options, folder, clock, logger, relay.Raise);
                session = session with { AudioTracks = audio.Select(a => a.Writer.FileName).ToList() };
                session.Save(folder);
                var video = Path.Combine(folder, RecordingSession.VideoFileName);
                StreamHealth? health = null;
                if (options.Stream is { } stream)
                {
                    var mixer = new LiveAudioMixer(audio.Count, AudioTrackFormat.Channels);
                    for (var i = 0; i < audio.Count; i++)
                    {
                        audio[i].Writer.Mixer = mixer;
                        audio[i].Writer.MixerTrack = i;
                    }

                    health = new StreamHealth();
                    feed = new LiveAudioFeed(mixer, clock, logger);
                    ffmpeg = FfmpegProcess.Start(
                        options.Ffmpeg,
                        FfmpegArguments.Stream(encoder, compositor.OutputFormat, width, height, options.FrameRate, stream, feed.PipePath, stream.KeepLocalCopy ? video : null),
                        withInput: true,
                        withOutput: true,
                        secrets: [stream.Key, stream.Url],
                        onErrorLine: line => relay.StreamLine(line));
                    logger.LogInformation(
                        "Streaming to {Server} at {Kbps} kb/s{Local}", Secrets.Redact(stream.Server, [stream.Key]), stream.VideoKbps,
                        stream.KeepLocalCopy ? ", keeping a local copy" : string.Empty);
                }
                else
                {
                    ffmpeg = FfmpegProcess.Start(
                        options.Ffmpeg,
                        FfmpegArguments.Encode(encoder, compositor.OutputFormat, width, height, options.FrameRate, options.Quality, video),
                        withInput: true);
                }

                logger.LogInformation(
                    "Recording {Target} from {SourceWidth}x{SourceHeight} as {Width}x{Height} at {Fps} fps with {Encoder} ({Format})",
                    options.Target?.LogDescription ?? "test pattern", sourceWidth, sourceHeight, width, height, options.FrameRate, encoder.Name,
                    compositor.OutputFormat);

                var recorder = new ScreenRecorder(options, logger, gpu, source, compositor, ffmpeg, session, folder, clock, audio)
                {
                    Warnings = warnings,
                    _feed = feed,
                    _health = health,
                };
                relay.Target = recorder;
                recorder.StartEffects(warnings);
                recorder._clock.Start(); // audio is already running, so it is ready at zero
                recorder._silence = new Timer(_ => recorder.PadSilence(), null, 500, 500);
                recorder._composeThread.Start();
                recorder._writeThread.Start();
                if (feed is not null)
                {
                    feed.Start();
                    recorder._progressThread = new Thread(recorder.ReadProgress) { Name = "Grably stream progress", IsBackground = true };
                    recorder._progressThread.Start();
                }

                return recorder;
            }
            catch
            {
                // Never leave an orphaned ffmpeg, or a session that crash recovery would take for an interrupted recording.
                ffmpeg?.Dispose();
                feed?.Dispose();
                StopAudio(audio);
                (session with { State = SessionState.Failed }).Save(folder);
                throw;
            }
        }
        catch
        {
            compositor?.Dispose();
            source?.Dispose();
            gpu.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Stops the clock, writes the last frames, waits for ffmpeg to finish the file and closes everything. An encoder
    /// that stops taking frames is killed after a while, so stopping never hangs (what was written stays playable).
    /// </summary>
    public async Task<RecordingResult> StopAsync()
    {
        if (!await JoinWorkersAsync(TimeSpan.FromSeconds(30)))
        {
            _error ??= $"ffmpeg stopped taking frames and was stopped: {_ffmpeg.Errors}";
        }

        _silence?.Dispose();
        _input?.Dispose();
        StopAudio(_audio, _pacer.Duration);
        if (_feed is { } feed && !await Task.Run(() => feed.Finish(_pacer.Duration, TimeSpan.FromSeconds(15))))
        {
            _logger.LogWarning("The stream's sound could not be finished in time");
        }

        // A stream that cannot reach the server holds ffmpeg's end in the fifo's queue; the local copy is written as it
        // goes (crash-safe Matroska), so a shorter wait loses nothing of it.
        if (!await _ffmpeg.WaitAsync(TimeSpan.FromSeconds(_options.Stream is null ? 60 : 20)))
        {
            _error ??= _options.Stream is null ? "ffmpeg did not finish the file in time." : null;
            _logger.LogWarning("ffmpeg did not finish in time and was stopped");
        }
        else if (_ffmpeg.ExitCode != 0)
        {
            _error ??= $"ffmpeg failed ({_ffmpeg.ExitCode}): {_ffmpeg.Errors}";
        }

        Session = Session with { State = _error is null ? SessionState.Finished : SessionState.Failed };
        Session.Save(SessionFolder);
        if (_error is not null)
        {
            _logger.LogError("Recording failed: {Error}", _error);
        }

        var composed = Interlocked.Read(ref _composed);
        var result = new RecordingResult(
            Session, SessionFolder, VideoFile, _pacer.Frames, composed, _pacer.Repeats, Interlocked.Read(ref _dropped),
            Interlocked.Read(ref _droppedAtStart), _pacer.Duration,
            _compositor.OutputFormat, composed == 0 ? 0 : _composeMilliseconds / composed, _error);
        _logger.LogInformation(
            "Recording stopped: {Frames} frames ({Duration}), {Repeats} repeated late, {Dropped} dropped for the encoder, {Compose:0.0} ms per frame",
            result.Frames, result.Duration, result.Repeats, result.Dropped, result.AverageComposeMilliseconds);
        await DisposeAsync();
        return result;
    }

    /// <summary>Stops the worker threads (killing ffmpeg if it hangs them) and only then frees what they use.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await JoinWorkersAsync(TimeSpan.FromSeconds(5));
        _silence?.Dispose();
        _input?.Dispose();
        StopAudio(_audio);
        _feed?.Dispose();
        _ffmpeg.Dispose();
        _progressThread?.Join(TimeSpan.FromSeconds(2));
        _source?.Dispose(); // before the device: a late capture callback must find the source closed
        lock (_gpu.Lock)
        {
            _compositor.Dispose();
        }

        _gpu.Dispose();
    }

    /// <summary>
    /// Stops the frame clock and waits for both threads. If the writer is stuck on a full pipe (ffmpeg stopped
    /// reading), ffmpeg is killed so the write fails and the thread ends. False when that was needed.
    /// </summary>
    private async Task<bool> JoinWorkersAsync(TimeSpan writerLimit)
    {
        _stopping = true;
        var clean = await Task.Run(() =>
        {
            _composeThread.Join(TimeSpan.FromSeconds(10));
            if (_writeThread.Join(writerLimit))
            {
                return true;
            }

            _ffmpeg.Kill();
            _writeThread.Join(TimeSpan.FromSeconds(10));
            return false;
        });
        return clean;
    }

    /// <summary>
    /// Writes the session's MP4: the video copied as it is (no re-encoding), the audio tracks mixed and encoded to
    /// AAC, index at the front. Also used to recover a session after a crash.
    /// </summary>
    public static async Task<string?> SaveAsMp4Async(string ffmpeg, RecordingSession session, string folder, string mp4)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(mp4))!);
        var codec = VideoEncoders.Candidates.FirstOrDefault(e => e.Name == session.Encoder)?.Codec ?? "h264";
        var tracks = session.AudioTracks
            .Select(name => Path.Combine(folder, name))
            .Where(path => File.Exists(path) && new FileInfo(path).Length > 0)
            .Select(path => (path, AudioTrackFormat.FfmpegInput))
            .ToList();
        var arguments = FfmpegArguments.Mux(Path.Combine(folder, RecordingSession.VideoFileName), tracks, mp4, codec);
        var (code, errors) = await FfmpegProcess.RunAsync(ffmpeg, arguments, TimeSpan.FromMinutes(30));
        return code == 0 ? null : $"ffmpeg could not write {Path.GetFileName(mp4)} ({code}): {errors}";
    }

    /// <summary>
    /// The output size and the first encoder that works at it. When none works at full size (NVENC H.264 stops at
    /// 4096 wide, for example), smaller sizes are tried before giving up.
    /// </summary>
    private static async Task<(int Width, int Height, VideoEncoder Encoder)> ChooseSizeAndEncoderAsync(
        RecorderOptions options, EncoderProbe probe, int sourceWidth, int sourceHeight, CancellationToken cancellationToken)
    {
        int?[] widthLimits = [null, 4096, 3840, 1920];
        foreach (var maxWidth in widthLimits)
        {
            var (width, height) = OutputSize.For(sourceWidth, sourceHeight, options.MaxHeight, maxWidth);
            if (maxWidth is not null && width >= sourceWidth)
            {
                continue; // this limit changes nothing
            }

            var encoder = options.Encoder ?? await probe.ChooseAsync(width, height, cancellationToken, options.Stream?.VideoKbps);
            if (encoder is not null)
            {
                return (width, height, encoder);
            }
        }

        throw new InvalidOperationException("No video encoder works on this PC. The log lists what each one reported.");
    }

    private void ComposeLoop()
    {
        PInvoke.timeBeginPeriod(1); // Sleep accurate to about a millisecond while recording
        try
        {
            while (!_stopping)
            {
                if (_clock.IsPaused)
                {
                    Thread.Sleep(5); // the recording time stands still; so do the frames
                    continue;
                }

                var due = _pacer.NextDue;
                var wait = due - _clock.Elapsed;
                if (wait > TimeSpan.FromMilliseconds(2))
                {
                    Thread.Sleep(wait - TimeSpan.FromMilliseconds(1));
                }

                while (_clock.Elapsed < due && !_stopping && !_clock.IsPaused)
                {
                    Thread.SpinWait(64);
                }

                if (_stopping)
                {
                    break;
                }

                if (_clock.IsPaused)
                {
                    continue;
                }

                var buffer = Rent();
                if (buffer is not null)
                {
                    var started = Stopwatch.GetTimestamp();
                    var overlay = Overlay(_pacer.NextDue); // outside the GPU lock: it reads the screen and the camera
                    var origin = default(PixelPoint);
                    if (overlay is not null && _options.Target is { } target)
                    {
                        var area = target.CurrentArea();
                        _lastArea = new(area);
                        origin = target.Crop is { } crop ? new PixelPoint(area.X - crop.X, area.Y - crop.Y) : new PixelPoint(area.X, area.Y);
                    }

                    lock (_gpu.Lock)
                    {
                        if (_source is null)
                        {
                            var at = _pacer.NextDue;
                            _compositor.DrawTestPattern(
                                _pacer.Frames,
                                _options.TestSignals?.Any(s => at >= s && at < s + TimeSpan.FromMilliseconds(100)) == true,
                                overlay);
                        }
                        else
                        {
                            _compositor.Draw(_source.Latest, _options.Target!.Crop, origin, overlay);
                        }

                        _compositor.ReadInto(buffer);
                    }

                    _composeMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    Interlocked.Increment(ref _composed);
                }

                Enqueue(buffer, _pacer.Take(_clock.Elapsed));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Recording compositor failed");
            Fail($"Making frames failed: {ex.Message}");
        }
        finally
        {
            PInvoke.timeEndPeriod(1);
            lock (_queueLock)
            {
                _composeDone = true;
                Monitor.PulseAll(_queueLock);
            }
        }
    }

    private void WriteLoop()
    {
        var input = _ffmpeg.Input;
        var bytes = _compositor.FrameBytes;
        try
        {
            while (true)
            {
                Frame frame;
                lock (_queueLock)
                {
                    while (_queue.Count == 0 && !_composeDone)
                    {
                        Monitor.Wait(_queueLock);
                    }

                    if (_queue.Count == 0)
                    {
                        break;
                    }

                    frame = _queue.Dequeue();
                    if (ReferenceEquals(frame, _lastQueued))
                    {
                        _lastQueued = null;
                    }

                    _writing = frame;
                }

                var copies = frame.Copies;
                while (copies > 0)
                {
                    for (var i = 0; i < copies; i++)
                    {
                        input.Write(frame.Buffer, 0, bytes);
                    }

                    lock (_queueLock)
                    {
                        copies = _extraForWriting; // frames repeated while this one was being written
                        _extraForWriting = 0;
                        if (copies == 0)
                        {
                            _writing = null;
                            _free.Push(frame.Buffer);
                        }
                    }
                }
            }

            input.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            if (!_stopping || _ffmpeg.HasExited)
            {
                _logger.LogError(ex, "Writing frames to ffmpeg failed");
                Fail($"ffmpeg stopped taking frames: {_ffmpeg.Errors}");
            }

            _stopping = true;
        }
        finally
        {
            try
            {
                input.Close(); // ffmpeg finishes the file when its input ends
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Already broken or killed.
            }
        }
    }

    /// <summary>Opens the audio tracks asked for. One that cannot start is left out with a warning.</summary>
    /// <summary>
    /// Sets up the cursor effects: the timeline, and the input hooks when clicks or keys are shown (only for screen
    /// recordings). Hooks that cannot be installed become a warning.
    /// </summary>
    private void StartEffects(List<string> warnings)
    {
        var o = _options;
        if (!o.HighlightCursor && !o.ShowClicks && o.Keystrokes == KeystrokeMode.Off && o.TestInput is null)
        {
            return;
        }

        _effects = new EffectTimeline(o.Keystrokes);
        if (o.Target is null || (!o.ShowClicks && o.Keystrokes == KeystrokeMode.Off))
        {
            return;
        }

        try
        {
            _lastArea = new(o.Target.ScreenArea);
            _input = new InputMonitor(mouse: o.ShowClicks, keyboard: o.Keystrokes != KeystrokeMode.Off);
            _input.ButtonDown += (position, button) =>
            {
                // Only clicks on what is being recorded, and not the ones that draw (a ring at each stroke's start).
                if (_lastArea.Value.Contains(position) && _options.DrawingNow?.Invoke() != true && _clock.At(_clock.Now()) is { } at)
                {
                    _effects.AddClick(position, button, at);
                }
            };
            _input.KeyDown += (key, modifiers, layout) =>
            {
                // Only keys typed into what is being recorded, not into another app on another screen.
                if (KeysGoToRecording() && _clock.At(_clock.Now()) is { } at)
                {
                    _effects.AddKey(key, modifiers, at, layout); // drawn into frames only; never logged
                }
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Input for cursor effects could not be watched");
            warnings.Add("Clicks and keys cannot be shown in this recording.");
        }
    }

    /// <summary>The window in front is the recorded window, or overlaps the recorded area.</summary>
    private bool KeysGoToRecording()
    {
        var foreground = WindowActions.Foreground();
        return foreground == _options.Target!.Handle
            || (WindowActions.FrameBounds(foreground) is { } bounds && !bounds.Intersect(_lastArea.Value).IsEmpty);
    }

    /// <summary>What to draw over the frame at recording time <paramref name="now"/>, or null when nothing.</summary>
    private OverlayState? Overlay(TimeSpan now)
    {
        var strokes = _options.Drawings?.At(now) ?? [];
        if (_effects is null && _options.Webcam is null && strokes.Count == 0)
        {
            return null; // nothing drawn on the screen (yet): frames go out untouched
        }

        if (_options.TestInput is { } script)
        {
            for (; _scripted < script.Count && script[_scripted].At <= now; _scripted++)
            {
                var input = script[_scripted];
                _scriptedCursor = input.Position;
                if (input.Click is { } button)
                {
                    _effects?.AddClick(input.Position, button, input.At);
                }

                if (input.Key is { } key)
                {
                    _effects?.AddKey(key, input.Modifiers, input.At);
                }
            }
        }

        return new OverlayState
        {
            Cursor = !_options.HighlightCursor ? null : _options.TestInput is not null ? _scriptedCursor : ScreenPointer.Position(),
            Ripples = _effects?.Ripples(now) ?? [],
            Caption = _effects?.Caption(now),
            Webcam = _options.Webcam?.Latest,
            WebcamRect = _options.WebcamScreenRect?.Invoke(),
            WebcamShape = _options.WebcamShape,
            Strokes = strokes,
        };
    }

    /// <summary>
    /// Keeps quiet tracks filled with silence up to shortly before now (packets can arrive a little late), so sound
    /// returning after a long silence is not preceded by one huge write on the audio thread.
    /// </summary>
    private void PadSilence()
    {
        if (_clock.IsPaused || _stopping)
        {
            return;
        }

        var upTo = _clock.Elapsed - TimeSpan.FromMilliseconds(300);
        foreach (var (writer, _) in _audio)
        {
            writer.PadTo(upTo);
        }
    }

    private static (List<(AudioTrackWriter Writer, IAudioSource Source)> Started, List<string> Warnings) StartAudio(
        RecorderOptions options, string folder, RecordingClock clock, ILogger logger, Action<string> warn)
    {
        var warnings = new List<string>();
        var wanted = new List<(AudioTrackKind Kind, string? Device)>();
        if (options.Target is null && options.TestSignals is { Count: > 0 })
        {
            wanted.Add((AudioTrackKind.TestTone, null));
        }

        if (options.SystemAudio)
        {
            wanted.Add((AudioTrackKind.System, options.SystemAudioDeviceId));
        }

        if (options.Microphone)
        {
            wanted.Add((AudioTrackKind.Microphone, options.MicrophoneDeviceId));
        }

        var started = new List<(AudioTrackWriter, IAudioSource)>();
        foreach (var (kind, device) in wanted)
        {
            var writer = new AudioTrackWriter(kind, folder, clock);
            IAudioSource source = kind == AudioTrackKind.TestTone
                ? new TestToneSource(writer, clock, options.TestSignals!)
                : new WasapiAudioSource(kind, device, writer, logger, warn);
            try
            {
                source.Start();
                started.Add((writer, source));
                logger.LogInformation("Recording {Track} audio", kind);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Microphone access turned off, no device, a driver error: record without this track.
                logger.LogWarning(ex, "{Track} audio could not be recorded", kind);
                warnings.Add(kind == AudioTrackKind.Microphone
                    ? $"{AudioDevices.MicrophoneProblem(ex)} The recording has no microphone sound."
                    : "The PC's sound could not be recorded.");
                source.Dispose();
                writer.Dispose();
            }
        }

        return (started, warnings);
    }

    /// <param name="end">Pad every track with silence to this recording time (the video's length).</param>
    private static void StopAudio(IEnumerable<(AudioTrackWriter Writer, IAudioSource Source)> audio, TimeSpan? end = null)
    {
        foreach (var (writer, source) in audio)
        {
            source.Dispose();
            if (end is { } length)
            {
                writer.Finish(length);
            }
            else
            {
                writer.Dispose();
            }
        }
    }

    /// <summary>Passes warnings from audio sources (started before the recorder exists) on to its event.</summary>
    private sealed class WarningRelay
    {
        public ScreenRecorder? Target { get; set; }

        public void Raise(string message) => Target?.Warning?.Invoke(Target, message);

        /// <summary>An ffmpeg error-output line of a stream (already masked); lines before the recorder exists are start-up chatter.</summary>
        public void StreamLine(string line) => Target?.OnStreamLine(line);
    }

    private void OnStreamLine(string line)
    {
        if (_health is { } health && health.OnLine(line))
        {
            ReportStreamState(health);
        }
    }

    private void ReportStreamState(StreamHealth health)
    {
        var state = health.State;
        if (state is Grably.Core.Recording.StreamState.Live)
        {
            _logger.LogInformation("The stream is live");
        }
        else
        {
            _logger.LogWarning("The stream is {State}: {Problem}", state, health.LastProblem); // masked by FfmpegProcess
        }

        StreamStateChanged?.Invoke(this, state);
    }

    /// <summary>Reads ffmpeg's progress reports (<c>key=value</c> lines, one block a second) for the stream's health.</summary>
    private void ReadProgress()
    {
        try
        {
            // The tee muxer has no size of its own, so ffmpeg's bitrate and total_size are N/A: only the time is used.
            using var reader = new StreamReader(_ffmpeg.Output);
            var outTime = TimeSpan.Zero;
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), out var micros))
                {
                    outTime = TimeSpan.FromTicks(micros * 10);
                }
                else if (line.StartsWith("progress=", StringComparison.Ordinal) && _health is { } health && health.OnProgress(outTime))
                {
                    ReportStreamState(health);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // ffmpeg ended or was killed.
        }
    }

    private void Fail(string error)
    {
        _error ??= error;
        _stopping = true;
        if (Interlocked.Exchange(ref _failedRaised, 1) == 0)
        {
            Failed?.Invoke(this, error);
        }
    }

    private byte[]? Rent()
    {
        lock (_queueLock)
        {
            return _free.Count > 0 ? _free.Pop() : null;
        }
    }

    /// <summary>Queues a frame; without a buffer (the encoder is behind) the newest frame is repeated instead.</summary>
    private void Enqueue(byte[]? buffer, int copies)
    {
        lock (_queueLock)
        {
            if (buffer is not null)
            {
                var frame = new Frame(buffer, copies);
                _queue.Enqueue(frame);
                _lastQueued = frame;
                Monitor.Pulse(_queueLock);
                return;
            }

            _dropped += copies;
            if (_clock.Elapsed < TimeSpan.FromSeconds(1))
            {
                _droppedAtStart += copies;
            }
            if (_lastQueued is not null)
            {
                _lastQueued.Copies += copies;
            }
            else if (_writing is not null)
            {
                _extraForWriting += copies;
            }
        }
    }

    private sealed class Frame(byte[] buffer, int copies)
    {
        public byte[] Buffer { get; } = buffer;

        public int Copies { get; set; } = copies;
    }
}
