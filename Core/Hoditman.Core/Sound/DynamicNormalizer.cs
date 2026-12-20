using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Dynamic Normalizer: выравнивает громкость между треками.
/// В прошивке — ro.effect.dynamic_normalizer.enabled + таблицы vendor/etc/Drangepara*.bin,
/// которые подбираются под кодек и битрейт (MP3 128/160/192, AAC 64/128/256).
/// Здесь — AGC с упреждением; когда разберём Drange-таблицы, подставим их параметры.
/// </summary>
public sealed class DynamicNormalizer
{
    private double _sampleRate = 48_000;
    private float _envelopeDb = -18f;
    private float _gainDb;

    public bool Enabled { get; private set; }
    public float TargetDb { get; set; } = -18f;
    public float MaxBoostDb { get; set; } = 12f;
    public float MaxCutDb { get; set; } = -12f;
    /// <summary>Скорость сжатия/восстановления, дБ в секунду.</summary>
    public float AttackDbPerSec { get; set; } = 6f;
    public float ReleaseDbPerSec { get; set; } = 1.5f;

    public float CurrentGainDb => _gainDb;

    public void Configure(double sampleRate) => _sampleRate = sampleRate;

    /// <summary>Забыть прошлый звук: усиление снова подбирается с нуля.</summary>
    public void Reset()
    {
        _envelopeDb = TargetDb;
        _gainDb = 0;
    }

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        if (!enabled) { _envelopeDb = TargetDb; _gainDb = 0; }
    }

    /// <summary>Стерео со связанным усилением: уровень — больший из каналов, усиление общее.</summary>
    public void Process(ref float l, ref float r)
    {
        if (!Enabled) return;
        float g = Gain(Math.Max(Math.Abs(l), Math.Abs(r)));
        l *= g;
        r *= g;
    }

    private float Gain(float level)
    {
        float levelDb = 20f * MathF.Log10(Math.Max(level, 1e-6f));
        // сглаживание огибающей по времени
        float dt = (float)(1.0 / _sampleRate);
        float rate = levelDb > _envelopeDb ? AttackDbPerSec : ReleaseDbPerSec;
        _envelopeDb += Math.Clamp(levelDb - _envelopeDb, -rate * dt, rate * dt) * 8f;

        float wanted = Math.Clamp(TargetDb - _envelopeDb, MaxCutDb, MaxBoostDb);
        _gainDb += (wanted - _gainDb) * Math.Clamp(dt * 4f, 0f, 1f);
        return MathF.Pow(10f, _gainDb / 20f);
    }
}
