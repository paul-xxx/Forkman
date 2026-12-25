using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;

namespace Hoditman.PC;

/// <summary>Настройки → Темы: витрина кассет (вкладка «Визуализатор») и цвет акцента (вкладка «Плеер»).</summary>
public partial class SettingsWindow
{
    private readonly Border[] _makers = new Border[Enum.GetValues<CassetteMaker>().Length];
    private CassetteMaker _maker;                    // серия на витрине, не обязательно выбранная
    private CassetteKind[] _kinds = Array.Empty<CassetteKind>();
    private int _front;

    private void Themes_Open(object sender, MouseButtonEventArgs e) => ShowThemes(true);
    private void Themes_Close(object sender, RoutedEventArgs e) => ShowThemes(false);

    internal void ShowThemesForTest(CassetteMaker maker, int front) { ShowThemes(true); Open(maker, front); }

    private void ShowThemes(bool on)
    {
        if (on && MakerChips.Children.Count == 0)
        {
            KindChips.Children.Add(Chip(Loc.T("visual_cassette"), true));
            foreach (string later in new[] { Loc.T("visual_vinyl"), "Milkdrop 2" })
            {
                var chip = Chip(later + "  ·  " + Loc.T("visual_soon"), false);
                chip.Opacity = 0.5;
                KindChips.Children.Add(chip);
            }
            foreach (var maker in Enum.GetValues<CassetteMaker>())
            {
                var chip = Chip(CassetteChoice.Name(maker), false);
                chip.Cursor = Cursors.Hand;
                chip.MouseLeftButtonUp += (_, _) => Open(maker, 0);
                _makers[(int)maker] = chip;
                MakerChips.Children.Add(chip);
            }
            Shelf.Turned += index => { _front = index; ShowFront(); };
            Shelf.Picked += Take;
            FillAccents();
        }
        if (on)
        {
            var pinned = CassetteChoice.ByName(_settings.PinnedCassette);
            PinBox.IsChecked = pinned is not null;
            var maker = _settings.CassetteMaker;
            Open(maker, Array.IndexOf(CassetteChoice.Series(maker), pinned ?? CassetteChoice.Dress(CassetteKind.Ucx, maker)));
        }
        ThemesView.Visibility = ThemesCaption.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        MainView.Visibility = SettingsCaption.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(ThemesCaption, true);
    }

    private void ThemeTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PlayerPanel is null) return;                 // ещё идёт InitializeComponent
        bool player = ThemePlayerTab.IsChecked == true;
        PlayerPanel.Visibility = player ? Visibility.Visible : Visibility.Collapsed;
        VisualizerPanel.Visibility = player ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Choose(CassetteMaker maker, CassetteKind? pinned)
    {
        _settings.CassetteMaker = maker;
        _settings.PinnedCassette = pinned is { } one ? CassetteChoice.FileName(one) : "";
        ShowFront();
        _save();
    }

    private void Pin_Changed(object sender, RoutedEventArgs e)
    {
        if (PinBox.IsChecked == true) Choose(_maker, _kinds[_front]);
        else Choose(_settings.CassetteMaker, null);
    }

    /// <summary>«Выбрать»: одна на все файлы или вся серия, по качеству файла.</summary>
    private void Take() => Choose(_maker, PinBox.IsChecked == true ? _kinds[_front] : null);
    private void Take_Click(object sender, MouseButtonEventArgs e) => Take();

    private static Border Chip(string text, bool on)
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(1), Padding = new Thickness(15, 7, 15, 7), Margin = new Thickness(0, 0, 8, 8),
            Child = new TextBlock { Text = text, FontSize = 13.5 }
        };
        Mark(chip, on);
        return chip;
    }

    private static void Mark(Border chip, bool on)
    {
        chip.SetResourceReference(Border.BackgroundProperty, on ? "Accent33" : "CardIdle");
        chip.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "CardIdle");
        ((TextBlock)chip.Child).SetResourceReference(TextBlock.ForegroundProperty, on ? "Text" : "Text2");
    }

    private void Open(CassetteMaker maker, int front)
    {
        _maker = maker;
        _kinds = CassetteChoice.Series(maker);
        _front = Math.Clamp(front, 0, _kinds.Length - 1);
        for (int i = 0; i < _makers.Length; i++) Mark(_makers[i], i == (int)maker);
        Shelf.Show(_kinds, _front);
        ShowFront();
    }

    private void ShowFront()
    {
        var kind = _kinds[_front];
        var pinned = CassetteChoice.ByName(_settings.PinnedCassette);
        string maker = CassetteChoice.Name(_maker);
        ShownName.Text = CassetteChoice.Title(kind);
        ShownPlace.Text = $"{maker} · {_front + 1} / {_kinds.Length}";
        ShownDots.Children.Clear();
        for (int i = 0; i < _kinds.Length; i++)
        {
            var dot = new Border { Width = i == _front ? 14 : 5, Height = 5, CornerRadius = new CornerRadius(2.5), Margin = new Thickness(2.5, 0, 2.5, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, i == _front ? "Accent" : "Text3");
            ShownDots.Children.Add(dot);
        }
        bool taken = pinned is { } one ? one == kind : _maker == _settings.CassetteMaker;
        string word = Loc.T(taken ? "visual_chosen" : "visual_choose");
        TakeText.Text = pinned is null ? word + " · " + maker : word;          // без закрепления выбирается вся серия
        TakeText.Foreground = taken ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x17, 0x13, 0x0A));
        TakeButton.SetResourceReference(Border.BackgroundProperty, taken ? "CardIdle" : "Accent");
        MakerHow.Text = Loc.T(pinned is null ? "cassette_maker_desc" : "cassette_pin_desc");
    }

    private void Credit_Click(object sender, MouseButtonEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("http://www.c-90.org/catalogue/tapes") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    private void FillAccents()
    {
        AccentDots.Children.Clear();
        uint now = AccentTheme.Rgb(_settings.Accent);
        foreach (var (key, rgb) in AccentTheme.All)
        {
            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var ring = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(21), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 8, 0),
                Background = Brushes.Transparent, BorderBrush = rgb == now ? Brushes.White : Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new Ellipse { Width = 30, Height = 30, Fill = new SolidColorBrush(color) }
            };
            ring.MouseLeftButtonUp += (_, _) =>
            {
                _settings.Accent = key;
                App.SetAccent(key);
                FillAccents();
                _save();
            };
            AccentDots.Children.Add(ring);
        }
    }
}
