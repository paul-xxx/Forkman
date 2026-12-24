using System;
using Hoditman.Core.Audio;
using Hoditman.Core.Cassette;

namespace Hoditman.Core.Sound;

/// <summary>
/// Уставшая кассета — эффект порта (в прошивке его нет).
///  * Насыщение: перед «записью» верх поднимается, после — опускается обратно, как в настоящем
///    магнитофоне. Поэтому ленту первыми перегружают именно верха, и чем громче, тем они мягче;
///    тихая музыка проходит почти без изменений.
///  * Головка: завал верха и небольшой горб у 70 Гц.
///  * Плавание скорости, шипение и провалы — каждое отключается отдельно.
///  * «Романтик» — запись на советский кассетник: моно и всё, что к нему прилагалось (см. <see cref="Romantik"/>).
/// Сила — «износ» плёнки; с «По типу кассеты» он ещё зависит от нарисованной кассеты.
/// </summary>
public sealed class TapeEmulator
{
    private readonly struct Curve : ICurve
    {
        private readonly float _d, _i;
        public Curve(float drive) { _d = drive; _i = 1f / drive; }
        public float Shape(float x) => MathF.Tanh(x * _d) * _i;
    }

    private sealed class Side
    {
        public readonly Biquad Pre = new(), Post = new(), Head = new(), Bump = new(), Hiss = new();
        public readonly SoftShaper Shaper = new();
        public float[] Ring = new float[1];
        public float DropLow;

        public void Reset()
        {
            Pre.Reset();
            Post.Reset();
            Head.Reset();
            Bump.Reset();
            Hiss.Reset();
            Shaper.Reset();
            Array.Clear(Ring);
            DropLow = 0;
        }
    }

    private readonly Side _l = new(), _r = new();
    private readonly SoftSwitch _switch = new(), _monoSwitch = new();
    private readonly TapeSideB _sideB = new();
    // тракт записи «Романтика»
    private readonly Biquad _recHigh = new(), _recBoom = new(), _recNasal = new(), _recLow = new();
    private readonly SoftShaper _recShaper = new();
    private static readonly Curve RecCurve = new(1.3f);
    private float _agc, _agcAttack, _agcRelease;
    private double _humPhase;
    // «жуёт»: сколько осталось до следующего раза, где мы внутри него и насколько сильно
    private int _toChew = -1, _chewAt, _chewLength;
    private double _chewPhase, _chewHz, _chewPull;
    private float _chew, _chewDepth;
    /// <summary>Сколько раз зажевало (для тестов).</summary>
    public long ChewCount { get; private set; }
    private FastRandom _rnd = new(0xCA55E77E);
    private double _sampleRate = 48_000;
    private int _write, _mask, _tick;
    private double _wowPhase, _wow2Phase, _flutterPhase;
    private float _drift, _driftTarget;
    private Curve _curve = new(0.5f);
    // плавно догоняют настройки: ползунок и смена кассеты не щёлкают
    private float _wear, _wowDepth, _hissLevel, _designed = -1;
    private int _toDrop = -1, _dropAt, _dropLength;
    private float _dropDepth, _dropSide, _dropSmooth = 0.1f;

    public TapeEmulator() => Configure(48_000);

    private bool _on;
    /// <summary>Плёнка слышна: включена сама или этот трек уже заслушан.</summary>
    public bool Enabled => _on || Aged;

    // ─── износ трека: у каждой песни своя кассета ────────────────────────────
    /// <summary>Место, где лента этого трека однажды сомнётся: появляется с износом и остаётся.</summary>
    private struct Spot { public double At; public float Need, Seconds, Depth, Side; }

    private readonly Spot[] _spots = new Spot[22];
    private double _position, _checked, _ownRate = 1, _ownDepth = 1;

    /// <summary>«Износ трека»: чем чаще слушали, тем хуже лента — даже если сама «Плёнка» выключена.</summary>
    public bool TrackWearEnabled { get; set; }
    /// <summary>Сколько раз этот трек слушали.</summary>
    public int Plays { get; set; }
    private bool Aged => TrackWearEnabled && Plays > 0;
    private bool Mono => Romantik && _on;
    private bool Chewed => SideB && _on;
    /// <summary>Сколько раз прозвучали именно «свои» замятия трека (для тестов).</summary>
    public long SpotCount { get; private set; }
    public double LastSpotAt { get; private set; }

    /// <summary>Износ от прослушиваний, 0…0,9: 10 раз — 22 %, 35 — 57 %, 100 — 85 %.</summary>
    public static double Worn(int plays) => 0.9 * (1 - Math.Exp(-Math.Max(0, plays) / 35.0));

