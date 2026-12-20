using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Hoditman.Core.Library;

namespace Hoditman.PC;

/// <summary>
/// Текст песни поверх размытой обложки. Караоке: поющаяся строка светится и держится посередине,
/// щелчок по строке перематывает к ней. Обычный текст просто листается. Пока слушатель листает
/// сам, караоке его не дёргает и возвращается к текущей строке через несколько секунд.
/// </summary>
public sealed class LyricsView : Grid
{
    private const int ManualPause = 4000;
    private static readonly Brush Bright = Frozen(0xFFFFFFFF), Dim = Frozen(0x66FFFFFF), Unsung = Frozen(0x8CFFFFFF), Reading = Frozen(0xE6FFFFFF), Second = Frozen(0xFFF0D595);

    private readonly ScrollViewer _scroll;
    private readonly StackPanel _lines = new();
    private readonly List<TextBlock> _blocks = new();
    private Lyrics? _lyrics;
    private int _active = -1, _sung = -1;
    private long _manualUntil;

    /// <summary>Щёлкнули по строке караоке: перемотать на эту секунду.</summary>
    public event Action<double>? SeekRequested;

    public LyricsView(TextBlock title, TextBlock artist)
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel { Margin = new Thickness(24, 2, 24, 8) };
        head.Children.Add(Mirror(title, 17, 1));
        head.Children.Add(Mirror(artist, 13, 0.65));
        Children.Add(head);

