namespace Grably.Core.Recording;

/// <summary>
/// Mixes a recording's audio tracks while it runs, for a live stream. Each track hands over its samples at their
/// place on the recording timeline (sample frames since the start, as <see cref="AudioTimeline"/> puts them); the
/// stream reads the sum of all tracks, a little behind the clock so late packets still make it. Where a track has
/// nothing (loopback is silent while the PC is, a muted microphone) it adds silence, so the stream always has sound.
/// Samples are interleaved 32-bit float. Thread-safe: tracks write from their capture threads, one reader reads.
/// </summary>
public sealed class LiveAudioMixer
{
    /// <summary>Above this level the sum is gently compressed so two loud tracks do not clip.</summary>
    private const float Knee = 0.9f;

    private readonly float[][] _tracks;
    private readonly int _channels;
    private readonly long _capacity;
    private readonly object _lock = new();
    private long _readFrame;

    /// <param name="capacity">How many sample frames each track can hold ahead of the reader (2 s by default).</param>
    public LiveAudioMixer(int tracks, int channels = 2, int capacity = 96_000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tracks);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _channels = channels;
        _capacity = capacity;
        _tracks = Enumerable.Range(0, tracks).Select(_ => new float[capacity * channels]).ToArray();
    }

    /// <summary>The next sample frame the reader will produce (everything before it has gone out).</summary>
    public long ReadFrame
    {
        get
        {
            lock (_lock)
            {
                return _readFrame;
            }
        }
    }

    /// <summary>Samples dropped because they came after the reader had passed their place, or too far ahead of it.</summary>
    public long DroppedFrames { get; private set; }

    /// <summary>Adds a track's samples, starting at sample frame <paramref name="startFrame"/> of the timeline.</summary>
    public void Write(int track, long startFrame, ReadOnlySpan<float> samples)
    {
        var frames = samples.Length / _channels;
        lock (_lock)
        {
            var buffer = _tracks[track];
            for (var i = 0; i < frames; i++)
            {
                var frame = startFrame + i;
                if (frame < _readFrame || frame >= _readFrame + _capacity)
                {
                    DroppedFrames++;
                    continue;
                }

                var at = (int)(frame % _capacity) * _channels;
                for (var c = 0; c < _channels; c++)
                {
                    buffer[at + c] = samples[(i * _channels) + c];
                }
            }
        }
    }

    /// <summary>
    /// Mixes from <see cref="ReadFrame"/> up to (not including) <paramref name="untilFrame"/> into
    /// <paramref name="output"/>, at most as many frames as it holds, and moves on. Returns the frames produced.
    /// </summary>
    public int Read(long untilFrame, Span<float> output)
    {
        lock (_lock)
        {
            var frames = (int)Math.Clamp(untilFrame - _readFrame, 0, Math.Min(output.Length / _channels, _capacity));
            for (var i = 0; i < frames; i++)
            {
                var at = (int)((_readFrame + i) % _capacity) * _channels;
                for (var c = 0; c < _channels; c++)
                {
                    var sum = 0f;
                    foreach (var buffer in _tracks)
                    {
                        sum += buffer[at + c];
                        buffer[at + c] = 0; // consumed: silence until a track writes here again, a buffer length later
                    }

                    output[(i * _channels) + c] = Limit(sum);
                }
            }

            _readFrame += frames;
            return frames;
        }
    }

    /// <summary>
    /// Unchanged up to the knee, then compressed smoothly (same slope at the knee) towards <see cref="Ceiling"/>, so
    /// the result never reaches full scale however loud the sum.
    /// </summary>
    public static float Limit(float sample)
    {
        var magnitude = Math.Abs(sample);
        if (magnitude <= Knee)
        {
            return sample;
        }

        const float room = Ceiling - Knee;
        var limited = Knee + (room * MathF.Tanh((magnitude - Knee) / room));
        return MathF.CopySign(limited, sample);
    }

    /// <summary>The loudest sample the mix gives.</summary>
    public const float Ceiling = 0.99f;
}