    /// <summary>
    /// Характер кассеты — из названия трека: как именно она плавает и в каких местах будет
    /// проседать звук. Один и тот же трек всегда получает одну и ту же кассету.
    /// </summary>
    public void SetTrack(string key, double duration, int plays)
    {
        uint seed = 2166136261;
        foreach (char c in key) seed = (seed ^ c) * 16777619;
        var own = new FastRandom(seed);
        for (int i = 0; i < 8; i++) own.Unit();
        _ownRate = 0.7 + 0.7 * own.Unit();
        _ownDepth = 0.6 + 0.8 * own.Unit();
        for (int i = 0; i < _spots.Length; i++)
            _spots[i] = new Spot
            {
                At = duration * (0.02 + 0.95 * own.Unit()), Need = 0.10f + 0.75f * i / _spots.Length,
                Seconds = 0.05f + 0.20f * own.Unit(), Depth = 0.45f + 0.5f * own.Unit(), Side = own.Signed()
            };
        Plays = plays;
        _position = _checked = 0;
    }

    /// <summary>Где сейчас трек, секунды (движок сообщает перед каждым блоком).</summary>
    public double Position
    {
        set
        {
            if (Math.Abs(value - _position) > 0.2) _checked = value;       // перемотка: пропущенное не играем
            _position = value;
        }
    }
    /// <summary>Износ 0…1 (ползунок).</summary>
    public double Amount { get; private set; } = 0.6;
    public bool Wow { get; set; } = true;
    public bool Hiss { get; set; } = true;
    public bool Dropouts { get; set; } = true;
    public bool ByCassette { get; set; } = true;
    /// <summary>Пасхалка «раньше плёнку жевало»: изредка проступает вторая сторона (<see cref="TapeSideB"/>).</summary>
    public bool SideB { get; set; } = true;
    public long SideBCount => _sideB.Count;
    /// <summary>Как часто, в секундах (для тестов).</summary>
    public void SetSideBEvery(double seconds) => _sideB.SetEvery(seconds);
    /// <summary>
    /// «Записано на «Романтике»»: низ и верх на месте, но моно — и жуёт. Раз в несколько секунд
    /// плёнку прихватывает: звук уводит вниз и треплет по высоте, верха проваливаются, потом
    /// отпускает. Плюс плавает вдвое сильнее, чуть гудит мотор и слегка дышит автоматика уровня.
    /// </summary>
    public bool Romantik { get; set; }
    public CassetteKind Cassette { get; set; } = CassetteKind.Chf;
    /// <summary>Сколько провалов прозвучало (для тестов).</summary>
    public long DropCount { get; private set; }

    /// <summary>Насколько «плохая» лента у этой кассеты: CHF — самая простая, Metal Master — почти прозрачная.</summary>
    public static double Grade(CassetteKind kind) => kind switch
    {
        CassetteKind.Chf => 1.15,
        CassetteKind.Bhf => 0.98,
        CassetteKind.Ahf => 0.85,
        CassetteKind.Jhf => 0.75,
        CassetteKind.Duad => 0.64,
        CassetteKind.Ucx => 0.55,
        CassetteKind.UcxS => 0.46,
        CassetteKind.Metal => 0.32,
        // BASF — хром: шипит меньше обычной ленты той же ступени
        CassetteKind.BasfSuper => 0.80,
        CassetteKind.BasfChrome => 0.62,
        CassetteKind.BasfReference => 0.42,
        CassetteKind.BasfMetal => 0.27,
        // ECP — вся линейка на обычном железе (Type I): грязнее хрома
        CassetteKind.EcpExtra => 1.05,
        CassetteKind.EcpUf => 0.82,
        CassetteKind.EcpGreen => 0.64,
        CassetteKind.EcpUltra => 0.50,
        CassetteKind.BasfFutura => 0.70,
        CassetteKind.BasfN4 => 0.66,
        CassetteKind.BasfMaster => 0.36,
        CassetteKind.SamsungSuper => 1.00,
        CassetteKind.SamsungMd => 0.86,
        CassetteKind.SamsungXm5 => 0.58,
        CassetteKind.SamsungSqx => 0.47,
        CassetteKind.PioneerN1a => 0.95,
        CassetteKind.PioneerN2a => 0.78,
        CassetteKind.PioneerN3a => 0.62,
        CassetteKind.PioneerM1a => 0.28,
        CassetteKind.KenwoodNd => 0.95,
        CassetteKind.KenwoodN => 0.80,
        CassetteKind.KenwoodCd => 0.56,
        CassetteKind.KenwoodC50 => 0.44,
        _ => 0.22
    };

