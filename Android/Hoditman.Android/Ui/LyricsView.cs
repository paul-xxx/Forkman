using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Hoditman.Core.Library;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Текст песни поверх размытой обложки — как LyricsView Windows-плеера. Караоке: поющаяся строка
/// светится и держится посередине, нажатие на строку перематывает к ней. Обычный текст просто
/// листается. Пока листают пальцем, караоке не мешает и возвращается через несколько секунд.
/// </summary>
public sealed class LyricsView : LinearLayout
{
    private const int ManualPause = 4000;
    private const int Bright = unchecked((int)0xFFFFFFFF), Dim = 0x66FFFFFF, Unsung = unchecked((int)0x8CFFFFFF), Reading = unchecked((int)0xE6FFFFFF), Second = unchecked((int)0xFFF0D595);

    private readonly TextView _title, _artist;
    private readonly Scroller _scroll;
    private readonly LinearLayout _lines;
    private readonly List<TextView> _blocks = new();
    private readonly Java.Lang.Runnable _tick;
    private Lyrics? _lyrics;
    private int _active = -1, _sung = -1;
    private long _manualUntil;
    private bool _ticking;

    /// <summary>Нажали на строку караоке: перемотать на эту секунду.</summary>
    public event Action<double>? SeekRequested;
    /// <summary>Откуда брать текущую секунду трека.</summary>
    public Func<double>? Position { get; set; }

    public LyricsView(Context context) : base(context)
    {
        Orientation = Orientation.Vertical;
        _title = Head(17, Skin.Text);
        _artist = Head(13, Skin.Text2);
        AddView(_title, Margins(2));
        AddView(_artist, Margins(1));

        _scroll = new Scroller(context, this) { VerticalScrollBarEnabled = false, VerticalFadingEdgeEnabled = true, OverScrollMode = OverScrollMode.Never };
        _scroll.SetFadingEdgeLength(Skin.Dp(56));
        _lines = Skin.Column();
        _scroll.AddView(_lines, new FrameLayout.LayoutParams(-1, -2));
        var lp = Skin.Lp(-1, 0, 1f);
        lp.TopMargin = Skin.Dp(8);
        AddView(_scroll, lp);
        _tick = new Java.Lang.Runnable(Tick);
    }

    private static TextView Head(float size, int color)
    {
        var t = Skin.Label("", size, color);
        t.Gravity = GravityFlags.CenterHorizontal;
        t.SetSingleLine(true);
        t.Ellipsize = TextUtils.TruncateAt.End;
        return t;
    }

    private static LayoutParams Margins(int top)
    {
        var lp = Skin.Lp(-1, -2);
        lp.SetMargins(Skin.Dp(24), Skin.Dp(top), Skin.Dp(24), 0);
        return lp;
    }

    public void SetTrack(string title, string artist)
    {
        _title.Text = title;
        _artist.Text = artist;
    }

    public void Show(Lyrics? lyrics)
    {
        _lyrics = lyrics;
        _active = _sung = -1;
        _manualUntil = 0;
        _lines.RemoveAllViews();
        _blocks.Clear();
        _scroll.ScrollTo(0, 0);
        if (lyrics is null) return;
        bool synced = lyrics.Synced;
        foreach (var line in lyrics.Lines)
        {
            var t = Skin.Label(line.Text.Length > 0 ? line.Text : synced ? "♪" : " ", synced ? 21 : 16, synced ? Dim : Reading);
            t.Gravity = GravityFlags.CenterHorizontal;
            t.SetPadding(Skin.Dp(26), Skin.Dp(synced ? 8 : 3), Skin.Dp(26), Skin.Dp(synced ? 8 : 3));
            if (synced)
            {
                double start = line.Start;
                t.Clickable = true;
                t.Click += (_, _) =>
                {
                    _manualUntil = 0;
                    SeekRequested?.Invoke(start);
                };
            }
            _blocks.Add(t);
            _lines.AddView(t, Skin.Lp(-1, -2));
        }
        Pad(_scroll.Height);
        StartTicking();
    }

    /// <summary>У караоке сверху и снизу пусто, чтобы первая и последняя строки тоже вставали посередине.</summary>
    private void Pad(int height)
    {
        int half = _lyrics is { Synced: true } ? Math.Max(0, height / 2 - Skin.Dp(24)) : Skin.Dp(40);
        if (_lines.PaddingTop != half) _lines.SetPadding(0, half, 0, half);
    }

    internal void Manual() => _manualUntil = Java.Lang.JavaSystem.CurrentTimeMillis() + ManualPause;

    /// <summary>Подсветить то, что поют на этой секунде, и подвести строку к середине.</summary>
    public void Update(double seconds, bool animate = true)
    {
        if (_lyrics is not { Synced: true } lyrics) return;
        int at = lyrics.LineAt(seconds);
        bool moved = at != _active;
        if (moved)
        {
            if (_active >= 0) Paint(_active, -1);
            _active = at;
            _sung = -1;
        }
        if (at >= 0)
        {
            int sung = Lyrics.Sung(lyrics.Lines[at], seconds);
            if (sung != _sung) Paint(at, _sung = sung);
        }
        if (Java.Lang.JavaSystem.CurrentTimeMillis() >= _manualUntil) Follow(animate);
    }

