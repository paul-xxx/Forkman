using System;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Обложка, которая летит между большим плеером и мини-плеером: плеер тянут вниз — она
/// уменьшается и садится на своё место внизу библиотеки, открывают — вырастает обратно.
/// Положение задаёт только сдвиг слоя плеера, поэтому она идёт и за пальцем, и за анимацией,
/// в обе стороны, и её можно перехватить на полпути.
/// </summary>
public sealed class CoverFlight
{
    private readonly PlayerScreen _player;
    private readonly LibraryScreen _library;
    private readonly FrameLayout _stage;
    private readonly ImageView _image;
    private readonly RoundOutline _outline = new();
    private bool _flying, _moving;

    public CoverFlight(Context context, FrameLayout stage, PlayerScreen player, LibraryScreen library)
    {
        _stage = stage;
        _player = player;
        _library = library;
        _image = new ImageView(context) { Visibility = ViewStates.Gone, PivotX = 0f, PivotY = 0f };
        _image.SetScaleType(ImageView.ScaleType.CenterCrop);
        _image.OutlineProvider = _outline;
        _image.ClipToOutline = true;
        _image.Elevation = Skin.Dp(18);
        stage.AddView(_image, new FrameLayout.LayoutParams(1, 1));
        // каждый кадр анимации слоя двигает и обложку
        player.Root.Animate()!.SetUpdateListener(new Listener(Update));
    }

    /// <summary>Слой плеера сдвинулся: 0 — открыт полностью, 1 — ушёл вниз.</summary>
    public void Update()
    {
        var layer = _player.Root;
        float p = Math.Clamp(layer.TranslationY / Math.Max(1f, _stage.Height), 0f, 1f);
        if (layer.Visibility != ViewStates.Visible || p <= 0.001f || p >= 0.999f) { End(); return; }

        // в конце пути слой тает и открывает мини-плеер под собой
        layer.Alpha = 1f - Math.Clamp((p - 0.5f) / 0.45f, 0f, 1f);
        _moving = true;
        // на кассете и под текстом обложки нет — лететь нечему: они уезжают вместе со слоем
        if (_player.CassetteScreen || _player.LyricsShown) { Land(); return; }

        var from = _player.CoverRect(_stage);
        var to = _library.MiniCoverRect(_stage);
        if (from is null || to is null) { End(); return; }
        if (!_flying)
        {
            _flying = true;
            _image.SetImageBitmap(_player.CoverBitmap);
            _image.Visibility = ViewStates.Visible;
        }
        int side = Math.Max(1, (int)from.Width());
        var lp = _image.LayoutParameters!;
        if (lp.Width != side) { lp.Width = lp.Height = side; _image.LayoutParameters = lp; }

        // размер меняется чуть быстрее пути: внизу обложка уже маленькая и попадает точно в место
        float size = 1f - MathF.Pow(1f - p, 1.5f);
        float now = from.Width() + (to.Width() - from.Width()) * size, scale = now / side;
        float cx = from.CenterX() + (to.CenterX() - from.CenterX()) * p;
        float cy = from.CenterY() + (to.CenterY() - from.CenterY()) * p;
        _image.ScaleX = _image.ScaleY = scale;
        _image.TranslationX = cx - now / 2f;
        _image.TranslationY = cy - now / 2f;
        _outline.Radius = Skin.Dp(5) * p / scale;
        _image.InvalidateOutline();
        _player.SetCoverAway(true);
        _library.SetMiniCoverAway(true);
    }

    private void End()
    {
        Land();
        if (!_moving) return;
        _moving = false;
        _player.Root.Alpha = 1f;
    }

    private void Land()
    {
        if (!_flying) return;
        _flying = false;
        _image.Visibility = ViewStates.Gone;
        _image.SetImageBitmap(null);
        _player.SetCoverAway(false);
        _library.SetMiniCoverAway(false);
    }

    /// <summary>Место вида внутри предка по разметке — без масштаба и сдвигов анимации.</summary>
    public static RectF? RectIn(View view, View ancestor)
    {
        if (view.Width <= 0 || view.Height <= 0) return null;
        float x = 0, y = 0;
        View? v = view;
        while (v is not null && !ReferenceEquals(v, ancestor) && v.Handle != ancestor.Handle)
        {
            x += v.Left;
            y += v.Top;
            v = v.Parent as View;
        }
        return v is null ? null : new RectF(x, y, x + view.Width, y + view.Height);
    }

    private sealed class RoundOutline : ViewOutlineProvider
    {
        public float Radius { get; set; }
        public override void GetOutline(View? view, Outline? outline)
        {
            if (view is not null) outline?.SetRoundRect(0, 0, view.Width, view.Height, Radius);
        }
    }

    private sealed class Listener : Java.Lang.Object, Android.Animation.ValueAnimator.IAnimatorUpdateListener
    {
        private readonly Action _action;
        public Listener(Action action) { _action = action; }
        public void OnAnimationUpdate(Android.Animation.ValueAnimator animation) => _action();
    }
}
