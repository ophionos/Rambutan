namespace Rambutan.Audio;

/// <summary>
/// Power spectrum of a real signal whose length is a power of two. The samples go
/// through a complex transform of half the length (even samples as the real part,
/// odd as the imaginary), and every table is built once, so a transform on the
/// device callback neither allocates nor calls a trigonometric function.
/// Not thread-safe: the working buffers are the instance's.
/// </summary>
internal sealed class RealFft
{
    private readonly int _size;
    private readonly int _half;
    private readonly int[] _reversed;
    // e^(-2πik/size) for k below half: the last step's factors, and at a stride
    // those of every stage before it.
    private readonly float[] _cos;
    private readonly float[] _sin;
    private readonly float[] _re;
    private readonly float[] _im;

    public RealFft(int size)
    {
        if (size < 4 || !int.IsPow2(size))
            throw new ArgumentOutOfRangeException(nameof(size), size, "A power of two, at least 4.");
        _size = size;
        _half = size / 2;
        _reversed = new int[_half];
        _cos = new float[_half];
        _sin = new float[_half];
        _re = new float[_half];
        _im = new float[_half];

        for (int i = 1, j = 0; i < _half; i++)
        {
            var bit = _half >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j |= bit;
            _reversed[i] = j;
        }
        for (var k = 0; k < _half; k++)
        {
            var (sin, cos) = Math.SinCos(-2 * Math.PI * k / size);
            _cos[k] = (float)cos;
            _sin[k] = (float)sin;
        }
    }

    /// <summary>Writes the squared magnitude of each bin below the Nyquist
    /// frequency (half as many as there are samples) into <paramref name="power"/>.</summary>
    public void Power(ReadOnlySpan<float> samples, Span<float> power)
    {
        if (samples.Length != _size || power.Length != _half)
            throw new ArgumentException($"Takes {_size} samples and gives {_half} bins.");

        for (var i = 0; i < _half; i++)
        {
            var from = 2 * _reversed[i];
            _re[i] = samples[from];
            _im[i] = samples[from + 1];
        }

        for (var length = 2; length <= _half; length <<= 1)
            Stage(length);

        // Taking the two interleaved spectra apart, and joining them as the
        // transform of the whole signal.
        for (var k = 0; k < _half; k++)
        {
            var mirror = (_half - k) & (_half - 1);
            var evenRe = 0.5f * (_re[k] + _re[mirror]);
            var evenIm = 0.5f * (_im[k] - _im[mirror]);
            var oddRe = 0.5f * (_im[k] + _im[mirror]);
            var oddIm = 0.5f * (_re[mirror] - _re[k]);
            var re = evenRe + oddRe * _cos[k] - oddIm * _sin[k];
            var im = evenIm + oddRe * _sin[k] + oddIm * _cos[k];
            power[k] = re * re + im * im;
        }
    }

    /// <summary>One radix-2 Cooley–Tukey stage: joins transforms of half
    /// <paramref name="length"/> in pairs.</summary>
    private void Stage(int length)
    {
        var span = length / 2;
        var stride = _size / length;
        for (var start = 0; start < _half; start += length)
        {
            var evenRe = _re.AsSpan(start, span);
            var evenIm = _im.AsSpan(start, span);
            var oddRe = _re.AsSpan(start + span, span);
            var oddIm = _im.AsSpan(start + span, span);
            for (var k = 0; k < evenRe.Length; k++)
            {
                var cos = _cos[k * stride];
                var sin = _sin[k * stride];
                var re = oddRe[k] * cos - oddIm[k] * sin;
                var im = oddRe[k] * sin + oddIm[k] * cos;
                oddRe[k] = evenRe[k] - re;
                oddIm[k] = evenIm[k] - im;
                evenRe[k] += re;
                evenIm[k] += im;
            }
        }
    }
}