    /// <summary>sung: −1 — не поют, иначе сколько букв уже спето.</summary>
    private void Paint(int index, int sung)
    {
        var block = _blocks[index];
        string text = _lyrics!.Lines[index].Text;
        if (sung < 0 || text.Length == 0 || sung >= text.Length)
        {
            block.Text = text.Length > 0 ? text : "♪";
            block.SetTextColor(new Color(sung < 0 ? Dim : Lit(index)));
            return;
        }
        using var words = new SpannableString(text);
        words.SetSpan(new ForegroundColorSpan(new Color(Lit(index))), 0, sung, SpanTypes.ExclusiveExclusive);
        words.SetSpan(new ForegroundColorSpan(new Color(Unsung)), sung, text.Length, SpanTypes.ExclusiveExclusive);
        block.SetText(words, TextView.BufferType.Spannable);
    }

    /// <summary>Второй голос дуэта светится теплее первого.</summary>
    private int Lit(int index) => _lyrics!.Lines[index].Voice > 1 ? Second : Bright;

    private void Follow(bool animate)
    {
        if (_lyrics is not { Synced: true } || _blocks.Count == 0 || _scroll.Height == 0) return;
        var block = _blocks[Math.Max(0, _active)];
        if (block.Height == 0) return;                              // ещё не размечено — следующий такт
        int target = Math.Clamp(block.Top + block.Height / 2 - _scroll.Height / 2, 0, Math.Max(0, _lines.Height - _scroll.Height));
        int moved = target - _scroll.ScrollY;
        if (Math.Abs(moved) < 2) return;
        _scroll.ScrollTo(0, target);
        Pull(moved, animate);
    }

    /// <summary>
    /// Список уже стоит на новом месте, а строки туда съезжаются: каждая следующая трогается чуть позже
    /// предыдущей, и нижние подтягиваются за верхними. При перемотке назад — наоборот, верхние за нижними.
    /// </summary>
    private void Pull(int moved, bool animate)
    {
        float limit = _scroll.Height * 0.7f, top = _scroll.ScrollY - limit - Skin.Dp(80), bottom = _scroll.ScrollY + _scroll.Height + limit + Skin.Dp(80);
        float shift = Math.Clamp(moved, -limit, limit);
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            float now = block.TranslationY;
            bool near = block.Bottom > top && block.Top < bottom;
            if (!near && now == 0f) continue;
            block.Animate()!.Cancel();
            block.TranslationY = 0f;
            if (!animate || !near) continue;
            block.TranslationY = Math.Clamp(now + shift, -limit, limit);
            int behind = Math.Clamp(moved > 0 ? i - _active + 1 : _active + 1 - i, 0, 12);
            block.Animate()!.TranslationY(0f).SetStartDelay(behind * 26).SetDuration(580).SetInterpolator(Ease)!.Start();
        }
    }

    private static readonly DecelerateInterpolator Ease = new(1.5f);

    // ── такт 50 мс — только пока текст на экране ────────────────────────────────
    private void StartTicking()
    {
        if (_ticking || _lyrics is not { Synced: true } || !IsShown || WindowVisibility != ViewStates.Visible) return;
        _ticking = true;
        Post(_tick);
    }

    private void Tick()
    {
        _ticking = false;
        if (!IsShown || WindowVisibility != ViewStates.Visible || _lyrics is not { Synced: true }) return;
        if (Position is not null) Update(Position());
        _ticking = true;
        PostDelayed(_tick, 50);
    }

    protected override void OnVisibilityChanged(View changedView, ViewStates visibility)
    {
        base.OnVisibilityChanged(changedView, visibility);
        if (_tick is not null) StartTicking();                     // базовый конструктор зовёт это раньше нашего
    }

    protected override void OnWindowVisibilityChanged(ViewStates visibility)
    {
        base.OnWindowVisibilityChanged(visibility);
        if (_tick is not null) StartTicking();
    }

    /// <summary>Прокрутка, которая знает, что её листают пальцем, а не анимацией.</summary>
    private sealed class Scroller : ScrollView
    {
        private readonly LyricsView _owner;
        public Scroller(Context context, LyricsView owner) : base(context) => _owner = owner;

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e?.ActionMasked is MotionEventActions.Move or MotionEventActions.Up) _owner.Manual();
            return base.OnTouchEvent(e);
        }

        protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
        {
            base.OnSizeChanged(w, h, oldw, oldh);
            if (h != oldh) Post(() => _owner.Pad(h));
        }
    }

#if TESTBUILD
    internal int ActiveLine => _active;
    internal int SungLetters => _sung;
    internal int ScrollOffset => _scroll.ScrollY;
    internal void ClickLine(int index) => _blocks[index].PerformClick();
    internal void DragForTest(int y) { Manual(); _scroll.ScrollTo(0, y); }
    internal float OffCenter => Math.Abs(_blocks[Math.Max(0, _active)].Top + _blocks[Math.Max(0, _active)].Height / 2f + _blocks[Math.Max(0, _active)].TranslationY - _scroll.ScrollY - _scroll.Height / 2f) / Skin.Density;
    /// <summary>Насколько строка ещё не доехала до места, dp.</summary>
    internal float Lag(int index) => Math.Abs(_blocks[index].TranslationY) / Skin.Density;
#endif
}