        _scroll = new ScrollViewer
        {
            Content = _lines, Focusable = false, PanningMode = PanningMode.VerticalOnly,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new(Colors.Transparent, 0), new(Colors.Black, 0.10), new(Colors.Black, 0.88), new(Colors.Transparent, 1)
            }, 90)
        };
        SetRow(_scroll, 1);
        Children.Add(_scroll);
        _scroll.PreviewMouseWheel += (_, _) => Manual();
        _scroll.ManipulationStarted += (_, _) => Manual();
        _scroll.SizeChanged += (_, _) => { Pad(); Follow(animate: false); };
    }

    private static Brush Frozen(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    private static TextBlock Mirror(TextBlock source, double size, double opacity)
    {
        var t = new TextBlock { FontSize = size, Opacity = opacity, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text") { Source = source });
        return t;
    }

    public void Show(Lyrics? lyrics)
    {
        _lyrics = lyrics;
        _active = _sung = -1;
        _manualUntil = 0;
        _lines.Children.Clear();
        _blocks.Clear();
        _scroll.ScrollToTop();
        if (lyrics is null) return;
        bool synced = lyrics.Synced;
        _scroll.VerticalScrollBarVisibility = synced ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        foreach (var line in lyrics.Lines)
        {
            var t = new TextBlock
            {
                Text = line.Text.Length > 0 ? line.Text : synced ? "♪" : " ",
                FontSize = synced ? 21 : 16, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                Foreground = synced ? Dim : Reading, Padding = new Thickness(28, synced ? 8 : 3, 28, synced ? 8 : 3),
                RenderTransform = new TranslateTransform(),
                Background = Brushes.Transparent        // щелчок ловит вся строка, а не только буквы
            };
            if (synced)
            {
                t.Cursor = Cursors.Hand;
                double start = line.Start;
                t.MouseLeftButtonUp += (_, _) =>
                {
                    _manualUntil = 0;
                    SeekRequested?.Invoke(start);
                };
            }
            _blocks.Add(t);
            _lines.Children.Add(t);
        }
        Pad();
    }

    /// <summary>У караоке сверху и снизу пусто, чтобы первая и последняя строки тоже вставали посередине.</summary>
    private void Pad()
    {
        double half = _lyrics is { Synced: true } ? Math.Max(0, _scroll.ActualHeight / 2 - 24) : 28;
        _lines.Margin = new Thickness(0, half, 0, half);
    }

    private void Manual() => _manualUntil = Environment.TickCount64 + ManualPause;

    /// <summary>Подсветить то, что поют на этой секунде, и подвести строку к середине.</summary>
    public void Update(double seconds, bool animate = true)
    {
        if (_lyrics is not { Synced: true } lyrics) return;
        int at = lyrics.LineAt(seconds);
        if (at != _active)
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
        if (Environment.TickCount64 >= _manualUntil) Follow(animate);
    }

    /// <summary>sung: −1 — не поют, иначе сколько букв уже спето.</summary>
    private void Paint(int index, int sung)
    {
        var block = _blocks[index];
        string text = _lyrics!.Lines[index].Text;
        if (sung < 0 || text.Length == 0 || sung >= text.Length)
        {
            block.Text = text.Length > 0 ? text : "♪";
            block.Foreground = sung < 0 ? Dim : Lit(index);
            return;
        }
        block.Inlines.Clear();
        block.Inlines.Add(new Run(text[..sung]) { Foreground = Lit(index) });
        block.Inlines.Add(new Run(text[sung..]) { Foreground = Unsung });
    }

    /// <summary>Второй голос дуэта светится теплее первого.</summary>
    private Brush Lit(int index) => _lyrics!.Lines[index].Voice > 1 ? Second : Bright;

    private void Follow(bool animate)
    {
        if (_lyrics is not { Synced: true } || _blocks.Count == 0 || _scroll.ActualHeight < 1) return;
        var block = _blocks[Math.Max(0, _active)];
        if (!block.IsArrangeValid || block.ActualHeight < 1) UpdateLayout();
        double y = VisualTreeHelper.GetOffset(block).Y + block.ActualHeight / 2 + _lines.Margin.Top;
        double from = _scroll.VerticalOffset, to = Math.Clamp(y - _scroll.ActualHeight / 2, 0, _scroll.ScrollableHeight);
        if (Math.Abs(to - from) < 0.5) return;
        _scroll.ScrollToVerticalOffset(to);
        _scroll.UpdateLayout();
        Pull(to - from, animate);
    }

    /// <summary>
    /// Список уже стоит на новом месте, а строки туда съезжаются: каждая следующая трогается чуть позже
    /// предыдущей, и нижние подтягиваются за верхними. При перемотке назад — наоборот, верхние за нижними.
    /// </summary>
    private void Pull(double moved, bool animate)
    {
        double limit = _scroll.ActualHeight * 0.7, top = _scroll.VerticalOffset - limit - 80, bottom = _scroll.VerticalOffset + _scroll.ActualHeight + limit + 80;
        double shift = Math.Clamp(moved, -limit, limit);
        for (int i = 0; i < _blocks.Count; i++)
        {
            var move = (TranslateTransform)_blocks[i].RenderTransform;
            double y = VisualTreeHelper.GetOffset(_blocks[i]).Y + _lines.Margin.Top, now = move.Y;
            move.BeginAnimation(TranslateTransform.YProperty, null);
            move.Y = 0;
            if (!animate || y < top || y > bottom) continue;
            move.Y = Math.Clamp(now + shift, -limit, limit);
            int behind = Math.Clamp(moved > 0 ? i - _active + 1 : _active + 1 - i, 0, 12);
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(move.Y, 0, TimeSpan.FromMilliseconds(580))
            {
                BeginTime = TimeSpan.FromMilliseconds(behind * 26), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    // ─── для автотеста ─────────────────────────────────────────────────────
    internal int ActiveLine => _active;
    internal int SungLetters => _sung;
    internal int LineCount => _blocks.Count;
    /// <summary>Насколько середина текущей строки отстоит от середины окна текста, px.</summary>
    internal double OffCenter => Math.Abs(_blocks[Math.Max(0, _active)].TranslatePoint(new Point(0, _blocks[Math.Max(0, _active)].ActualHeight / 2), _scroll).Y - _scroll.ActualHeight / 2);
    internal void ClickLine(int index) => _blocks[index].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
    internal void WheelForTest(double to) { Manual(); _scroll.ScrollToVerticalOffset(to); }
    internal double ScrollOffset => _scroll.VerticalOffset;
    /// <summary>Насколько строка ещё не доехала до места, px.</summary>
    internal double Lag(int index) => Math.Abs(((TranslateTransform)_blocks[index].RenderTransform).Y);
}
