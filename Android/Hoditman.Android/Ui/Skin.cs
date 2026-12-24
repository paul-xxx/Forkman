using System;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Android.Widget;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Токены дизайна NW-A300 v3.0.4 (из App.xaml Windows-плеера и _out/a300/design_tokens.json).
/// Всё, что рисуется в приложении, берёт цвета, кегли и отступы отсюда — как в оригинале.
/// </summary>
public static class Skin
{
    // ─── палитра ─────────────────────────────────────────────────────────────
    public const int Bg = unchecked((int)0xFF000000);          // @color/B0 windowBackground
    public const int Surface = unchecked((int)0xFF282828);     // @color/B1 диалоги/попапы
    public const int Row = unchecked((int)0xFF2A2A2A);         // @color/B2 строки списков
    /// <summary>Акцент: по умолчанию @color/A1, золото Hoditman; меняется в «Темах».</summary>
    public static int Accent { get; private set; } = unchecked((int)0xFFC0A565);
    public static int AccentDim => AccentA(0x66);
    /// <summary>Акцент с прозрачностью 0…255.</summary>
    public static int AccentA(int alpha) => (alpha << 24) | (Accent & 0xFFFFFF);
    public static void SetAccent(string? key) => Accent = unchecked((int)(0xFF000000 | Hoditman.Core.Library.AccentTheme.Rgb(key)));
    public const int Text = unchecked((int)0xFFFFFFFF);        // C1
    public const int Text2 = unchecked((int)0x99FFFFFF);       // C2
    public const int Text3 = unchecked((int)0x61FFFFFF);       // C3
    public const int MetaText = unchecked((int)0xB3FFFFFF);    // второстепенный текст A300
    public const int DividerColor = unchecked((int)0x33FFFFFF);     // White1
    public const int Ripple = unchecked((int)0x52FFFFFF);      // R1
    public const int CardBg = unchecked((int)0x12FFFFFF);
    public const int CardBorder = unchecked((int)0x1AFFFFFF);
    public const int PillBg = unchecked((int)0x1AFFFFFF);
    public const int PillBorder = unchecked((int)0x26FFFFFF);
    public static int SectionTitle => Accent;

    // фон сцены (библиотека): тёмный градиент сверху вниз
    public static readonly int[] SceneColors = { unchecked((int)0xFF1C1C1C), unchecked((int)0xFF0A0A0A), Bg };
    public static readonly float[] SceneStops = { 0f, 0.45f, 1f };

    // ─── плотность ───────────────────────────────────────────────────────────
    private static float _density = 2f;

    public static void Init(Context context)
    {
        var m = context.Resources!.DisplayMetrics!;
        _density = m.Density <= 0 ? 2f : m.Density;
    }

    public static float Density => _density;

    public static int Dp(float dp) => (int)Math.Round(dp * _density);

    public static int Dpi(float dp) => (int)Math.Round(dp * _density);

