using System.Runtime.CompilerServices;

namespace ONNX_Runner.Services.Audio.Levels;

/// <summary>Request-local power matching for the phase-altered Robot blend, without changing either endpoint.</summary>
internal sealed class RobotBlendLevelMatcher
{
    private const double MinimumPower = 1e-12;
    private const double HalfReferencePower = 1e-8;
    private const double MaximumGain = 6;
    private readonly int _hopSamples, _riseSamples, _fallSamples;
    private readonly double _inverseHop, _attack, _release, _confidenceAttack, _confidenceRelease;
    private float _amount = float.NaN;
    private double _dryWeight, _wetWeight;
    private int _pendingSamples, _rampRemaining;
    private double _dryEnergy, _dryMean, _targetSum, _mixedSum, _targetPower, _mixedPower;
    private double _activityConfidence, _gain = 1, _targetGain = 1, _gainStep;

    internal RobotBlendLevelMatcher(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        _hopSamples = Math.Max(1, (int)Math.Round(sampleRate / 1000d));
        _riseSamples = Math.Max(1, (int)Math.Round(sampleRate * 3d / 1000));
        _fallSamples = _hopSamples;
        _inverseHop = 1d / _hopSamples;
        _attack = 1 - Math.Exp(-1000d * _hopSamples / (sampleRate * 2d));
        _release = 1 - Math.Exp(-1000d * _hopSamples / (sampleRate * 3d));
        _confidenceAttack = 1 - Math.Exp(-_hopSamples / (double)_riseSamples);
        _confidenceRelease = 1 - Math.Exp(-_hopSamples / (double)_fallSamples);
    }

    internal void Prepare(float amount)
    {
        if (!float.IsFinite(amount) || amount < 0 || amount > 1)
            throw new ArgumentOutOfRangeException(nameof(amount));
        if (_amount == amount) return;
        _amount = amount;
        _dryWeight = 1 - (double)amount;
        _wetWeight = amount;
        _pendingSamples = _rampRemaining = 0;
        _dryEnergy = _dryMean = _targetSum = _mixedSum = _targetPower = _mixedPower = 0;
        _activityConfidence = _gainStep = 0;
        _gain = _targetGain = 1;
    }

    internal void Mix(ReadOnlySpan<float> dry, Span<float> wet)
    {
        if (dry.Length != wet.Length) throw new ArgumentException("Signal lengths differ.");
        if (_amount == 0) { dry.CopyTo(wet); return; }
        if (_amount == 1) return;
        for (int i = 0; i < wet.Length; i++)
            wet[i] = MixSample(dry[i], wet[i]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float MixSample(float dry, float wet)
    {
        float mixed = (float)(_dryWeight * dry + _wetWeight * wet);
        double dryPower = dry * (double)dry;
        _dryEnergy += dryPower;
        _dryMean += dry;
        // Interpolate endpoint powers, not their amplitudes or an unrelated constant level.
        _targetSum += _dryWeight * dryPower + _wetWeight * (wet * (double)wet);
        _mixedSum += mixed * (double)mixed;
        if (++_pendingSamples == _hopSamples) Advance();
        float output = (float)(mixed * _gain);
        if (_rampRemaining > 0)
        {
            _gain += _gainStep;
            if (--_rampRemaining == 0) _gain = _targetGain;
        }
        return output;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Advance()
    {
        double dry = _dryEnergy * _inverseHop, mean = _dryMean * _inverseHop;
        double activity = Math.Max(0, dry - mean * mean);
        double target = _targetSum * _inverseHop, mixed = _mixedSum * _inverseHop;
        _dryEnergy = _dryMean = _targetSum = _mixedSum = 0;
        _pendingSamples = 0;
        _targetPower += (target - _targetPower) * (target > _targetPower ? _attack : _release);
        _mixedPower += (mixed - _mixedPower) * (mixed > _mixedPower ? _attack : _release);
        double confidence = activity / (activity + MinimumPower);
        _activityConfidence += (confidence - _activityConfidence) *
            (confidence > _activityConfidence ? _confidenceAttack : _confidenceRelease);

        // Real clean-reference activity allows correction; silence and exact cancellation do not create gain.
        double squaredReference = dry * dry;
        double weight = squaredReference / (squaredReference + HalfReferencePower * HalfReferencePower) *
            _activityConfidence * (mixed / (mixed + MinimumPower));
        double measured = Math.Clamp(Math.Sqrt(_targetPower / Math.Max(_mixedPower, MinimumPower)), 1, MaximumGain);
        double next = 1 + weight * (measured - 1);
        if (next == _targetGain) return;
        _targetGain = next;
        _rampRemaining = next > _gain ? _riseSamples : _fallSamples;
        _gainStep = (_targetGain - _gain) / _rampRemaining;
    }
}
