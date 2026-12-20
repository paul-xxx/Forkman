using Android.Graphics;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Перетаскивание строк в ListView: подержал — строка приподнялась, дальше едет за пальцем, соседи
/// расступаются, у края список листается. Сам список меняется один раз, когда строку отпустили:
/// до этого всё сдвигается только на экране. Высота всех строк одинаковая.
/// </summary>
public sealed class RowDragger : Java.Lang.Object, View.IOnTouchListener
{
    private readonly ListView _list;
    private readonly FrameLayout _overlay;
    private readonly Action<int, int> _move;
    private readonly Java.Lang.Runnable _scroll;
    private ImageView? _float;
    private int _from = -1, _to = -1, _height;
    private float _y, _grab, _listTop;
    private bool _dropping;

    /// <param name="overlay">Слой, поверх которого едет строка.</param>
    /// <param name="move">Строку отпустили на новом месте: (откуда, куда).</param>
    public RowDragger(ListView list, FrameLayout overlay, Action<int, int> move)
    {
        _list = list;
        _overlay = overlay;
        _move = move;
        _scroll = new Java.Lang.Runnable(ScrollAtEdge);
        list.SetOnTouchListener(this);
    }

    public bool Active => _from >= 0;

    /// <summary>Долгое нажатие на строку.</summary>
    public void Lift(int position, View row)
    {
        if (Active || row.Width == 0 || row.Height == 0) return;
        _from = _to = position;
        _height = row.Height;
        _grab = _y - row.Top;
        _dropping = false;
        _list.Parent?.RequestDisallowInterceptTouchEvent(true);
        row.Pressed = false;
        _list.Pressed = false;

        int side = Skin.Dp(8), edge = Skin.Dp(1);
        var picture = Bitmap.CreateBitmap(row.Width - 2 * side, row.Height - 2 * edge, Bitmap.Config.Argb8888!)!;
        using (var canvas = new Canvas(picture))
        {
            canvas.Translate(-side, -edge);
            row.Draw(canvas);
        }
        var at = new int[2];
        var origin = new int[2];
        _list.GetLocationOnScreen(at);
        _overlay.GetLocationOnScreen(origin);
        _listTop = at[1] - origin[1] + edge;
        _float = new ImageView(_list.Context) { Background = Skin.Round(unchecked((int)0xFF2E2E2E), 10, 1, unchecked((int)0x33FFFFFF)), Elevation = Skin.Dp(12), ClipToOutline = true };
        _float.SetImageBitmap(picture);
        _overlay.AddView(_float, new FrameLayout.LayoutParams(picture.Width, picture.Height));
        _float.TranslationX = at[0] - origin[0] + side;
        _float.TranslationY = _listTop + row.Top;
        _float.Animate()!.ScaleX(1.03f).ScaleY(1.06f).SetDuration(160).SetInterpolator(new OvershootInterpolator(2f))!.Start();
        Apply(row, position);
        _list.PostOnAnimation(_scroll);
    }

    public bool OnTouch(View? view, MotionEvent? e)
    {
        if (e is null) return false;
        if (!Active) { _y = e.GetY(); return false; }
        if (_dropping) return true;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Move:
                _y = e.GetY();
                Follow();
                break;
            case MotionEventActions.Up:
                Drop(keep: true);
                break;
            case MotionEventActions.Cancel:
                Drop(keep: false);
                break;
        }
        return true;
    }

    private void Follow()
    {
        if (_float is null) return;
        float top = Math.Clamp(_y - _grab, -_height * 0.3f, Math.Max(0, _list.Height - _height * 0.7f));
        _float.TranslationY = _listTop + top;
        var first = _list.GetChildAt(0);
        if (first is null) return;
        int to = _list.FirstVisiblePosition + (int)Math.Floor((top + _height / 2f - first.Top) / _height);
        to = Math.Clamp(to, 0, _list.Count - 1);
        if (to == _to) return;
        _to = to;
        _list.PerformHapticFeedback(FeedbackConstants.ClockTick);
        for (int i = 0; i < _list.ChildCount; i++) Shift(_list.GetChildAt(i)!, Offset(_list.FirstVisiblePosition + i), animate: true);
    }

    /// <summary>Насколько строка посторонилась.</summary>
    private float Offset(int position)
        => position > _from && position <= _to ? -_height : position < _from && position >= _to ? _height : 0f;

    private static void Shift(View row, float offset, bool animate)
    {
        row.Animate()!.Cancel();
        if (animate && Math.Abs(row.TranslationY - offset) > 0.5f)
            row.Animate()!.TranslationY(offset).SetDuration(170).SetInterpolator(new DecelerateInterpolator(1.6f))!.Start();
        else row.TranslationY = offset;
    }

    /// <summary>Список строит строку (в том числе посреди перетаскивания): поставить её куда надо.</summary>
    public void Apply(View row, int position)
    {
        Shift(row, Active ? Offset(position) : 0f, animate: false);
        row.Alpha = Active && position == _from ? 0f : 1f;
    }

    private void ScrollAtEdge()
    {
        if (!Active || _dropping) return;
        float zone = Skin.Dp(64), step = 0;
        if (_y < zone) step = -(zone - _y) / zone;
        else if (_y > _list.Height - zone) step = (_y - _list.Height + zone) / zone;
        if (step != 0)
        {
            _list.ScrollListBy((int)(Math.Clamp(step, -1.2f, 1.2f) * Skin.Dp(12)));
            Follow();
        }
        _list.PostOnAnimation(_scroll);
    }

    private void Drop(bool keep)
    {
        if (_float is not { } row) { _from = _to = -1; return; }
        _dropping = true;
        if (!keep)
        {
            _to = _from;
            for (int i = 0; i < _list.ChildCount; i++) Shift(_list.GetChildAt(i)!, 0f, animate: true);
        }
        var first = _list.GetChildAt(0);
        float top = first is null ? row.TranslationY : _listTop + first.Top + (_to - _list.FirstVisiblePosition) * _height;
        row.Animate()!.TranslationY(top).ScaleX(1f).ScaleY(1f).SetDuration(170).SetInterpolator(new DecelerateInterpolator(1.6f))!
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                int from = _from, to = _to;
                _from = _to = -1;
                _float = null;
                _overlay.RemoveView(row);
                for (int i = 0; i < _list.ChildCount; i++) Apply(_list.GetChildAt(i)!, _list.FirstVisiblePosition + i);
                _move(from, to);             // и при возврате на место: за время перетаскивания список мог обновиться
            }))!.Start();
    }
}
