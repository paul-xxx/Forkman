using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Пасхалка. У дешёвых кассетников не было направляющих: лента гуляла, головка цепляла соседнюю
/// дорожку, и сквозь песню на несколько секунд проступала вторая сторона — задом наперёд.
/// Здесь примерно раз в полчаса игры звучит кусок того, что слушали раньше: глухо и в реверсе.
/// Отсчёт и запись переживают смену трека, поэтому обычно это другая песня.
/// </summary>
internal sealed class TapeSideB
{
    private const int StoreRate = 22_050;
    private const double Length = 6;                       // секунд записи
    private readonly float[] _store = new float[(int)(StoreRate * Length)];
    private FastRandom _rnd = new(0xB51DE);
    private double _sampleRate = 48_000, _clock, _captureAt, _playAt;
    private bool _captured;
    private double _index, _left;                          // место в записи; сколько ещё звучать (0 — молчит)
    private float _low, _low2, _loudest;

    /// <summary>Средний промежуток, секунды.</summary>
    public double Every { get; private set; } = 1800;
    /// <summary>Насколько сейчас проступает вторая сторона, 0…1.</summary>
    public float Presence { get; private set; }
    public long Count { get; private set; }

    public TapeSideB() => Plan();

    public void Configure(double sampleRate) => _sampleRate = sampleRate;

    public void SetEvery(double seconds)
    {
        Every = seconds;
        Plan();
    }

    private void Plan()
    {
        _clock = 0;
        _playAt = Every * (0.85 + 0.3 * _rnd.Unit());
        _captureAt = _playAt * 0.4;
        _captured = false;
        _index = 0;
        _loudest = 0;
    }

    /// <summary>Запоминает входной звук, когда пришло время, и возвращает то, что проступило.</summary>
    public float Process(float x)
    {
        double step = 1 / _sampleRate;
        _clock += step;
        if (_left > 0) return Play(step);
        if (!_captured)
        {
            if (_clock >= _captureAt) Capture(x);
            return 0;
        }
        if (_clock < _playAt) return 0;
        Count++;
        _left = 4 + (Length - 4) * _rnd.Unit();
        _length = _left;
        _index = _store.Length - 2;
        return 0;
    }

    private double _length = 1;

    private void Capture(float x)
    {
        // глухо, как с соседней дорожки: два спада по 4 кГц (они же убирают призвуки редкой записи)
        float k = (float)(1 - Math.Exp(-2 * Math.PI * 4000 / _sampleRate));
        _low += (x - _low) * k;
        _low2 += (_low - _low2) * k;
        int before = (int)_index;
        _index += StoreRate / _sampleRate;
        int after = Math.Min((int)_index, _store.Length);
        for (int i = before; i < after; i++) _store[i] = _low2;
        _loudest = Math.Max(_loudest, Math.Abs(_low2));
        if (_index < _store.Length) return;
        if (_loudest > 0.03f) { _captured = true; return; }
        _index = 0;                                        // попали на тишину — пишем заново
        _loudest = 0;
    }

    private float Play(double step)
    {
        _left -= step;
        _index -= StoreRate / _sampleRate;
        if (_left <= 0 || _index < 1)
        {
            _left = 0;
            Presence = 0;
            Plan();
            return 0;
        }
        // лента уплывает и возвращается плавно
        double edge = Math.Min(1, Math.Min(_length - _left, _left) / 0.9);
        Presence = (float)(0.5 - 0.5 * Math.Cos(Math.PI * edge));
        int i = (int)_index;
        float f = (float)(_index - i);
        return (_store[i] + (_store[i + 1] - _store[i]) * f) * Presence;
    }
}
