using System;
using Hoditman.Core.Audio;

namespace Hoditman.Core.Sound;

/// <summary>РўРёРїС‹ Bass Phase РёР· @array/dc_phase_linearizer_filter_type_array.</summary>
public enum BassPhaseType
{
    TypeALow = 0, TypeAStandard = 1, TypeAHigh = 2,
    TypeBLow = 3, TypeBStandard = 4, TypeBHigh = 5,
    TypeCLow = 6, TypeCStandard = 7, TypeCHigh = 8
}

/// <summary>
/// Bass Phase. Р’ РїСЂРѕС€РёРІРєРµ СЌС‚Рѕ С„РёР»СЊС‚СЂ РІ HAL РїРѕ ro.effect.dc_phase_linearizer.{enabled,type}.
/// Р—РґРµСЃСЊ вЂ” С„Р°Р·РѕРІР°СЏ РєРѕСЂСЂРµРєС†РёСЏ РќР§ РЅР° С†РµРїРѕС‡РєРµ allpass + Р»С‘РіРєРёР№ РЅРёР·РєРѕС‡Р°СЃС‚РѕС‚РЅС‹Р№ РЅР°РєР»РѕРЅ:
/// В«AВ» вЂ” РјРёРЅРёРјР°Р»СЊРЅР°СЏ РєРѕСЂСЂРµРєС†РёСЏ, В«CВ» вЂ” РјР°РєСЃРёРјР°Р»СЊРЅР°СЏ, Low/Standard/High СЃРґРІРёРіР°СЋС‚ С‡Р°СЃС‚РѕС‚Сѓ.
/// Р§РµСЃС‚РЅР°СЏ РїРѕРјРµС‚РєР°: С‚РѕС‡РЅС‹Рµ РєРѕСЌС„С„РёС†РёРµРЅС‚С‹ Sony РЅРµ СЂР°Р·РѕР±СЂР°РЅС‹, РїРѕРІРµРґРµРЅРёРµ Р°РїРїСЂРѕРєСЃРёРјРёСЂРѕРІР°РЅРѕ.
/// </summary>
public sealed class BassPhaseLinearizer
{
    // свои фильтры у каждого канала (общий фильтр на L,R,L,R… искажал звук)
    private readonly Biquad[] _allPass = new Biquad[3];
    private readonly Biquad[] _allPassR = new Biquad[3];
    private readonly Biquad _shelf = new(), _shelfR = new();
    private double _sampleRate = 48_000;

    public bool Enabled { get; private set; }
    public BassPhaseType Type { get; private set; } = BassPhaseType.TypeAStandard;