    // ─── шрифты ──────────────────────────────────────────────────────────────
    public static readonly Typeface Light = Typeface.Create("sans-serif-light", TypefaceStyle.Normal)!;
    public static readonly Typeface Regular = Typeface.Create("sans-serif", TypefaceStyle.Normal)!;
    public static readonly Typeface Medium = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal)!;
    public static readonly Typeface Bold = Typeface.Create("sans-serif", TypefaceStyle.Bold)!;

    // ─── вспомогательные конструкторы ────────────────────────────────────────
    public static TextView Label(string? text, float sizeSp, int color, Typeface? face = null)
    {
        var tv = new TextView(Boot.Ctx);
        tv.Text = text;
        tv.SetTextSize(ComplexUnitType.Sp, sizeSp);
        tv.SetTextColor(new Color(color));
        tv.Typeface = face ?? Regular;
        tv.SetIncludeFontPadding(false);
        return tv;
    }

    /// <summary>Заголовок экрана 56dp — «Library», «Sound adjustments»: 20sp, medium.</summary>
    public static TextView Title(string text) => Label(text, 20, Text, Medium);

    public static LinearLayout Row2()
    {
        var ll = new LinearLayout(Boot.Ctx) { Orientation = Orientation.Horizontal };
        ll.SetGravity(GravityFlags.CenterVertical);
        return ll;
    }

    public static LinearLayout Column()
    {
        var ll = new LinearLayout(Boot.Ctx) { Orientation = Orientation.Vertical };
        return ll;
    }

    public static LinearLayout.LayoutParams Lp(int width, int height, float weight = 0f)
    {
        var lp = new LinearLayout.LayoutParams(width, height) { Weight = weight };
        return lp;
    }

    public static LinearLayout.LayoutParams LpMatch(float weight = 0f) => Lp(ViewGroup.LayoutParams.MatchParent, 0, weight);

    public static FrameLayout.LayoutParams Flp(int width, int height)
        => new(width, height);

    public static View Divider()
    {
        var v = new View(Boot.Ctx);
        v.SetBackgroundColor(new Color(DividerColor));
        v.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1)));
        return v;
    }

    public static View Spacer(int heightDp)
    {
        var v = new View(Boot.Ctx);
        v.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(heightDp));
        return v;
    }

    public static TextView Hint(string text, float sizeSp = 12f)
    {
        var tv = Label(text, sizeSp, Text3);
        return tv;
    }

    /// <summary>«Карточка» раздела окна звука: скругление 14dp, фон #12FFFFFF, рамка 1dp.</summary>
    public static LinearLayout Card()
    {
        var ll = Column();
        var bg = new GradientDrawable();
        bg.SetColor(CardBg);
        bg.SetCornerRadius(Dp(14));
        bg.SetStroke(Math.Max(1, Dp(1)), new Color(CardBorder));
        ll.Background = bg;
        int p = Dp(18);
        ll.SetPadding(p, Dp(14), p, Dp(16));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.BottomMargin = Dp(12);
        ll.LayoutParameters = lp;
        return ll;
    }

    /// <summary>
    /// «GlassPill» Windows-плеера: фон #1AFFFFFF, рамка #26FFFFFF, скругление 16, отступ 16×7, 13 sp;
    /// нажатая — #4DC0A565.
    /// </summary>
    public static TextView Pill(string text, Action click)
    {
        var b = Label(text, 13, Text);
        b.Gravity = GravityFlags.Center;
        b.Background = Pressable(Round(PillBg, 16, 1, PillBorder), Round(AccentA(0x4D), 16, 1, PillBorder));
        b.SetPadding(Dp(16), Dp(8), Dp(16), Dp(8));
        b.Clickable = true;
        b.Click += (_, _) => click();
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        lp.RightMargin = Dp(8);
        b.LayoutParameters = lp;
        return b;
    }

    /// <summary>«CardButton» окна настроек: скругление 10, отступ 14×8, нажатая — рамка золотом.</summary>
    public static TextView CardButton(string text, Action click)
    {
        var b = Label(text, 13, Text);
        b.Background = Pressable(Round(PillBg, 10, 1, PillBorder), Round(unchecked((int)0x29FFFFFF), 10, 1, AccentA(0x99)));
        b.SetPadding(Dp(14), Dp(9), Dp(14), Dp(9));
        b.Clickable = true;
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Фон с нажатым состоянием (StateListDrawable).</summary>
    public static Drawable Pressable(Drawable? normal, Drawable pressed)
    {
        var d = new StateListDrawable();
        d.AddState(new[] { Android.Resource.Attribute.StatePressed }, pressed);
        d.AddState(Array.Empty<int>(), normal ?? new ColorDrawable(Color.Transparent));
        d.SetExitFadeDuration(180);
        return d;
    }

    /// <summary>Заголовок раздела «Section»: 12 sp, medium, золото, отступ сверху 16.</summary>
    public static TextView Section(string text)
    {
        var tv = Label(text, 12, Accent, Medium);
        tv.LetterSpacing = 0.04f;
        tv.SetPadding(Dp(4), Dp(16), 0, Dp(8));
        return tv;
    }

    /// <summary>«CardTitle» 16 sp белым, «CardText» 12 sp #80FFFFFF с переносом.</summary>
    public static TextView CardTitle(string text) => Label(text, 16, Text);

    public static TextView CardText(string text, float size = 12f, int color = unchecked((int)0x80FFFFFF))
    {
        var tv = Label(text, size, color);
        tv.SetLineSpacing(Dp(2), 1f);
        return tv;
    }

    /// <summary>Скруглённый фон строки/плитки.</summary>
    public static GradientDrawable Round(int color, float radiusDp, int borderWidthDp = 0, int borderColor = 0)
    {
        var d = new GradientDrawable();
        d.SetColor(color);
        d.SetCornerRadius(Dp(radiusDp));
        if (borderWidthDp > 0) d.SetStroke(Math.Max(1, Dp(borderWidthDp)), new Color(borderColor));
        return d;
    }

    public static GradientDrawable Circle(int color)
    {
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Oval);
        d.SetColor(color);
        return d;
    }

    public static GradientDrawable SceneBackground()
    {
        var d = new GradientDrawable(GradientDrawable.Orientation.TopBottom, SceneColors);
        d.SetGradientType(GradientType.LinearGradient);
        return d;
    }

    /// <summary>Дуга/сетка эквалайзера и прочие рисованные линии.</summary>
    public static Paint Stroke(int color, float widthDp)
    {
        var p = new Paint(PaintFlags.AntiAlias);
        p.SetStyle(Paint.Style.Stroke);
        p.StrokeCap = Paint.Cap.Round;
        p.Color = new Color(color);
        p.StrokeWidth = Dp(widthDp);
        return p;
    }

    public static Paint Fill(int color)
    {
        var p = new Paint(PaintFlags.AntiAlias);
        p.SetStyle(Paint.Style.Fill);
        p.Color = new Color(color);
        return p;
    }

    /// <summary>Формат времени как в плеере: 00:12.</summary>
    public static string Time(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        int total = (int)seconds;
        return $"{total / 60:00}:{total % 60:00}";
    }

}
