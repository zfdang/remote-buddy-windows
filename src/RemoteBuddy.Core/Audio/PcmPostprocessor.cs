// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Audio;

/// <summary>
/// Post-processes decoded 16-bit PCM audio samples.
/// Applies a 3-tap causal binomial FIR filter across frame boundaries to suppress
/// 4-bit IMA ADPCM stepping noise, optional first-order DC blocking for remotes
/// with persistent ADPCM DC offset, followed by digital gain scaling and hard clipping.
/// </summary>
public sealed class PcmPostprocessor
{
    private const double DcBlockerPole = 0.99;

    private int? _previous;
    private int? _preceding;
    private double _dcPrevInput;
    private double _dcPrevOutput;

    public void Reset()
    {
        _previous = null;
        _preceding = null;
        _dcPrevInput = 0;
        _dcPrevOutput = 0;
    }

    public void Process(Span<short> samples, float gain, bool removeDC = false)
    {
        float safeGain = float.IsFinite(gain) ? Math.Clamp(gain, 0.1f, 20.0f) : 1.0f;
        for (int i = 0; i < samples.Length; i++)
        {
            int value = samples[i];
            int last = _previous ?? value;
            int beforeLast = _preceding ?? last;
            int sum = beforeLast + 2 * last + value;
            int filtered = sum / 4;
            _preceding = last;
            _previous = value;

            int scaled;
            if (removeDC)
            {
                double y = filtered - _dcPrevInput + DcBlockerPole * _dcPrevOutput;
                _dcPrevInput = filtered;
                _dcPrevOutput = y;
                scaled = (int)Math.Round(y * safeGain, MidpointRounding.ToEven);
            }
            else
            {
                scaled = (int)MathF.Round(filtered * safeGain, MidpointRounding.ToEven);
            }
            samples[i] = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
        }
    }
}