    public BassPhaseLinearizer()
    {
        for (int i = 0; i < _allPass.Length; i++) { _allPass[i] = new Biquad(); _allPassR[i] = new Biquad(); }
    }

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        Rebuild();
    }

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        Rebuild();
    }

    public void SetType(BassPhaseType type)
    {
        Type = type;
        Rebuild();
    }

    /// <summary>Забыть прошлый звук (новый трек, перемотка).</summary>
    public void Reset()
    {
        for (int i = 0; i < _allPass.Length; i++) { _allPass[i].Reset(); _allPassR[i].Reset(); }
        _shelf.Reset();
        _shelfR.Reset();
    }

    private void Rebuild()
    {
        if (!Enabled)
        {
            for (int i = 0; i < _allPass.Length; i++) { _allPass[i].CopyFrom(new Biquad()); _allPassR[i].CopyFrom(new Biquad()); }
            _shelf.CopyFrom(new Biquad()); _shelfR.CopyFrom(new Biquad());
            return;
        }

        int family = (int)Type / 3;          // A/B/C
        int position = (int)Type % 3;         // Low/Standard/High
        double baseFc = position switch { 0 => 32, 1 => 48, _ => 68 };
        double depth = 1 + family;            // A=1, B=2, C=3 СЃРµРєС†РёРё
        double shelfDb = 1.5 + family * 0.75;

        for (int i = 0; i < _allPass.Length; i++)
        {
            bool active = i < depth;
            double fc = baseFc * (1 + 0.35 * i);
            var design = active ? FilterDesign.AllPass(_sampleRate, fc, 0.6) : new Biquad();
            _allPass[i].CopyFrom(design);
            _allPassR[i].CopyFrom(design);
        }
        var shelf = FilterDesign.LowShelf(_sampleRate, baseFc * 1.5, 0.7, shelfDb);
        _shelf.CopyFrom(shelf);
        _shelfR.CopyFrom(shelf);
    }

    public void Process(ref float l, ref float r)
    {
        if (!Enabled) return;
        l = _shelf.Process(l);
        r = _shelfR.Process(r);
        for (int i = 0; i < _allPass.Length; i++)
        {
            l = _allPass[i].Process(l);
            r = _allPassR[i].Process(r);
        }
    }

    /// <summary>Подъём низа полкой, дБ (для расчёта запаса по уровню).</summary>
    public double ResponseDb(double frequency)
        => Enabled ? 20 * Math.Log10(Math.Max(_shelf.MagnitudeAt(frequency, _sampleRate), 1e-9)) : 0;

    /// <summary>Р“СЂСѓРїРїРѕРІР°СЏ Р·Р°РґРµСЂР¶РєР° РЅР° С‡Р°СЃС‚РѕС‚Рµ, РјСЃ (СЃРјС‹СЃР» СЌС„С„РµРєС‚Р° вЂ” РІС‹СЂР°РІРЅРёРІР°РЅРёРµ С„Р°Р·С‹ РќР§).</summary>
    public double GroupDelayMs(double frequency)
    {
        const double delta = 1.0;
        double f1 = Math.Max(1, frequency - delta), f2 = frequency + delta;
        double p1 = PhaseRad(f1), p2 = PhaseRad(f2);
        double dPhase = p2 - p1;
        if (Math.Abs(dPhase) > Math.PI) dPhase -= Math.Sign(dPhase) * 2 * Math.PI;
        double dw = 2 * Math.PI * (f2 - f1);
        return -dPhase / dw * 1000.0;
    }

    private double PhaseRad(double frequency)
    {
        double w = 2 * Math.PI * frequency / _sampleRate;
        double mag = 1;
        foreach (var bq in _allPass) mag *= bq.MagnitudeAt(frequency, _sampleRate); // РёСЃРїРѕР»СЊР·СѓРµС‚СЃСЏ С‚РѕР»СЊРєРѕ РєР°Рє РїРѕРІРѕРґ РїРѕСЃС‡РёС‚Р°С‚СЊ
        // С„Р°Р·Р° СЃСѓРјРјР°СЂРЅРѕР№ С†РµРїРѕС‡РєРё
        double re = 1, im = 0;
        foreach (var bq in _allPass)
        {
            double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            double nRe = bq.B0 + bq.B1 * c1 + bq.B2 * c2, nIm = -(bq.B1 * s1 + bq.B2 * s2);
            double dRe = 1 + bq.A1 * c1 + bq.A2 * c2, dIm = -(bq.A1 * s1 + bq.A2 * s2);
            double dMag = dRe * dRe + dIm * dIm;
            double hRe = (nRe * dRe + nIm * dIm) / dMag, hIm = (nIm * dRe - nRe * dIm) / dMag;
            double tRe = re * hRe - im * hIm, tIm = re * hIm + im * hRe;
            re = tRe; im = tIm;
        }
        _ = mag;
        return Math.Atan2(im, re);
    }

    public static string Name(BassPhaseType type) => type switch
    {
        BassPhaseType.TypeALow => "Type A LOW",
        BassPhaseType.TypeAStandard => "Type A STANDARD",
        BassPhaseType.TypeAHigh => "Type A HIGH",
        BassPhaseType.TypeBLow => "Type B LOW",
        BassPhaseType.TypeBStandard => "Type B STANDARD",
        BassPhaseType.TypeBHigh => "Type B HIGH",
        BassPhaseType.TypeCLow => "Type C LOW",
        BassPhaseType.TypeCStandard => "Type C STANDARD",
        _ => "Type C HIGH",
    };
}

