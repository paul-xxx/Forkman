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
    private readonly Border[] _makers = new Border[2];

    private void Themes_Open(object sender, MouseButtonEventArgs e) => ShowThemes(true);
    private void Themes_Close(object sender, RoutedEventArgs e) => ShowThemes(false);

    private void ShowThemes(bool on)
    {
        if (on && MakerCards.Children.Count == 0)
        {
            AddMaker(CassetteMaker.Sony, "SONY", CassetteKind.Chf, CassetteKind.Ahf, CassetteKind.UcxS, CassetteKind.Metal);
            AddMaker(CassetteMaker.Basf, "BASF", CassetteKind.BasfSuper, CassetteKind.BasfChrome, CassetteKind.BasfReference, CassetteKind.BasfMetal);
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

    private void AddMaker(CassetteMaker maker, string name, params CassetteKind[] kinds)
    {
        var pictures = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-4, 6, -4, -4) };
        foreach (var kind in kinds) pictures.Children.Add(new Image { Source = Lying(kind), Margin = new Thickness(4) });
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("CardTitle") });
        body.Children.Add(pictures);
        var card = new Border { Style = (Style)FindResource("Card"), Child = body, Cursor = Cursors.Hand, BorderThickness = new Thickness(2) };
        card.MouseLeftButtonUp += (_, _) =>
        {
            _settings.CassetteMaker = maker;
            MarkMaker();
            _save();
        };
        _makers[(int)maker] = card;
        MakerCards.Children.Add(card);
    }

    private void MarkMaker()
    {
        for (int i = 0; i < _makers.Length; i++)
            _makers[i].SetResourceReference(Border.BorderBrushProperty, i == (int)_settings.CassetteMaker ? "Accent" : "CardIdle");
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
        bmp.EndInit();
        var turned = new TransformedBitmap(new CroppedBitmap(bmp, new Int32Rect(0, 104, 720, 1148)), new RotateTransform(90));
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