    /// <summary>Итоговый износ 0…1 с учётом кассеты и прослушиваний.</summary>
    public double Wear
    {
        get
        {
            double wear = _on ? Math.Clamp(Amount * (ByCassette ? Grade(CassetteChoice.Dress(Cassette)) : 1), 0, 1) : 0;
            if (Mono) wear = Math.Max(0.45, wear);
            return Aged ? wear + (1 - wear) * Worn(Plays) : wear;
        }
    }

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        int size = 1;
        while (size < sampleRate * 0.012 + 8) size <<= 1;
        if (_l.Ring.Length != size)
        {
            _l.Ring = new float[size];
            _r.Ring = new float[size];
            _write = 0;
        }
        _mask = size - 1;
        _l.Shaper.Oversample = _r.Shaper.Oversample = sampleRate < 88_000;
        _dropSmooth = (float)(1 - Math.Exp(-2 * Math.PI * 2200 / sampleRate));
        _switch.Configure(sampleRate);
        _monoSwitch.Configure(sampleRate);
        _sideB.Configure(sampleRate);
        _recShaper.Oversample = sampleRate < 88_000;
        _agcAttack = (float)(1 - Math.Exp(-1 / (sampleRate * 0.004)));
        _agcRelease = (float)(1 - Math.Exp(-1 / (sampleRate * 0.9)));
        _recHigh.CopyFrom(FilterDesign.HighPass(sampleRate, 45, 0.7));
        _recBoom.CopyFrom(FilterDesign.Peaking(sampleRate, 130, 0.8, 2.5));
        _recNasal.CopyFrom(FilterDesign.Peaking(sampleRate, 2400, 0.9, 2.5));
        _recLow.CopyFrom(FilterDesign.LowPass(sampleRate, Math.Min(12_500, sampleRate * 0.45), 0.7));
        Snap();
    }

    public void SetEnabled(bool enabled) => _on = enabled;
    public void SetAmount(double amount) => Amount = Math.Clamp(amount, 0, 1);

    public void Reset()
    {
        _l.Reset();
        _r.Reset();
        _toDrop = -1;
        _dropLength = 0;
        ResetRecorder();
        Snap();
    }

    private void ResetRecorder()
    {
        _recHigh.Reset();
        _recBoom.Reset();
        _recNasal.Reset();
        _recLow.Reset();
        _recShaper.Reset();
        _agc = 0;
        _toChew = -1;
        _chewLength = 0;
        _chew = 0;
    }

    private void Snap()
    {
        _switch.Snap(Enabled);
        _monoSwitch.Snap(Mono);
        _wear = (float)Wear;
        _wowDepth = WowTarget();
        _hissLevel = HissTarget();
        Design();
    }

    private float HissTarget() => Hiss ? (float)Math.Pow(10, (-64 + 23 * Wear + (Mono ? 3 : 0)) / 20) : 0f;
    private float WowTarget() => Wow ? (float)(Wear * (Mono ? 2.2 : 1) * (Aged ? _ownDepth : 1)) : 0f;

    /// <summary>Раз в 32 отсчёта: подтянуть настройки и, если износ сдвинулся, пересчитать фильтры.</summary>
    private void Control()
    {
        const float k = 0.02f;
        _wear += ((float)Wear - _wear) * k;
        _wowDepth += (WowTarget() - _wowDepth) * k;
        _hissLevel += (HissTarget() - _hissLevel) * k;
        if (Math.Abs(_wear - _designed) > 0.004f) Design();
        // медленный случайный увод скорости поверх ровного плавания
        if (_rnd.Unit() < 32 / _sampleRate * 3) _driftTarget = _rnd.Signed();
        _drift += (_driftTarget - _drift) * (float)(32 / _sampleRate * 2);
    }

    private void Design()
    {
        _designed = _wear;
        double e = _wear, nyquist = _sampleRate * 0.45, emphasis = 8 + 9 * e;
        _curve = new Curve((float)(0.40 + 1.15 * e));
        var pre = FilterDesign.HighShelf(_sampleRate, 3500, 0.6, emphasis);
        var post = FilterDesign.HighShelf(_sampleRate, 3500, 0.6, -emphasis);
        var head = FilterDesign.LowPass(_sampleRate, Math.Min(nyquist, 19_000 - 10_500 * e), 0.62);
        var bump = FilterDesign.Peaking(_sampleRate, 70, 0.8, 2.5 * e);
        var hiss = FilterDesign.HighShelf(_sampleRate, 2500, 0.5, 9);
        Set(_l);
        Set(_r);

        void Set(Side s)
        {
            s.Pre.CopyFrom(pre);
            s.Post.CopyFrom(post);
            s.Head.CopyFrom(head);
            s.Bump.CopyFrom(bump);
            s.Hiss.CopyFrom(hiss);
        }
    }

    public void Process(ref float l, ref float r)
    {
        if (!Enabled && _switch.Idle) return;
        float gain = _switch.Next(Enabled);
        if (_switch.JustStarted)
        {
            _l.Reset();
            _r.Reset();
        }
        if (_switch.Active)
        {
            if ((_tick++ & 31) == 0) Control();
            _position += 1 / _sampleRate;
            gain *= _monoSwitch.Next(Mono);
            if (_monoSwitch.JustStarted) ResetRecorder();
            if (_monoSwitch.Active) l = Record((l + r) * 0.5f);
            float other = Chewed ? _sideB.Process((l + r) * 0.5f) : 0f;
            double delay = Delay();
            if (_monoSwitch.Active) delay += Chew();
            _write = (_write + 1) & _mask;
            // азимут чуть гуляет: у правого канала своя крошечная задержка
            l = Run(_l, l, delay);
            if (_monoSwitch.Active) r = l;             // одна дорожка на оба уха — вместе с шумом и провалами
            else r = Run(_r, r, delay + 0.35 * _wowDepth * _drift);
            DropOut(ref l, ref r);
            if (Chewed && _sideB.Presence > 0)
            {
                // лента съехала: своя дорожка глуше и тише, соседняя — слышнее справа, она там ближе
                float k = _sideB.Presence;
                l = (l + (_l.DropLow - l) * 0.35f * k) * (1f - 0.25f * k) + 0.20f * other;
                r = (r + (_r.DropLow - r) * 0.45f * k) * (1f - 0.35f * k) + 0.34f * other;
            }
            if (_monoSwitch.Active)
            {
                l = (l + r) * 0.5f;
                // мятая лента отходит от головки: верха и громкость проседают рывками, в такт трёпке
                float k = _chew * (0.55f + 0.45f * (float)Math.Sin(_chewPhase * 1.7 + 1));
                r = l = (l + (_l.DropLow - l) * 0.85f * k) * (1f - 0.45f * k);
            }
        }
        l *= gain;
        r *= gain;
    }

    /// <summary>Что «Романтик» делает со звуком, прежде чем он ляжет на ленту.</summary>
    private float Record(float x)
    {
        // мотор и сетевой блок: 50 и 100 Гц — мимо входного фильтра
        if ((_humPhase += 2 * Math.PI * 50 / _sampleRate) > 2 * Math.PI) _humPhase -= 2 * Math.PI;
        x = _recNasal.Process(_recBoom.Process(_recHigh.Process(x)));
        // автоматика уровня слегка «дышит»: громкое придерживает, назад отпускает почти секунду
        float level = Math.Abs(x);
        _agc += (level - _agc) * (level > _agc ? _agcAttack : _agcRelease);
        x *= MathF.Pow(0.35f / (_agc + 0.04f), 0.3f);
        x = _recLow.Process(_recShaper.Process(x, RecCurve));
        return x + 0.0012f * (float)Math.Sin(_humPhase) + 0.0018f * (float)Math.Sin(2 * _humPhase + 0.7);
    }

    /// <summary>
    /// Плёнку зажевало: добавка к задержке, в отсчётах. Ролик прихватывает ленту — скорость
    /// проседает и дёргается на несколько процентов 4–9 раз в секунду.
    /// </summary>
    private double Chew()
    {
        if (_chewLength == 0)
        {
            _chew = 0;
            if (_toChew < 0) _toChew = (int)((2.5 + 7 * _rnd.Unit()) * _sampleRate);
            if (--_toChew > 0) return 0;
            _toChew = -1;
            _chewLength = (int)((0.35 + 1.1 * _rnd.Unit()) * _sampleRate);
            _chewAt = 0;
            _chewPhase = 0;
            _chewHz = 4 + 5 * _rnd.Unit();
            _chewPull = 1.2 + 1.6 * _rnd.Unit();
            _chewDepth = 0.55f + 0.45f * _rnd.Unit();
            ChewCount++;
        }
        double t = (double)_chewAt / _chewLength;
        if (++_chewAt >= _chewLength) _chewLength = 0;
        double window = Math.Sin(Math.PI * t);
        window *= window;
        _chew = (float)window * _chewDepth;
        // частота трёпки сама гуляет — иначе слышно ровное вибрато, а не мятую ленту
        _chewPhase += 2 * Math.PI * _chewHz * (1 + 0.5 * Math.Sin(_chewPhase * 0.37)) / _sampleRate;
        double ms = _chewPull * window + 0.9 * _chewDepth * window * Math.Sin(_chewPhase);
        return ms * 0.001 * _sampleRate;
    }

    private double Delay()
    {
        double t = 2 * Math.PI / _sampleRate;
        if ((_wowPhase += 0.55 * t * (Aged ? _ownRate : 1)) > 2 * Math.PI) _wowPhase -= 2 * Math.PI;
        if ((_wow2Phase += 1.27 * t) > 2 * Math.PI) _wow2Phase -= 2 * Math.PI;
        if ((_flutterPhase += 8.7 * t) > 2 * Math.PI) _flutterPhase -= 2 * Math.PI;
        // размах в миллисекундах; скорость уходит примерно на ±0,4 % при полном износе
        double ms = 0.85 * Math.Sin(_wowPhase) + 0.18 * Math.Sin(_wow2Phase) + 0.018 * Math.Sin(_flutterPhase) + 0.6 * _drift;
        return (5 + ms * _wowDepth) * 0.001 * _sampleRate;
    }

    private float Run(Side s, float x, double delay)
    {
        x = s.Post.Process(s.Shaper.Process(s.Pre.Process(x), _curve));
        x = s.Bump.Process(s.Head.Process(x));
        s.Ring[_write] = x;
        // чтение между отсчётами — кубический сплайн Эрмита
        int whole = (int)delay;
        float f = (float)(delay - whole);
        float a = s.Ring[(_write - whole + 1) & _mask], b = s.Ring[(_write - whole) & _mask];
        float c = s.Ring[(_write - whole - 1) & _mask], d = s.Ring[(_write - whole - 2) & _mask];
        float c1 = 0.5f * (c - a), c2 = a - 2.5f * b + 2f * c - 0.5f * d, c3 = 0.5f * (d - a) + 1.5f * (b - c);
        x = ((c3 * f + c2) * f + c1) * f + b;
        return x + s.Hiss.Process(_rnd.Signed() * 0.55f) * _hissLevel;
    }

    /// <summary>Замятие этого трека: всегда в одном и том же месте, с износом их всё больше.</summary>
    private bool OwnSpot()
    {
        if (!Aged || (_tick & 31) != 0) return false;
        double from = _checked, worn = Worn(Plays);
        _checked = _position;
        foreach (ref readonly var s in _spots.AsSpan())
        {
            if (s.Need > worn || s.At <= from || s.At > _position) continue;
            _dropLength = (int)(s.Seconds * _sampleRate);
            _dropDepth = s.Depth * (float)Math.Min(1, 0.6 + (worn - s.Need));
            _dropSide = s.Side;
            SpotCount++;
            LastSpotAt = s.At;
            return true;
        }
        return false;
    }

    private bool RandomDrop()
    {
        if (!Dropouts || !_on || _wear < 0.02f) { _toDrop = -1; return false; }
        if (_toDrop < 0)
            _toDrop = (int)(-Math.Log(1 - 0.999999 * _rnd.Unit()) / (0.03 + 0.5 * _wear * _wear) * _sampleRate) + 1;
        if (--_toDrop > 0) return false;
        _toDrop = -1;
        _dropLength = (int)((0.03 + 0.12 * _rnd.Unit()) * _sampleRate);
        _dropDepth = (0.35f + 0.5f * _rnd.Unit()) * Math.Min(1f, 0.45f + _wear);
        _dropSide = _rnd.Signed();
        DropCount++;
        return true;
    }

    private void DropOut(ref float l, ref float r)
    {
        _l.DropLow += (l - _l.DropLow) * _dropSmooth;
        _r.DropLow += (r - _r.DropLow) * _dropSmooth;
        if (_dropLength == 0)
        {
            if (!OwnSpot() && !RandomDrop()) return;
            _dropAt = 0;
        }
        float k = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * _dropAt / _dropLength);
        if (++_dropAt >= _dropLength) _dropLength = 0;
        // лента отходит от головки: сначала пропадают верха, следом садится громкость
        float kl = k * _dropDepth * Math.Min(1f, 1f - 0.6f * _dropSide), kr = k * _dropDepth * Math.Min(1f, 1f + 0.6f * _dropSide);
        l = (l + (_l.DropLow - l) * Math.Min(1f, 1.3f * kl)) * (1f - 0.75f * kl);
        r = (r + (_r.DropLow - r) * Math.Min(1f, 1.3f * kr)) * (1f - 0.75f * kr);
    }
}
