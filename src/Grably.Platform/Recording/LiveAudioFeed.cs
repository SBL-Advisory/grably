using System.IO.Pipes;
using System.Runtime.InteropServices;
using Grably.Core.Recording;
using Microsoft.Extensions.Logging;

namespace Grably.Platform.Recording;

/// <summary>
/// Feeds a live stream's sound to ffmpeg: a named pipe ffmpeg reads as raw 48 kHz stereo float, written on its own
/// thread with the <see cref="LiveAudioMixer"/>'s mix up to <see cref="Latency"/> behind the recording clock (late
/// packets still make it). Sample frame N of the pipe is recording time N / 48000, exactly as frame N of the video is
/// N / fps, so ffmpeg keeps them in step. Create it before ffmpeg starts (the pipe must exist when ffmpeg opens it).
/// </summary>
internal sealed class LiveAudioFeed : IDisposable
{
    /// <summary>How far behind the clock the mix is read: more than the audio packets' usual lateness.</summary>
    public static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(200);

    private readonly LiveAudioMixer _mixer;
    private readonly RecordingClock _clock;
    private readonly ILogger _logger;
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Thread _thread;
    private readonly float[] _samples = new float[AudioTrackFormat.SampleRate / 10 * AudioTrackFormat.Channels]; // 100 ms
    private long _endFrame = long.MaxValue;
    private bool _started; // ThreadState reads Background | Unstarted for a background thread, so keep our own flag

    public LiveAudioFeed(LiveAudioMixer mixer, RecordingClock clock, ILogger logger)
    {
        _mixer = mixer;
        _clock = clock;
        _logger = logger;
        var name = $"grably-audio-{Environment.ProcessId}-{Guid.NewGuid():N}";
        PipePath = $@"\\.\pipe\{name}";
        _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 16);
        _thread = new Thread(Run) { Name = "Grably live audio", IsBackground = true };
    }

    /// <summary>What ffmpeg opens as its sound input.</summary>
    public string PipePath { get; }

    public void Start()
    {
        _thread.Start();
        _started = true;
    }

    /// <summary>
    /// Writes the mix up to recording time <paramref name="end"/> (the video's length), then closes the pipe so ffmpeg
    /// sees the end of the sound. Waits up to <paramref name="limit"/>; false when the feed had to be cut short.
    /// </summary>
    public bool Finish(TimeSpan end, TimeSpan limit)
    {
        Interlocked.Exchange(ref _endFrame, Frames(end));
        if (!_started)
        {
            return true;
        }

        if (_thread.Join(TimeSpan.Zero))
        {
            return true;
        }

        if (!IsConnected())
        {
            limit = TimeSpan.FromSeconds(1); // ffmpeg never opened the sound (it failed early): nothing to finish
        }

        if (_thread.Join(limit))
        {
            return true;
        }

        _cancel.Cancel();
        _pipe.Dispose(); // a write stuck on a full pipe fails now
        _thread.Join(TimeSpan.FromSeconds(5));
        return false;
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _pipe.Dispose();
        if (_started)
        {
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        _cancel.Dispose();
    }

    private bool IsConnected()
    {
        try
        {
            return _pipe.IsConnected;
        }
        catch (ObjectDisposedException)
        {
            return true; // the feed thread just finished and closed it
        }
    }

    private static long Frames(TimeSpan time) => (long)Math.Max(0, time.TotalSeconds * AudioTrackFormat.SampleRate);

    private void Run()
    {
        try
        {
            _pipe.WaitForConnectionAsync(_cancel.Token).GetAwaiter().GetResult();
            while (true)
            {
                var end = Interlocked.Read(ref _endFrame);
                var finishing = end != long.MaxValue;
                var until = finishing ? end : Frames(_clock.Elapsed - Latency);
                var frames = _mixer.Read(until, _samples);
                if (frames > 0)
                {
                    _pipe.Write(MemoryMarshal.AsBytes(_samples.AsSpan(0, frames * AudioTrackFormat.Channels)));
                    continue; // more may be due already
                }

                if (finishing && _mixer.ReadFrame >= end)
                {
                    break;
                }

                Thread.Sleep(10);
            }

            _pipe.Flush();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            if (!_cancel.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Feeding the live stream's sound stopped");
            }
        }
        finally
        {
            try
            {
                _pipe.Dispose(); // ffmpeg sees the end of the sound
            }
            catch (IOException)
            {
                // Broken already.
            }
        }
    }
}
