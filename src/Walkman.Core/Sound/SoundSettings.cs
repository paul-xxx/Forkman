using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Walkman.Core.Cassette;
using Walkman.Core.Sound;

namespace Walkman.Core.Sound;

/// <summary>Состояние всех эффектов — то, что экраны Sound Adjustment читают и пишут.</summary>
public sealed class SoundSettings
{
    public bool EqualizerEnabled { get; set; }
    public EqPreset EqPreset { get; set; } = EqPreset.Off;
    public int[] EqGains { get; set; } = new int[10];
    public int ClearBassLevel { get; set; }
    public bool DcPhaseEnabled { get; set; }
    public DcPhaseType DcPhaseType { get; set; } = DcPhaseType.TypeAStandard;
    /// <summary>ClearPhase — коррекция под наушники IER-NW500N/NW510N (`.lps` из прошивки).</summary>
    public bool ClearPhaseEnabled { get; set; }
    /// <summary>
    /// Наушники. В прошивке A100 — тип для шумоподавления (`NcHeadphoneType`: NW510N / Other);
    /// здесь от него зависит ClearPhase: коэффициенты сняты для IER-NW500N/NW510N (файлы одинаковые).
    /// </summary>
    public HeadphoneType Headphones { get; set; } = HeadphoneType.Other;
    /// <summary>Окружение VPT: выкл / студия / клуб / концертный зал.</summary>
    public VptMode VptMode { get; set; } = VptMode.Off;

    /// <summary>ClearPhase реально включён: переключатель и подходящие наушники.</summary>
    [JsonIgnore]
    public bool ClearPhaseActive => ClearPhaseEnabled && Headphones != HeadphoneType.Other;
    public bool VinylEnabled { get; set; }
    public VinylType VinylType { get; set; } = VinylType.Standard;
    /// <summary>Выраженность Vinyl, 0…100 % (регулятор порта).</summary>
    public int VinylAmount { get; set; } = 50;
    /// <summary>Живой треск, 0…100 %: 0 — новая пластинка, 100 — заезженная.</summary>
    public int VinylClicks { get; set; } = 45;
    /// <summary>Уставшая плёнка: износ 0…100 % и что она делает со звуком.</summary>
    public bool TapeEnabled { get; set; }
    public int TapeWear { get; set; } = 60;
    public bool TapeWow { get; set; } = true;
    public bool TapeHiss { get; set; } = true;
    public bool TapeDropouts { get; set; } = true;
    /// <summary>Износ зависит от нарисованной кассеты (CHF — грязнее, Metal — почти прозрачная).</summary>
    public bool TapeByCassette { get; set; } = true;
    /// <summary>«Записано на «Романтике»»: моно, узкая полоса, АРУЗ, гул мотора.</summary>
    public bool TapeRomantik { get; set; }
    /// <summary>Пасхалка «раньше плёнку жевало»: раз в полчаса проступает вторая сторона.</summary>
    public bool TapeSideB { get; set; } = true;
    /// <summary>«Износ трека»: чем чаще слушают, тем хуже его кассета (<see cref="Sound.TrackWear"/>).</summary>
    public bool TrackWear { get; set; }
    /// <summary>Ламповый усилитель (тёплый триод): накал 0…100 %.</summary>
    public bool TubeEnabled { get; set; }
    public int TubeHeat { get; set; } = 50;
    public bool DseeEnabled { get; set; }
    public bool DseeAi { get; set; } = true;
    /// <summary>
    /// Поправка уровня досинтезированного верха, дБ (−12…+12). 0 — естественное продолжение
    /// спектра. (Новое имя: прежний «DseeAmountDb» был тримом старого синтеза, +8 по умолчанию.)
    /// </summary>
    public float DseeLevelDb { get; set; }
    /// <summary>0…1 — доверие предсказанию сети.</summary>
    public float DseeStrength { get; set; } = 0.8f;
    public bool NormalizerEnabled { get; set; }
    public bool DirectSource { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SoundSettings FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<SoundSettings>(json, Json) ?? new SoundSettings(); }
        catch (JsonException) { return new SoundSettings(); }
    }

    public void ApplyTo(DspChain chain)
    {
        if (DirectSource)
        {
            chain.Equalizer.SetEnabled(false);
            chain.ClearBass.SetLevel(0);
            chain.DcPhase.SetEnabled(false);
            chain.ClearPhase.SetEnabled(false);
            chain.Vpt.SetMode(VptMode.Off);
            chain.Tape.SetEnabled(false);
            chain.Tape.TrackWearEnabled = false;
            chain.Vinyl.SetEnabled(false);
            chain.Tube.SetEnabled(false);
            chain.Dsee.SetMode(DseeProcessor.Mode.Off);
            chain.Normalizer.SetEnabled(false);
            return;
        }

        chain.Equalizer.SetEnabled(EqualizerEnabled);
        if (EqualizerEnabled)
        {
            if (EqPreset is EqPreset.Custom1 or EqPreset.Custom2)
            {
                for (int i = 0; i < Math.Min(10, EqGains.Length); i++) chain.Equalizer.SetGain(i, EqGains[i]);
            }
            else
            {
                chain.Equalizer.ApplyPreset(EqPreset);
            }
        }
        chain.ClearBass.SetLevel(ClearBassLevel);
        chain.DcPhase.SetEnabled(DcPhaseEnabled);
        chain.DcPhase.SetType(DcPhaseType);
        chain.ClearPhase.SetEnabled(ClearPhaseActive);
        chain.Vpt.SetMode(VptMode);
        chain.Vinyl.SetEnabled(VinylEnabled);
        chain.Vinyl.SetType(VinylType);
        chain.Vinyl.SetAmount(VinylAmount / 100.0);
        chain.Crackle.SetAmount(VinylClicks / 100.0);
        chain.Tape.SetAmount(TapeWear / 100.0);
        chain.Tape.Wow = TapeWow;
        chain.Tape.Hiss = TapeHiss;
        chain.Tape.Dropouts = TapeDropouts;
        chain.Tape.ByCassette = TapeByCassette;
        chain.Tape.Romantik = TapeRomantik;
        chain.Tape.SideB = TapeSideB;
        chain.Tape.TrackWearEnabled = TrackWear;
        chain.Tape.SetEnabled(TapeEnabled);
        chain.Tube.SetAmount(TubeHeat / 100.0);
        chain.Tube.SetEnabled(TubeEnabled);
        // если модель из прошивки загружена — работаем ею; эмуляция только как запасной путь
        chain.Dsee.OutputTrimDb = DseeLevelDb;
        chain.Dsee.Strength = DseeStrength;
        chain.Dsee.SetMode(DseeEnabled
            ? (chain.Dsee.Model is not null ? DseeProcessor.Mode.FirmwareModel : DseeProcessor.Mode.Emulated)
            : DseeProcessor.Mode.Off);
        chain.Normalizer.SetEnabled(NormalizerEnabled);
    }

    public void CaptureFrom(Equalizer10 eq)
    {
        EqualizerEnabled = eq.Enabled;
        EqPreset = eq.Preset;
        for (int i = 0; i < 10; i++) EqGains[i] = eq.Gains[i];
    }
}

/// <summary>Наушники для ClearPhase (в прошивке — тип наушников шумоподавления).</summary>
public enum HeadphoneType
{
    Other,
    IerNw500n,
    IerNw510n
}
