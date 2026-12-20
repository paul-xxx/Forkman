using System;
using Android.Content;
using Android.Hardware;
using Android.Runtime;
using Hoditman.Core.Sound;

namespace Hoditman.Droid.Core;

/// <summary>
/// Датчик движения для «Тряхнул — плёнку зажевало». Слушается, только пока плеер на экране и играет
/// музыка: в кармане с погасшим экраном ничего не сработает и батарея не тратится.
/// </summary>
public sealed class ShakeSensor : Java.Lang.Object, ISensorEventListener
{
    private readonly SensorManager? _manager;
    private readonly Sensor? _sensor;
    private readonly ShakeDetector _detector;
    private bool _listening;

    /// <summary>Тряхнули: сила 0…1 (главный поток).</summary>
    public event Action<float>? Shaken;

    public bool Available => _sensor is not null;

    public ShakeSensor(Context context)
    {
        _manager = context.GetSystemService(Context.SensorService) as SensorManager;
        _sensor = _manager?.GetDefaultSensor(SensorType.LinearAcceleration);
        bool gravity = _sensor is null;
        _sensor ??= _manager?.GetDefaultSensor(SensorType.Accelerometer);
        _detector = new ShakeDetector(gravity);
    }

    public void Listen(bool on)
    {
        if (on == _listening || _sensor is null) return;
        _listening = on;
        if (on) _manager!.RegisterListener(this, _sensor, SensorDelay.Game);
        else _manager!.UnregisterListener(this);
    }

    public void OnSensorChanged(SensorEvent? e)
    {
        if (e?.Values is not { Count: >= 3 } v) return;
#if TESTBUILD
        Samples++;
        Peak = Math.Max(Peak, Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]));
#endif
        float power = _detector.Feed(v[0], v[1], v[2], e.Timestamp / 1e9);
        if (power > 0) Shaken?.Invoke(power);
    }

    public void OnAccuracyChanged(Sensor? sensor, [GeneratedEnum] SensorStatus accuracy) { }

#if TESTBUILD
    internal int Samples;
    internal double Peak;
    internal bool Listening => _listening;
#endif
}
