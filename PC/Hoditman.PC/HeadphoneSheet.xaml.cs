using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hoditman.Core.Sound;

namespace Hoditman.PC;

/// <summary>Каталог наушников OPRA: поиск по марке и модели, внизу — чей это каталог.</summary>
public partial class HeadphoneSheet : UserControl
{
    private static readonly Lazy<Task<HeadphoneDatabase?>> Database = new(() => Task.Run(() =>
    {
        try
        {
            using var s = AppAssets.Open("assets/opra/headphones.bin");
            return s is null ? null : HeadphoneDatabase.Load(s);
        }
        catch (Exception) { return null; }
    }));

    /// <summary>База читается один раз и в фоне (null — файла нет или он испорчен).</summary>
    public static Task<HeadphoneDatabase?> LoadAsync() => Database.Value;

    private HeadphoneDatabase? _db;

    /// <summary>Выбрана модель; null — закрыли без выбора.</summary>
    public event Action<HeadphoneModel?>? Finished;

    public HeadphoneSheet()
    {
        InitializeComponent();
        using var logo = AppAssets.Open("assets/opra/opra_logo.png");
        if (logo is null) return;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = logo;
        image.EndInit();
        image.Freeze();
        Logo.OpacityMask = new ImageBrush(image) { Stretch = Stretch.Uniform };   // логотип чёрный, фон тёмный
    }

    public async void Begin(string? current)
    {
        Query.Text = "";
        _db = await LoadAsync();
        Show(current);
        Query.Focus();
    }

    private void Show(string? select = null)
    {
        var found = _db?.Search(Query.Text);
        Results.ItemsSource = found;
        CountText.Text = (found?.Count ?? 0).ToString("N0", Loc.Culture);
        Nothing.Visibility = found is { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        if (found is not { Count: > 0 }) return;
        var item = select is null ? null : _db!.Find(select);
        Results.SelectedItem = item;
        Results.ScrollIntoView(item ?? found[0]);
    }

    /// <summary>Автотест: ввести запрос.</summary>
    public async Task SearchForTestAsync(string query)
    {
        _db = await LoadAsync();
        Query.Text = query;
        UpdateLayout();
    }

    private void Query_Changed(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_db is not null) Show();
    }

    private void Results_Click(object sender, MouseButtonEventArgs e)
    {
        // щелчок по полосе прокрутки — не выбор
        if ((e.OriginalSource as FrameworkElement)?.DataContext is HeadphoneModel model) Finished?.Invoke(model);
    }

    private void Sheet_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Finished?.Invoke(null); break;
            case Key.Enter when Results.Items.Count > 0:
                Finished?.Invoke((HeadphoneModel)(Results.SelectedItem ?? Results.Items[0])); break;
            case Key.Down or Key.Up when Results.Items.Count > 0:
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Results.Items.Count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(null);
    private void Link_Click(object sender, RoutedEventArgs e) => OpenProject();

    public static void OpenProject()
    {
        try { Process.Start(new ProcessStartInfo(HeadphoneDatabase.ProjectUrl) { UseShellExecute = true }); }
        catch (Exception) { /* нет браузера — не страшно */ }
    }
}
