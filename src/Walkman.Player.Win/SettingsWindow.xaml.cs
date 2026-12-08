using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Walkman.Player.Win;

public partial class SettingsWindow : Window
{
    private readonly PlayerSettings _settings;
    private readonly Action _save;
    private readonly FileAssociation _association;

    /// <param name="association">Где регистрироваться (автотест передаёт тестовую ветку реестра).</param>
    public SettingsWindow(PlayerSettings settings, Action save, FileAssociation? association = null)
    {
        _settings = settings;
        _save = save;
        _association = association ?? new FileAssociation();
        InitializeComponent();
        WindowFit.Attach(this);
        WindowMotion.Attach(this, animateOpenClose: true);

        ResumeBox.IsChecked = settings.ResumePosition;
        AutoPlayBox.IsChecked = settings.AutoPlay;
        WindowBox.IsChecked = settings.RememberWindow;
        DiscordBox.IsChecked = settings.DiscordPresence;
        CoversBox.IsChecked = settings.DiscordCovers;
        FillOutput();
        DiscordIdBox.Text = DiscordPresence.EffectiveAppId(settings.DiscordAppId);
        RefreshAssociation();
#if DEBUG
        VersionText.Text = "Walkman Player · Debug · " + FileAssociation.CurrentExe;
#else
        VersionText.Text = "Walkman Player · " + FileAssociation.CurrentExe;
#endif
        Loaded += (_, _) => PlayIntro();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        _settings.ResumePosition = ResumeBox.IsChecked == true;
        _settings.AutoPlay = AutoPlayBox.IsChecked == true;
        _settings.RememberWindow = WindowBox.IsChecked == true;
        _save();
    }

    // ─── вывод звука ─────────────────────────────────────────────────────
    private bool _outputLoading;
    private System.Collections.Generic.List<WasapiOut.Device> _devices = new();
    private Action? _refreshOutput;

    private void FillOutput()
    {
        _outputLoading = true;
        OutputModeBox.ItemsSource = new[] { "Обычный — для всех", "Прямой — для аудиофилов" };
        OutputModeBox.SelectedIndex = _settings.OutputMode == OutputMode.Exclusive ? 1 : 0;
        _devices = WasapiOut.Devices();
        var names = new System.Collections.Generic.List<string> { "Системное по умолчанию" };
        names.AddRange(_devices.Select(d => d.Name));
        int sel = _devices.FindIndex(d => d.Id == _settings.OutputDevice);
        if (sel < 0 && _settings.OutputDevice.Length > 0) names.Add("Отключённое устройство");
        OutputDeviceBox.ItemsSource = names;
        OutputDeviceBox.SelectedIndex = sel >= 0 ? sel + 1 : _settings.OutputDevice.Length > 0 ? names.Count - 1 : 0;
        UpdateOutputHint();
        _outputLoading = false;
    }

    private void UpdateOutputHint()
    {
        OutputModeHint.Text = OutputModeBox.SelectedIndex == 1
            ? "Звук идёт прямо на звуковую карту, мимо микшера Windows, в частоте и разрядности трека (если карта их поддерживает). " +
              "Пока плеер играет, другие программы это устройство не слышат, а регулятор громкости Windows не действует — громкость задаётся в плеере. " +
              "На паузе дольше 5 секунд карта освобождается."
            : "Как у всех программ: звук идёт через микшер Windows, работает громкость Windows, другие программы звучат одновременно. " +
              "Без обрезки до 16 бит — поток 32 бит.";
    }

    private void Output_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateOutputHint();
        if (_outputLoading) return;
        _settings.OutputMode = OutputModeBox.SelectedIndex == 1 ? OutputMode.Exclusive : OutputMode.Shared;
        int d = OutputDeviceBox.SelectedIndex - 1;
        if (d >= 0 && d < _devices.Count) _settings.OutputDevice = _devices[d].Id;
        else if (OutputDeviceBox.SelectedIndex == 0) _settings.OutputDevice = "";
        _save();
        _refreshOutput?.Invoke();
    }

    /// <summary>Строка «Сейчас: …» под выбором вывода (обновляется раз в секунду).</summary>
    public void AttachOutput(Func<string> status)
    {
        void Show() => OutputStatusText.Text = "Сейчас: " + status();
        _refreshOutput = Show;
        Show();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Show();
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private void DiscordMore_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        bool show = DiscordAdvanced.Visibility != Visibility.Visible;
        DiscordAdvanced.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DiscordMoreLink.Text = show ? "Дополнительно ▴" : "Дополнительно ▾";
    }

    /// <summary>Показывать состояние подключения к Discord под переключателем.</summary>
    public void AttachDiscord(DiscordPresence discord)
    {
        void Show(string s) => Dispatcher.BeginInvoke(() => DiscordStatus.Text = "Состояние: " + s);
        Show(discord.Status);
        discord.StatusChanged += Show;
        Closed += (_, _) => discord.StatusChanged -= Show;
    }

    private void Discord_Changed(object sender, RoutedEventArgs e)
    {
        _settings.DiscordPresence = DiscordBox.IsChecked == true;
        _settings.DiscordCovers = CoversBox.IsChecked == true;
        _save();
    }

    private void DiscordId_Changed(object sender, RoutedEventArgs e)
    {
        // ID приложения — только цифры
        string id = new string(DiscordIdBox.Text.Where(char.IsDigit).ToArray());
        if (id == DiscordPresence.DefaultAppId) id = "";      // по умолчанию — не хранить
        DiscordIdBox.Text = DiscordPresence.EffectiveAppId(id);
        if (id == _settings.DiscordAppId) return;
        _settings.DiscordAppId = id;
        _save();
    }

    private void DiscordId_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) DiscordId_Changed(sender, e);
    }

    private void RefreshAssociation()
    {
        string? exe = _association.RegisteredExe();
        AssocBox.IsChecked = exe is not null;
        if (exe is null)
            AssocStatus.Text = "Не связан с аудиофайлами";
        else if (string.Equals(exe, FileAssociation.CurrentExe, StringComparison.OrdinalIgnoreCase))
            AssocStatus.Text = $"Связан с {FileAssociation.Extensions.Length} типами файлов";
        else
            AssocStatus.Text = "Связан с другой копией плеера: " + exe + " — включите ещё раз, чтобы открывать этой";
        DefaultAppsButton.IsEnabled = exe is not null;
    }

    private void Assoc_Changed(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AssocBox.IsChecked == true) _association.Register(FileAssociation.CurrentExe);
            else _association.Unregister();
        }
        catch (Exception ex)
        {
            AssocStatus.Text = "Не получилось: " + ex.Message;
            return;
        }
        RefreshAssociation();
    }

    private void DefaultApps_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AssocStatus.Text = "Не открылись параметры: " + ex.Message;
        }
    }

    private void PlayIntro()
    {
        int i = 0;
        foreach (UIElement card in Cards.Children)
        {
            var shift = new TranslateTransform(0, 18);
            card.RenderTransform = shift;
            card.Opacity = 0;
            var begin = TimeSpan.FromMilliseconds(40 * i++);
            card.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = begin });
            shift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(380))
                { BeginTime = begin, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    public void SkipIntroForTest()
    {
        WindowMotion.Finish(this);
        foreach (UIElement card in Cards.Children)
        {
            card.BeginAnimation(OpacityProperty, null);
            card.Opacity = 1;
            card.RenderTransform = Transform.Identity;
        }
    }
}
