using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Ограничитель на выходе цепочки эффектов: громкий трек после EQ / Deep Bass / Bass Phase /
/// Vinyl / HFX не упирается в жёсткий срез ±1 (хрип), а плавно прибирается.
///
/// Стерео со связанным усилением (картинка не плывёт), с упреждением 2 мс: усиление начинает
/// снижаться ДО пика, поэтому срез не нужен вовсе. Атака — за время упреждения, отпускание ≈ 120 мс.
/// Пока сигнал ниже порога, ограничитель прозрачен (только задержка на 2 мс).
/// </summary>
public sealed class OutputLimiter
{
    /// <summary>Потолок: −0.5 дБFS (запас на межотсчётные пики).</summary>
    public float Ceiling { get; set; } = 0.944f;

    public double ReleaseMs { get; set; } = 120;
    public double LookaheadMs { get; set; } = 2;

    private float[] _delayL = new float[1], _delayR = new float[1];
    private float[] _need = new float[1];          // требуемое усиление для каждого кадра в окне
    private int _pos, _length = 1;
    private float _gain = 1f;
    private float _release = 0.9999f;
    private float _attackStep = 0.05f;

    /// <summary>Наибольшее снижение за последний блок, дБ (≤ 0; для диагностики).</summary>
    public float LastReductionDb { get; private set; }

    public void Configure(double sampleRate)
    {
        _length = Math.Max(1, (int)Math.Round(sampleRate * LookaheadMs / 1000.0));
        _delayL = new float[_length];
        _delayR = new float[_length];
        _need = new float[_length];
        Array.Fill(_need, 1f);
        _pos = 0;
        _gain = 1f;
        _release = (float)Math.Exp(-1.0 / (sampleRate * ReleaseMs / 1000.0));
        _attackStep = 1f / _length;
    }

    /// <summary>Забыть прошлый звук: линия задержки пуста, усиление 1.</summary>
    public void Reset()
    {
        Array.Clear(_delayL);
        Array.Clear(_delayR);
        Array.Fill(_need, 1f);
        _pos = 0;
        _gain = 1f;
    }

    public void BeginBlock() => LastReductionDb = 0;

    public void Process(ref float l, ref float r)
    {
        // требуемое усиление для нового кадра
        float peak = Math.Max(Math.Abs(l), Math.Abs(r));
        float need = peak > Ceiling ? Ceiling / peak : 1f;

        // кадр уходит в линию задержки; на выход идёт кадр, пришедший _length отсчётов назад
        float outL = _delayL[_pos], outR = _delayR[_pos];
        _delayL[_pos] = l;
        _delayR[_pos] = r;
        _need[_pos] = need;
        _pos = _pos + 1 == _length ? 0 : _pos + 1;

        // минимум требуемого усиления по всему окну упреждения (окно короткое — 96 кадров при 48 кГц)
        float target = 1f;
        for (int i = 0; i < _need.Length; i++) if (_need[i] < target) target = _need[i];

        if (target < _gain)
        {
            // атака: дойти до нужного уровня за время упреждения — к пику усиление уже снижено
            _gain = Math.Max(target, _gain - Math.Max(_attackStep * (_gain - target) * 4f, 1e-6f));
            if (_gain - target < 1e-4f) _gain = target;
        }
        else
        {
            // отпускание: плавно назад к 1
            _gain = target + (_gain - target) * _release;
        }

        // гарантия: выходной кадр никогда не выше потолка (на случай очень резкого пика)
        float g = _gain;
        float outPeak = Math.Max(Math.Abs(outL), Math.Abs(outR));
        if (outPeak * g > Ceiling) g = Ceiling / outPeak;

        if (g < 1f)
        {
            float db = 20f * MathF.Log10(g);
            if (db < LastReductionDb) LastReductionDb = db;
        }
        l = outL * g;
        r = outR * g;
    }
}
