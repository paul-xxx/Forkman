using System;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Walkman.Core.Sound;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Полоса перемотки как в Windows-плеере: тонкая линия, круглая «точка» захвата,
/// нажатие сразу перематывает (тянуть не нужно).
/// </summary>
public sealed class SeekLine : View
{
    private readonly Paint _rail = Skin.Stroke(unchecked((int)0x40FFFFFF), 2f);
    private readonly Paint _done = Skin.Stroke(Skin.Accent, 2f);
    private readonly Paint _knob = Skin.Fill(Skin.Accent);
    private readonly Paint _knobHalo = Skin.Fill(unchecked((int)0x33C0A565));

    private double _position;
    private double _duration;
    private bool _dragging;

    public event Action<double>? Seeked;

    public SeekLine(Context context) : base(context)
    {
        SetPadding(Skin.Dp(18), Skin.Dp(10), Skin.Dp(18), Skin.Dp(10));
        Clickable = true;
    }

    public double Position
    {
        get => _position;
        set { if (!_dragging) { _position = value; Invalidate(); } }
    }

    public double Duration
    {
        get => _duration;
        set { _duration = value; Invalidate(); }
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
            case MotionEventActions.Move:
                _dragging = true;
                _position = FromX(e.GetX());
                Invalidate();
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                double target = FromX(e.GetX());
                _dragging = false;
                _position = target;
                Invalidate();
                Seeked?.Invoke(target);
                return true;
        }
        return base.OnTouchEvent(e);
    }

    private double FromX(float x)
    {
        if (_duration <= 0) return 0;
        float left = PaddingLeft, right = Width - PaddingRight;
        float span = Math.Max(1f, right - left);
        double ratio = Math.Clamp((x - left) / span, 0f, 1f);
        return ratio * _duration;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float left = PaddingLeft, right = Width - PaddingRight;
        float y = Height / 2f;
        float span = Math.Max(1f, right - left);
        double ratio = _duration > 0 ? Math.Clamp(_position / _duration, 0.0, 1.0) : 0.0;
        float x = left + (float)(span * ratio);

        canvas.DrawLine(left, y, right, y, _rail);
        if (ratio > 0) canvas.DrawLine(left, y, x, y, _done);
        canvas.DrawCircle(x, y, Skin.Dp(9), _knobHalo);
        canvas.DrawCircle(x, y, Skin.Dp(5.5f), _knob);
    }
}

/// <summary>
/// Эквалайзер 10 полос с кривой отклика — как на Windows: ползунки ±20 дБ,
/// тянуть по доске, шаг 1 дБ.
/// </summary>
public sealed class EqBoard : View
{
    public static readonly string[] BandLabels = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };

    private readonly int[] _gains = new int[Equalizer10.Bands];
    private readonly Paint _grid = Skin.Stroke(unchecked((int)0x1AFFFFFF), 1f);
    private readonly Paint _axis = Skin.Stroke(unchecked((int)0x33FFFFFF), 1f);
    private readonly Paint _curve = Skin.Stroke(Skin.Accent, 2f);
    private readonly Paint _stem = Skin.Stroke(unchecked((int)0x99FFFFFF), 2f);
    private readonly Paint _knob = Skin.Fill(Skin.Accent);
    private readonly Paint _knobIdle = Skin.Fill(unchecked((int)0xFFFFFFFF));
    private readonly Paint _text = Skin.Fill(Skin.Text3);

    private int _active = -1;

    public event Action<int, int>? Changed;

    public EqBoard(Context context) : base(context)
    {
        SetPadding(Skin.Dp(8), Skin.Dp(8), Skin.Dp(8), Skin.Dp(8));
        Clickable = true;
    }

    public int[] Gains
    {
        get => _gains;
        set
        {
            for (int i = 0; i < _gains.Length && i < value.Length; i++) _gains[i] = value[i];
            Invalidate();
        }
    }

    private float Board => Height - PaddingTop - PaddingBottom - Skin.Dp(22);

    private float XOf(int band)
    {
        float left = PaddingLeft, right = Width - PaddingRight;
        float step = (right - left) / (Equalizer10.Bands - 1);
        return left + band * step;
    }

    private float YOf(int db)
    {
        float top = PaddingTop + Skin.Dp(12);
        float span = Board - Skin.Dp(12);
        float half = span / 2f;
        return top + half - (db / (float)Equalizer10.MaxGain) * half;
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        int band = NearestBand(e.GetX());
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
            case MotionEventActions.Move:
                _active = band;
                SetBand(band, DbFromY(e.GetY()));
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                _active = -1;
                Invalidate();
                return true;
        }
        return base.OnTouchEvent(e);
    }

    private int NearestBand(float x)
    {
        int best = 0;
        float bestDist = float.MaxValue;
        for (int i = 0; i < Equalizer10.Bands; i++)
        {
            float d = Math.Abs(XOf(i) - x);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private int DbFromY(float y)
    {
        float top = PaddingTop + Skin.Dp(12);
        float span = Board - Skin.Dp(12);
        float half = span / 2f;
        float center = top + half;
        double db = (center - y) / half * Equalizer10.MaxGain;
        return (int)Math.Round(Math.Clamp(db, Equalizer10.MinGain, Equalizer10.MaxGain));
    }

    private void SetBand(int band, int db)
    {
        if (band < 0 || band >= _gains.Length) return;
        if (_gains[band] == db) return;
        _gains[band] = db;
        Invalidate();
        Changed?.Invoke(band, db);
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float left = PaddingLeft, right = Width - PaddingRight;

        // сетка: ±20, ±10, 0
        foreach (int db in new[] { 20, 10, 0, -10, -20 })
        {
            float y = YOf(db);
            canvas.DrawLine(left, y, right, y, db == 0 ? _axis : _grid);
        }

        // «ручки» полос
        for (int i = 0; i < Equalizer10.Bands; i++)
        {
            float x = XOf(i);
            float y = YOf(_gains[i]);
            float mid = YOf(0);
            canvas.DrawLine(x, mid, x, y, _stem);
            canvas.DrawCircle(x, y, Skin.Dp(i == _active ? 9 : 7), i == _active ? _knob : _knobIdle);
            _text.TextSize = Skin.Dp(9);
            _text.TextAlign = Paint.Align.Center;
            canvas.DrawText(BandLabels[i], x, Height - PaddingBottom + Skin.Dp(2), _text);
        }

        // кривая отклика по серединам полос
        var path = new Path();
        for (int i = 0; i < Equalizer10.Bands; i++)
        {
            float x = XOf(i), y = YOf(_gains[i]);
            if (i == 0) path.MoveTo(x, y);
            else
            {
                float px = XOf(i - 1), py = YOf(_gains[i - 1]);
                path.CubicTo((px + x) / 2f, py, (px + x) / 2f, y, x, y);
            }
        }
        canvas.DrawPath(path, _curve);
        path.Dispose();
    }
}
