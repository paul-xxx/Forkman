using System;
using Android.Content;
using Android.OS;

namespace Hoditman.Droid.Ui;

/// <summary>Тактильный отклик. Если он выключен в настройках телефона, система его не пропустит.</summary>
public static class Haptics
{
    private static Vibrator? _vibrator;

    /// <summary>Один короткий плотный удар: «щёлкнуло, можно отпускать».</summary>
    public static void Hit() => Play(VibrationEffect.EffectHeavyClick);

    /// <summary>Едва заметный щелчок: проскочила одна кассета.</summary>
    public static void Tick() => Play(VibrationEffect.EffectTick);

    private static void Play(int kind)
    {
        try
        {
            _vibrator ??= Build.VERSION.SdkInt >= BuildVersionCodes.S
                ? ((VibratorManager?)Boot.Ctx.GetSystemService(Context.VibratorManagerService))?.DefaultVibrator
                : (Vibrator?)Boot.Ctx.GetSystemService(Context.VibratorService);
            if (_vibrator is not { HasVibrator: true }) return;
            var effect = VibrationEffect.CreatePredefined(kind)!;
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
                _vibrator.Vibrate(effect, VibrationAttributes.CreateForUsage(18 /* USAGE_TOUCH */));
            else
                _vibrator.Vibrate(effect);
        }
        catch (Exception ex) { Files.Log("haptics: " + ex.Message); }
    }
}
