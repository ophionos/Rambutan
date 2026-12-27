using System.Numerics;
using System.Runtime.InteropServices;

namespace Rambutan.Audio;

/// <summary>
/// Changes the speed of interleaved stereo without changing its pitch (WSOLA):
/// short sequences of the input are laid end to end, each started where it best
/// matches the tail of the one before, so the joins don't click or beat. Runs in
/// the device callback, so it allocates nothing after construction.
/// </summary>
/// <remarks>Not thread-safe: the reader of the track owns it.</remarks>
internal sealed class TimeStretcher
{
    private const int Channels = FfmpegDecoder.Channels;

    // 40 ms sequences joined over 8 ms, each looked for within 15 ms: the usual
    // compromise for speech, short enough not to echo and long enough for a low voice.
    private const int Sequence = FfmpegDecoder.SampleRate * 40 / 1000;
    private const int Overlap = FfmpegDecoder.SampleRate * 8 / 1000;
    private const int Seek = FfmpegDecoder.SampleRate * 15 / 1000;

    public const double MinSpeed = Rambutan.Core.Settings.PlaybackSettings.MinSpeed;
    public const double MaxSpeed = Rambutan.Core.Settings.PlaybackSettings.MaxSpeed;

    private static readonly int InputCapacity = (int)((Sequence - Overlap) * MaxSpeed) + Sequence + Seek + 1;

    private readonly float[] _input = new float[InputCapacity * Channels];
    private int _inputFrames;

    private readonly float[] _tail = new float[Overlap * Channels];
    private bool _hasTail;

    private readonly float[] _output = new float[(InputCapacity + Overlap) * Channels];
    private int _outputStart;
    private int _outputCount;

    private readonly float[] _tailMono = new float[Overlap];
    private readonly float[] _inputMono = new float[Overlap + Seek];
    private double _skipRemainder;

    /// <summary>Nothing taken from the ring is still held here.</summary>
    public bool IsEmpty => _inputFrames == 0 && !_hasTail && _outputCount == 0;

    /// <summary>Input samples taken from the ring and not yet played: what the
    /// position must be set back by.</summary>
    public int HeldSamples => _inputFrames * Channels;

    /// <summary>
    /// Fills <paramref name="destination"/> from <paramref name="ring"/> at
    /// <paramref name="speed"/>. At 1 it plays out what it holds and leaves the
    /// rest to the caller, who may read the ring directly once it is empty.
    /// </summary>
    /// <returns>Samples written; fewer than asked when the ring runs short.</returns>
    public int Read(FloatRingBuffer ring, Span<float> destination, double speed)
    {
        var written = 0;
        while (written < destination.Length)
        {
            if (_outputCount > 0)
            {
                var take = Math.Min(_outputCount, destination.Length - written);
                _output.AsSpan(_outputStart, take).CopyTo(destination[written..]);
                _outputStart += take;
                _outputCount -= take;
                written += take;
                continue;
            }

            if (speed == 1.0)
            {
                if (IsEmpty)
                    break;
                Drain();
                continue;
            }

            speed = Math.Clamp(speed, MinSpeed, MaxSpeed);
            var skip = speed * (Sequence - Overlap) + _skipRemainder;
            var skipFrames = (int)skip;
            var needed = Math.Max(skipFrames, Seek + Sequence);
            // Asked before the read: closed with samples left means a later read gets them.
            var closed = ring.IsClosed;
            Fill(ring, needed);
            if (_inputFrames < needed)
            {
                if (!closed || IsEmpty)
                    break;
                Drain();
                continue;
            }

            _skipRemainder = skip - skipFrames;
            Step(skipFrames);
        }
        return written;
    }

    private void Fill(FloatRingBuffer ring, int frames)
    {
        if (_inputFrames >= frames)
            return;
        var wanted = (frames - _inputFrames) * Channels;
        _inputFrames += ring.Read(_input.AsSpan(_inputFrames * Channels, wanted)) / Channels;
    }

    private void Step(int skipFrames)
    {
        var at = _hasTail ? BestStart(Seek) : 0;
        _outputStart = 0;
        _outputCount = 0;
        AppendJoined(at, Sequence - Overlap);
        _input.AsSpan((at + Sequence - Overlap) * Channels, Overlap * Channels).CopyTo(_tail);
        _hasTail = true;

        _inputFrames -= skipFrames;
        _input.AsSpan(skipFrames * Channels, _inputFrames * Channels).CopyTo(_input);
    }

    /// <summary>Plays out everything held, joined to the last sequence.</summary>
    private void Drain()
    {
        _outputStart = 0;
        _outputCount = 0;
        if (_inputFrames >= Overlap)
        {
            var at = _hasTail ? BestStart(Math.Min(Seek, _inputFrames - Overlap)) : 0;
            AppendJoined(at, _inputFrames - at);
        }
        else if (_hasTail)
        {
            _tail.CopyTo(_output.AsSpan());
            _outputCount = _tail.Length;
        }
        _inputFrames = 0;
        _hasTail = false;
        _skipRemainder = 0;
    }

    /// <summary>Appends <paramref name="frames"/> of input from <paramref name="at"/>,
    /// the first of them faded in over the kept tail.</summary>
    private void AppendJoined(int at, int frames)
    {
        var source = _input.AsSpan(at * Channels, frames * Channels);
        source.CopyTo(_output);
        if (_hasTail)
        {
            for (var frame = 0; frame < Overlap; frame++)
            {
                var gain = (frame + 0.5f) / Overlap;
                for (var ch = 0; ch < Channels; ch++)
                {
                    var i = frame * Channels + ch;
                    _output[i] = _tail[i] * (1 - gain) + source[i] * gain;
                }
            }
        }
        _outputCount = source.Length;
    }

    /// <summary>The frame, up to <paramref name="range"/>, where the input is most
    /// like the kept tail (normalized cross-correlation of the two channels' sum).</summary>
    private int BestStart(int range)
    {
        for (var i = 0; i < Overlap; i++)
            _tailMono[i] = _tail[i * Channels] + _tail[i * Channels + 1];
        for (var i = 0; i < Overlap + range; i++)
            _inputMono[i] = _input[i * Channels] + _input[i * Channels + 1];

        var energy = 1e-9;
        for (var i = 0; i < Overlap; i++)
            energy += _inputMono[i] * _inputMono[i];

        var best = 0;
        var bestScore = double.NegativeInfinity;
        for (var at = 0; at <= range; at++)
        {
            var score = Dot(_tailMono, _inputMono.AsSpan(at, Overlap)) / Math.Sqrt(energy);
            if (score > bestScore)
            {
                bestScore = score;
                best = at;
            }
            if (at < range)
            {
                energy += _inputMono[at + Overlap] * _inputMono[at + Overlap] - _inputMono[at] * _inputMono[at];
                energy = Math.Max(energy, 1e-9);
            }
        }
        return best;
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a);
        var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        var sum = Vector<float>.Zero;
        for (var i = 0; i < va.Length; i++)
            sum += va[i] * vb[i];
        var total = Vector.Sum(sum);
        for (var i = va.Length * Vector<float>.Count; i < a.Length; i++)
            total += a[i] * b[i];
        return total;
    }
}
