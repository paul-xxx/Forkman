using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Hoditman.PC;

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
        ShakeBox.IsChecked = settings.ShakeChews;
        ReelBox.IsChecked = settings.ReelTouch;
        DiscordBox.IsChecked = settings.DiscordPresence;
        CoversBox.IsChecked = settings.DiscordCovers;
        FillJoin();
        FillOutput();
        DiscordIdBox.Text = DiscordPresence.EffectiveAppId(settings.DiscordAppId);
        RefreshAssociation();
        FillLanguages();
        Loc.Changed += OnLanguageChanged;
        Closed += (_, _) => Loc.Changed -= OnLanguageChanged;
#if DEBUG
        VersionText.Text = "Hoditman Player · Debug · " + FileAssociation.CurrentExe;
#else
        VersionText.Text = "Hoditman Player · " + FileAssociation.CurrentExe;
#endif
        Loaded += (_, _) => PlayIntro();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        _settings.ResumePosition = ResumeBox.IsChecked == true;
        _settings.AutoPlay = AutoPlayBox.IsChecked == true;
        _settings.RememberWindow = WindowBox.IsChecked == true;
        _settings.ShakeChews = ShakeBox.IsChecked == true;
        _settings.ReelTouch = ReelBox.IsChecked == true;
        _save();
    }

    // ─── что между треками ─────────────────────────────────────────────────
    private bool _joinLoading = true;

    private void FillJoin()
    {
        _joinLoading = true;
        JoinBox.ItemsSource = new[] { Loc.T("join_off"), Loc.T("join_gapless"), Loc.T("join_crossfade") };
        JoinBox.SelectedIndex = (int)_settings.Join;
        CrossfadeSlider.Value = _settings.CrossfadeSeconds;
        AlbumsBox.IsChecked = _settings.AlbumsGapless;
        _joinLoading = false;
        ShowJoin();
    }

    private void ShowJoin()
    {
        JoinHint.Text = Loc.T(_settings.Join switch
        {
            Hoditman.Core.Sound.JoinMode.Off => "join_off_hint",
            Hoditman.Core.Sound.JoinMode.Gapless => "join_gapless_hint",
            _ => "join_crossfade_hint"
        });
        CrossfadeText.Text = Loc.F("join_seconds", _settings.CrossfadeSeconds);
        CrossfadeBody.Visibility = _settings.Join == Hoditman.Core.Sound.JoinMode.Crossfade ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Join_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_joinLoading) return;
        _settings.Join = (Hoditman.Core.Sound.JoinMode)Math.Max(0, JoinBox.SelectedIndex);
        ShowJoin();
        _save();
    }

    private void Crossfade_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_joinLoading) return;
        _settings.CrossfadeSeconds = (int)Math.Round(e.NewValue);
        ShowJoin();
        _save();
    }

    private void Albums_Changed(object sender, RoutedEventArgs e)
    {
        _settings.AlbumsGapless = AlbumsBox.IsChecked == true;
        _save();
    }

    // ─── вывод звука ─────────────────────────────────────────────────────
    private bool _outputLoading;
    private System.Collections.Generic.List<WasapiOut.Device> _devices = new();
    private Action? _refreshOutput;

    private void FillOutput()
    {
        _outputLoading = true;
        OutputModeBox.ItemsSource = new[] { Loc.T("output_shared"), Loc.T("output_exclusive") };
        OutputModeBox.SelectedIndex = _settings.OutputMode == OutputMode.Exclusive ? 1 : 0;
        _devices = WasapiOut.Devices();
        var names = new System.Collections.Generic.List<string> { Loc.T("device_default") };
        names.AddRange(_devices.Select(d => d.Name));
        int sel = _devices.FindIndex(d => d.Id == _settings.OutputDevice);
        if (sel < 0 && _settings.OutputDevice.Length > 0) names.Add(Loc.T("device_missing"));
        OutputDeviceBox.ItemsSource = names;
        OutputDeviceBox.SelectedIndex = sel >= 0 ? sel + 1 : _settings.OutputDevice.Length > 0 ? names.Count - 1 : 0;
        UpdateOutputHint();
        _outputLoading = false;
    }

    private void UpdateOutputHint()
    {
        OutputModeHint.Text = Loc.T(OutputModeBox.SelectedIndex == 1 ? "output_exclusive_hint" : "output_shared_hint");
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
        void Show() => OutputStatusText.Text = Loc.F("output_now", status());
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
        DiscordMoreLink.Text = Loc.T(show ? "more_open" : "more_closed");
    }

    /// <summary>Показывать состояние подключения к Discord под переключателем.</summary>
    public void AttachDiscord(DiscordPresence discord)
    {
        void Show(string s) => Dispatcher.BeginInvoke(() => DiscordStatus.Text = Loc.F("status_line", s));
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
            AssocStatus.Text = Loc.T("assoc_none");
        else if (string.Equals(exe, FileAssociation.CurrentExe, StringComparison.OrdinalIgnoreCase))
            AssocStatus.Text = Loc.F("assoc_ok", FileAssociation.Extensions.Length);
        else
            AssocStatus.Text = Loc.F("assoc_other", exe);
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
            AssocStatus.Text = Loc.F("failed", ex.Message);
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
            AssocStatus.Text = Loc.F("settings_open_failed", ex.Message);
        }
    }

    // ─── язык интерфейса ─────────────────────────────────────────────────
    private bool _languageLoading;

    private void FillLanguages()
    {
        _languageLoading = true;
        var items = new System.Collections.Generic.List<string> { Loc.T("language_system") };
        items.AddRange(Loc.Languages.Select(l => l.Name));
        LanguageBox.ItemsSource = items;
        LanguageBox.SelectedIndex = Array.FindIndex(Loc.Languages, l => l.Code == _settings.Language) + 1;
        _languageLoading = false;
    }

    private void Language_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_languageLoading || LanguageBox.SelectedIndex < 0) return;
        int i = LanguageBox.SelectedIndex;
        _settings.Language = i == 0 ? "" : Loc.Languages[i - 1].Code;
        _save();
        Loc.Set(_settings.Language);
    }

    /// <summary>Язык сменился: XAML обновился сам, строки из кода собираем заново (после текущего события).</summary>
    private void OnLanguageChanged() => Dispatcher.BeginInvoke(() =>
    {
        FillOutput();
        RefreshAssociation();
        FillLanguages();
        _refreshOutput?.Invoke();
        DiscordMoreLink.Text = Loc.T(DiscordAdvanced.Visibility == Visibility.Visible ? "more_open" : "more_closed");
    });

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
