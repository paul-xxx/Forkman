using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;

namespace Hoditman.PC;

/// <summary>Настройки → Темы: серии кассет (вкладка «Визуализатор») и цвет акцента (вкладка «Плеер»).</summary>
public partial class SettingsWindow
{
    private readonly Border[] _makers = new Border[Enum.GetValues<CassetteMaker>().Length];
    private readonly System.Collections.Generic.Dictionary<CassetteKind, Border> _thumbs = new();

    private void Themes_Open(object sender, MouseButtonEventArgs e) => ShowThemes(true);
    private void Themes_Close(object sender, RoutedEventArgs e) => ShowThemes(false);

    private void ShowThemes(bool on)
    {
        if (on && MakerCards.Children.Count == 0)
        {
            PinBox.IsChecked = CassetteChoice.ByName(_settings.PinnedCassette) is not null;
            foreach (var maker in Enum.GetValues<CassetteMaker>()) AddMaker(maker);
            MarkMaker();
            FillAccents();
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
        MarkMaker();
        _save();
    }

    private void Pin_Changed(object sender, RoutedEventArgs e)
        => Choose(_settings.CassetteMaker, PinBox.IsChecked == true ? CassetteChoice.Dress(CassetteKind.Ucx, _settings.CassetteMaker) : null);

    private void AddMaker(CassetteMaker maker)
    {
        var pictures = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-4, 6, -4, -4) };
        foreach (var kind in CassetteChoice.Series(maker))
        {
            var frame = new Border { Margin = new Thickness(2), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Child = new Image { Source = Lying(kind) } };
            frame.MouseLeftButtonUp += (_, e) => { Choose(maker, PinBox.IsChecked == true ? kind : null); e.Handled = true; };
            _thumbs[kind] = frame;
            pictures.Children.Add(frame);
        }
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = CassetteChoice.Name(maker), Style = (Style)FindResource("CardTitle") });
        body.Children.Add(pictures);
        var card = new Border { Style = (Style)FindResource("Card"), Child = body, Cursor = Cursors.Hand, BorderThickness = new Thickness(2) };
        card.MouseLeftButtonUp += (_, _) => { if (PinBox.IsChecked != true) Choose(maker, null); };
        _makers[(int)maker] = card;
        MakerCards.Children.Add(card);
    }

    /// <summary>По качеству — рамка вокруг серии; одна на всё — вокруг самой кассеты.</summary>
    private void MarkMaker()
    {
        var pinned = CassetteChoice.ByName(_settings.PinnedCassette);
        for (int i = 0; i < _makers.Length; i++)
            _makers[i].SetResourceReference(Border.BorderBrushProperty, pinned is null && i == (int)_settings.CassetteMaker ? "Accent" : "CardIdle");
        foreach (var (kind, frame) in _thumbs)
        {
            if (kind == pinned) frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            else frame.BorderBrush = Brushes.Transparent;
        }
        MakerHow.Text = Loc.T(pinned is null ? "cassette_maker_desc" : "cassette_pin_desc");
    }

    private void Credit_Click(object sender, MouseButtonEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("http://www.c-90.org/catalogue/tapes") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    /// <summary>Кассета лёжа, без чёрных полей картинки.</summary>
    private static ImageSource? Lying(CassetteKind kind)
    {
        using var stream = AppAssets.Open("assets/cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg");
        if (stream is null) return null;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = stream;
        bmp.DecodePixelWidth = 360;                      // превью: полный размер не нужен
        bmp.EndInit();
        var turned = new TransformedBitmap(new CroppedBitmap(bmp, new Int32Rect(0, 52, 360, 574)), new RotateTransform(90));
        turned.Freeze();
        return turned;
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
