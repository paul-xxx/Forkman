using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Hoditman.Core.Sound;

namespace Hoditman.PC;

public partial class SoundWindow : Window
{
    private readonly PlayerEngine _engine;
    private readonly Slider[] _bands = new Slider[10];
    private readonly TextBlock[] _values = new TextBlock[10];
    private bool _loading = true;

    private static readonly string[] BandLabels =
    {
        "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"
    };

    public event EventHandler? SettingsChanged;

    /// <summary>Автотест: раскрыть список пресетов (для снимка экрана).</summary>
    public void OpenPresetDropDownForTest() => PresetBox.IsDropDownOpen = true;

    public SoundWindow(PlayerEngine engine)
    {
        _engine = engine;
        InitializeComponent();
        WindowFit.Attach(this);
        WindowMotion.Attach(this, animateOpenClose: true);

        BuildBandSliders();
        FillCombos();
        Load();

        EqCanvas.SizeChanged += (_, _) => DrawCurve();
        HpCanvas.SizeChanged += (_, _) => DrawHeadphones();
        HpPanel.Finished += OnHeadphonesPicked;
        _loading = false;
        DrawCurve();
        Loaded += (_, _) => PlayIntro();
        Loc.Changed += Relocalize;
        Closed += (_, _) => Loc.Changed -= Relocalize;
    }

    /// <summary>Язык сменился: подписи из кода (наушники, дБ, справка) собираем заново.</summary>
    private void Relocalize()
    {
        _loading = true;
        FillCombos();
        Load();
        _loading = false;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Карточки проявляются по очереди и чуть поднимаются снизу.</summary>
    private void PlayIntro()
    {
        int i = 0;
        foreach (UIElement card in Cards.Children)
        {
            var shift = new TranslateTransform(0, 18);
            card.RenderTransform = shift;
            card.Opacity = 0;
            var begin = TimeSpan.FromMilliseconds(40 * i++);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            card.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = begin });
            shift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = begin, EasingFunction = ease });
        }
    }

    /// <summary>Снимок экрана: сразу конечное состояние, без анимации появления.</summary>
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

    private void BuildBandSliders()
    {
        var grid = new UniformGrid { Rows = 1, Columns = 10 };
        for (int i = 0; i < 10; i++)
        {
            var panel = new StackPanel { Margin = new Thickness(2, 0, 2, 0) };
            var slider = new Slider
            {
                Style = (Style)FindResource("EqSlider"),
                Minimum = -20,
                Maximum = 20,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true,
                Height = 120,
                HorizontalAlignment = HorizontalAlignment.Center,
                Value = 0
            };
            int index = i;
            slider.ValueChanged += (_, _) =>
            {
                if (_loading) return;
                ApplyBand(index, (int)Math.Round(slider.Value));
            };

            var label = new TextBlock
            {
                Text = BandLabels[i],
                FontSize = 10.5,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = new SolidColorBrush(Color.FromArgb(153, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var value = new TextBlock
            {
                Text = "0",
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(192, 165, 101)),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            panel.Children.Add(slider);
            panel.Children.Add(label);
            panel.Children.Add(value);
            grid.Children.Add(panel);

            _bands[i] = slider;
            _values[i] = value;
        }
        BandHost.Content = grid;
    }

    private void FillCombos()
    {
        PresetBox.ItemsSource = new[]
        {
            "Off", "Bright", "Excited", "Mellow", "Relaxed", "Vocal", "Custom 1", "Custom 2"
        };
        VinylTypeBox.ItemsSource = new[] { "Standard", "Arm resonance", "Turntable", "Surface noise" };
        DcTypeBox.ItemsSource = new[]
        {
            "Type A LOW", "Type A STANDARD", "Type A HIGH",
            "Type B LOW", "Type B STANDARD", "Type B HIGH",
            "Type C LOW", "Type C STANDARD", "Type C HIGH"
        };
    }

    // ─── коррекция под свои наушники ─────────────────────────────────────────
    private HeadphoneModel? _hpModel;

    private async void UpdateHeadphones()
    {
        var s = _engine.Settings;
        var p = s.HeadphoneProfile;
        HpBox.IsChecked = s.HeadphoneEqActive;
        HpName.Text = p?.Headphones ?? Loc.T("hp_choose");
        HpBody.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        DrawHeadphones();
        if (p is null) return;
        HpAuthor.Text = Loc.F("hp_by", p.Author);
        HpLevel.Text = Loc.F("hp_quieter", HeadphoneEq.Preamp(p).ToString("0.#", Loc.Culture));
        if (_hpModel?.Name != p.Headphones) ShowProfiles(new[] { p }, p);       // база ещё читается — пока один
        var model = _hpModel?.Name == p.Headphones ? _hpModel : (await HeadphoneSheet.LoadAsync())?.Find(p.Headphones);
        if (model is null || s.HeadphoneProfile != p) return;
        _hpModel = model;
        ShowProfiles(model.Profiles, p);
    }

    private void ShowProfiles(IReadOnlyList<HeadphoneProfile> profiles, HeadphoneProfile current)
    {
        bool was = _loading;
        _loading = true;
        HpProfileBox.ItemsSource = profiles.Select(p => p.Source).ToArray();
        HpProfileBox.SelectedIndex = Math.Max(0, profiles.ToList().FindIndex(p => p.Id == current.Id));
        HpProfileBox.IsEnabled = profiles.Count > 1;
        _loading = was;
    }

    private void SetHeadphoneProfile(HeadphoneProfile profile)
    {
        _engine.Settings.HeadphoneProfile = profile;
        _engine.Settings.HeadphoneEqEnabled = true;
        UpdateHeadphones();
        Apply();
    }

    private void Hp_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (HpBox.IsChecked == true && _engine.Settings.HeadphoneProfile is null)
        {
            HpBox.IsChecked = false;          // сначала надо выбрать модель
            OpenHeadphones();
            return;
        }
        _engine.Settings.HeadphoneEqEnabled = HpBox.IsChecked == true;
        UpdateHeadphones();
        Apply();
    }

    private void HpProfile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _hpModel is null || HpProfileBox.SelectedIndex < 0) return;
        SetHeadphoneProfile(_hpModel.Profiles[HpProfileBox.SelectedIndex]);
    }

    private void HpPick_Click(object sender, RoutedEventArgs e) => OpenHeadphones();
    private void HpLink_Click(object sender, RoutedEventArgs e) => HeadphoneSheet.OpenProject();

    private void OpenHeadphones(bool animate = true)
    {
        HpPanel.Visibility = Visibility.Visible;
        HpPanel.Begin(_engine.Settings.HeadphoneProfile?.Headphones);
        HpPanel.BeginAnimation(OpacityProperty, animate ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) : null);
        if (!animate) return;
        var shift = new TranslateTransform();
        HpPanel.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Math.Max(200, ActualHeight) * 0.1, 0, TimeSpan.FromMilliseconds(320))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void OnHeadphonesPicked(HeadphoneModel? model)
    {
        if (model is not null)
        {
            _hpModel = model;
            SetHeadphoneProfile(model.Profiles[0]);
        }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => HpPanel.Visibility = Visibility.Collapsed;
        HpPanel.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Автотест: выбрать модель, как щелчком по строке, и показать карточку или каталог.</summary>
    public async System.Threading.Tasks.Task<string> ShowHeadphonesForTest(string query, bool catalog)
    {
        OpenHeadphones(animate: false);
        await HpPanel.SearchForTestAsync(query);
        var db = await HeadphoneSheet.LoadAsync();
        if (catalog) { UpdateLayout(); return ""; }
        OnHeadphonesPicked(db!.Search(query)[0]);
        HpPanel.BeginAnimation(OpacityProperty, null);
        HpPanel.Visibility = Visibility.Collapsed;
        UpdateLayout();
        CardsScroll.ScrollToVerticalOffset(Math.Max(0, HpCard.TransformToAncestor(Cards).Transform(new Point(0, 0)).Y - 10));
        UpdateLayout();
        return $"{_engine.Settings.HeadphoneProfile!.Headphones}: фильтр {(_engine.Chain.HeadphoneEq.Enabled ? "включён" : "ВЫКЛЮЧЕН")}";
    }

    private void DrawHeadphones()
    {
        var p = _engine.Settings.HeadphoneProfile;
        if (p is null) { HpCanvas.Children.Clear(); return; }
        DrawResponse(HpCanvas, 15, 10, _engine.Settings.HeadphoneEqActive && !_engine.Settings.DirectSource, f => HeadphoneEq.Shape(p, f));
    }

    private void UpdateRxtCard()
    {
        var m = _engine.Settings.RxtMode;
        RxtModeText.Text = RxtScene.Name(m) + (_engine.Chain.Rxt.Loaded ? "" : Loc.T("no_data_suffix"));
        RxtThumb.Source = RxtScene.Create(m);
    }

    private void RxtCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (!_engine.Chain.Rxt.Loaded) return;
        OpenRxt();
    }

    // ─── панель RXT ────────────────────────────────────────────────────────
    private readonly ScaleTransform _cardsScale = new(1, 1);
    private readonly TranslateTransform RxtPanelShift = new();

    private void OpenRxt(bool animate = true)
    {
        if (RxtPanel.Visibility == Visibility.Visible) return;
        CardsScroll.RenderTransform = _cardsScale;
        RxtPanel.RenderTransform = RxtPanelShift;
        RxtDim.Visibility = RxtPanel.Visibility = Visibility.Visible;
        RxtPanel.Finished -= OnRxtFinished;
        RxtPanel.Finished += OnRxtFinished;
        RxtPanel.Begin(_engine);
        double h = Math.Max(200, ActualHeight);
        if (!animate)
        {
            RxtDim.Opacity = 1; RxtPanel.Opacity = 1; RxtPanelShift.Y = 0;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(340);
        RxtDim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        RxtPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
        RxtPanelShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(h * 0.12, 0, d) { EasingFunction = ease });
        _cardsScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.94, d) { EasingFunction = ease });
        _cardsScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.94, d) { EasingFunction = ease });
    }

    private void OnRxtFinished(bool accepted)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var d = TimeSpan.FromMilliseconds(220);
        var fade = new DoubleAnimation(0, d);
        fade.Completed += (_, _) =>
        {
            RxtDim.Visibility = RxtPanel.Visibility = Visibility.Collapsed;
            CardsScroll.Focus();
        };
        RxtDim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, d));
        RxtPanel.BeginAnimation(OpacityProperty, fade);
        RxtPanelShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(Math.Max(200, ActualHeight) * 0.10, d) { EasingFunction = ease });
        var back = new CubicEase { EasingMode = EasingMode.EaseOut };
        _cardsScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(300)) { EasingFunction = back });
        _cardsScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(300)) { EasingFunction = back });
        UpdateRxtCard();
        Apply();
    }

    /// <summary>Автотест: открыть панель RXT на странице <paramref name="page"/> без анимации и без звука.</summary>
    public void ShowRxtForTest(int page)
    {
        UpdateLayout();
        OpenRxt(animate: false);
        RxtPanel.ShowPageForTest(page);
        UpdateLayout();
    }

    private void Load()
    {
        var s = _engine.Settings;
        PresetBox.SelectedIndex = (int)s.EqPreset;
        BassSlider.Value = s.DeepBassLevel;
        HfxBox.IsChecked = s.HfxEnabled;
        HfxAmount.Value = s.HfxLevelDb;
        HfxAmountLabel.Text = Loc.F("db", (s.HfxLevelDb > 0 ? "+" : "") + s.HfxLevelDb.ToString("0"));
        VinylBox.IsChecked = s.VinylEnabled;
        VinylTypeBox.SelectedIndex = (int)s.VinylType - 1;
        VinylAmount.Value = s.VinylAmount;
        VinylAmountLabel.Text = s.VinylAmount + " %";
        VinylClicks.Value = s.VinylClicks;
        TapeBox.IsChecked = s.TapeEnabled;
        TapeWear.Value = s.TapeWear;
        TapeWow.IsChecked = s.TapeWow;
        TapeHiss.IsChecked = s.TapeHiss;
        TapeDropouts.IsChecked = s.TapeDropouts;
        TapeByCassette.IsChecked = s.TapeByCassette;
        TapeRomantik.IsChecked = s.TapeRomantik;
        TapeSideB.IsChecked = s.TapeSideB;
        WearBox.IsChecked = s.TrackWear;
        ShowWear();
        TubeBox.IsChecked = s.TubeEnabled;
        TubeHeat.Value = s.TubeHeat;
        ShowAnalogLabels();
        DcBox.IsChecked = s.BassPhaseEnabled;
        DcTypeBox.SelectedIndex = (int)s.BassPhaseType;
        UpdateHeadphones();
        UpdateRxtCard();
        NormalizerBox.IsChecked = s.NormalizerEnabled;
        DirectBox.IsChecked = s.DirectSource;

        for (int i = 0; i < 10; i++)
        {
            _bands[i].Value = s.EqGains.Length > i ? s.EqGains[i] : 0;
            _values[i].Text = s.EqGains.Length > i ? s.EqGains[i].ToString(CultureInfo.InvariantCulture) : "0";
        }

        var hfx = _engine.Chain.Hfx;
        HfxInfo.Text = hfx.Model is null
            ? Loc.T("hfx_nomodel")
            : Loc.F("hfx_model", hfx.Model.StandardModels.Count, hfx.Model.HighResModel is null ? 0 : 1, hfx.PredictedBands);

        BassLabel.Text = Loc.F("db", s.DeepBassLevel);
    }

    private void ApplyBand(int index, int gain)
    {
        var s = _engine.Settings;
        s.EqGains[index] = gain;
        s.EqualizerEnabled = true;
        s.EqPreset = EqPreset.Custom1;
        PresetBox.SelectedIndex = (int)EqPreset.Custom1;
        _values[index].Text = (gain > 0 ? "+" : "") + gain;
        Apply();
    }

    private void Apply()
    {
        _engine.ApplySettings();
        DrawCurve();
        DrawHeadphones();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var preset = (EqPreset)Math.Max(0, PresetBox.SelectedIndex);
        var s = _engine.Settings;
        s.EqPreset = preset;
        s.EqualizerEnabled = preset != EqPreset.Off;

        var curve = EqPresets.Curve(preset);
        _loading = true;
        for (int i = 0; i < 10; i++)
        {
            // Off — ровная линия: все полосы возвращаются в 0; Custom — свои сохранённые значения
            int gain = preset == EqPreset.Off ? 0
                     : curve is null ? s.EqGains[i] : Math.Clamp(curve[i], -20, 20);
            s.EqGains[i] = gain;
            _bands[i].Value = gain;
            _values[i].Text = (gain > 0 ? "+" : "") + gain;
        }
        _loading = false;
        Apply();
    }

    private void Bass_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _engine is null) return;
        int level = (int)Math.Round(e.NewValue);
        _engine.Settings.DeepBassLevel = level;
        if (BassLabel is not null) BassLabel.Text = Loc.F("db", level);
        Apply();
    }

    private void Hfx_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.HfxEnabled = HfxBox.IsChecked == true;
        Apply();
    }

    private void HfxAmount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _engine is null) return;
        _engine.Settings.HfxLevelDb = (float)e.NewValue;
        if (HfxAmountLabel is not null)
            HfxAmountLabel.Text = Loc.F("db", (e.NewValue > 0 ? "+" : "") + e.NewValue.ToString("0"));
        Apply();
    }

    private void Vinyl_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.VinylEnabled = VinylBox.IsChecked == true;
        Apply();
    }

    private void VinylAmount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VinylAmountLabel is not null) VinylAmountLabel.Text = e.NewValue.ToString("0") + " %";
        if (_loading || _engine is null) return;
        _engine.Settings.VinylAmount = (int)Math.Round(e.NewValue);
        Apply();
    }

    // ─── треск, плёнка и лампа: одна пара обработчиков на все элементы ─────────
    private void Analog_Slider(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _engine is null) return;      // ползунки шлют событие ещё при создании окна
        ShowAnalogLabels();
        ApplyAnalog();
    }

    /// <summary>Автотест: прокрутить к карточкам «Плёнка» и «Ламповый усилитель» (для снимка).</summary>
    public void ShowAnalogForTest()
    {
        UpdateLayout();
        WearBox.BringIntoView(new Rect(0, -330, 10, 640));
        UpdateLayout();
    }

    private void Analog_Click(object sender, RoutedEventArgs e)
    {
        if (!_loading) ApplyAnalog();
    }

    /// <summary>«Прослушано раз: 12 · износ: 26 %» — про трек, который играет.</summary>
    private void ShowWear()
    {
        int plays = _engine.Wear.Plays;
        string text = Loc.F("track_wear_state", plays, Math.Round(TapeEmulator.Worn(plays) * 100));
        if (WearState.Text != text) WearState.Text = text;
        // дефекты плёнки от экспериментов есть и без счёта прослушиваний
        var wear = _engine.Wear;
        var parts = new System.Collections.Generic.List<string>();
        if (wear.TornAt is { } torn) parts.Add(Loc.F("track_torn", TimeSpan.FromSeconds(torn).ToString(torn >= 3600 ? @"h\:mm\:ss" : @"m\:ss")));
        if (wear.ScarCount > 0) parts.Add(Loc.F("track_scars", wear.ScarCount));
        if (wear.SpliceCount > 0) parts.Add(Loc.F("track_splices", wear.SpliceCount));
        string text2 = string.Join(" · ", parts);
        if (ScarState.Text != text2) ScarState.Text = text2;
        ScarState.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SpliceButton.Visibility = wear.TornAt is null ? Visibility.Collapsed : Visibility.Visible;
        AssembleButton.Visibility = wear.Apart ? Visibility.Visible : Visibility.Collapsed;
        RenewButton.IsEnabled = _engine.Settings.TrackWear || parts.Count > 0 || wear.Apart;
    }

    private void Assemble_Click(object sender, RoutedEventArgs e)
    {
        _engine.Wear.SetApart(false);
        ShowWear();
    }

    private void Splice_Click(object sender, RoutedEventArgs e)
    {
        _engine.Wear.Splice();
        ShowWear();
    }

    private void WearRenew_Click(object sender, RoutedEventArgs e)
    {
        _engine.Wear.Renew();
        Apply();
        ShowWear();
    }

    private void ShowAnalogLabels()
    {
        VinylClicksLabel.Text = VinylClicks.Value.ToString("0") + " %";
        TapeWearLabel.Text = TapeWear.Value.ToString("0") + " %";
        TubeHeatLabel.Text = TubeHeat.Value.ToString("0") + " %";
    }

    private void ApplyAnalog()
    {
        var s = _engine.Settings;
        s.VinylClicks = (int)Math.Round(VinylClicks.Value);
        s.TapeEnabled = TapeBox.IsChecked == true;
        s.TapeWear = (int)Math.Round(TapeWear.Value);
        s.TapeWow = TapeWow.IsChecked == true;
        s.TapeHiss = TapeHiss.IsChecked == true;
        s.TapeDropouts = TapeDropouts.IsChecked == true;
        s.TapeByCassette = TapeByCassette.IsChecked == true;
        s.TapeRomantik = TapeRomantik.IsChecked == true;
        s.TapeSideB = TapeSideB.IsChecked == true;
        s.TrackWear = WearBox.IsChecked == true;
        s.TubeEnabled = TubeBox.IsChecked == true;
        s.TubeHeat = (int)Math.Round(TubeHeat.Value);
        Apply();
        ShowWear();
    }

    private void VinylType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.VinylType = (VinylType)(Math.Max(0, VinylTypeBox.SelectedIndex) + 1);
        Apply();
    }

    private void Dc_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.BassPhaseEnabled = DcBox.IsChecked == true;
        Apply();
    }

    /// <summary>Автотест: прокрутить к коррекции наушников (для снимка экрана).</summary>
    public void ScrollToEndForTest()
    {
        UpdateLayout();
        CardsScroll.ScrollToEnd();
        UpdateLayout();
    }

    /// <summary>АЧХ коррекции: сетка 0 / ±<paramref name="grid"/> дБ, высота ±<paramref name="range"/> дБ.</summary>
    private static void DrawResponse(Canvas canvas, double range, int grid, bool on, Func<double[], double[]>? response)
    {
        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        if (w < 10 || h < 10) return;
        canvas.Children.Clear();
        var faint = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        var zero = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255));
        var gold = Color.FromRgb(192, 165, 101);
        var ink = on ? gold : Color.FromRgb(128, 128, 128);
        double Y(double db) => h / 2 - db / (2 * range) * (h - 6);

        foreach (int db in new[] { grid, 0, -grid })
        {
            double y = Math.Round(Y(db)) + 0.5;
            canvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = 0, X2 = w, Y1 = y, Y2 = y, Stroke = db == 0 ? zero : faint, StrokeThickness = 1,
                StrokeDashArray = db == 0 ? null : new DoubleCollection { 3, 4 }
            });
        }
        foreach (double f in new[] { 100.0, 1000, 10000 })
        {
            double x = Math.Round(w * Math.Log(f / 20) / Math.Log(1000)) + 0.5;
            canvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = faint, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 }
            });
        }
        if (response is null) return;

        var fig = new PathFigure();
        var fill = new PathFigure { StartPoint = new Point(0, h / 2), IsClosed = true };
        int steps = (int)Math.Max(60, w / 2);
        var values = response(Enumerable.Range(0, steps + 1).Select(i => 20 * Math.Pow(1000, (double)i / steps)).ToArray());
        for (int i = 0; i <= steps; i++)
        {
            double x = w * i / steps;
            var p = new Point(x, Math.Clamp(Y(values[i]), 1, h - 1));
            if (i == 0) fig.StartPoint = p; else fig.Segments.Add(new LineSegment(p, true));
            fill.Segments.Add(new LineSegment(p, false));
        }
        fill.Segments.Add(new LineSegment(new Point(w, h / 2), false));
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new PathGeometry(new[] { fill }),
            Fill = new SolidColorBrush(Color.FromArgb((byte)(on ? 46 : 20), ink.R, ink.G, ink.B))
        });
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new PathGeometry(new[] { fig }),
            Stroke = new SolidColorBrush(Color.FromArgb((byte)(on ? 255 : 140), ink.R, ink.G, ink.B)),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        });
    }

    private void DcType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.BassPhaseType = (BassPhaseType)Math.Max(0, DcTypeBox.SelectedIndex);
        Apply();
    }

    private void Normalizer_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.NormalizerEnabled = NormalizerBox.IsChecked == true;
        Apply();
    }

    private void Direct_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _engine.Settings.DirectSource = DirectBox.IsChecked == true;
        Apply();
    }

    /// <summary>
    /// Кривая эквалайзера: сетка 0 / ±10 / ±20 дБ, плавная линия через точки полос
    /// (Catmull-Rom → Безье) и мягкая золотая заливка до нулевой линии.
    /// </summary>
    private void DrawCurve()
    {
        double w = EqCanvas.ActualWidth, h = EqCanvas.ActualHeight;
        if (w < 10 || h < 10) return;

        EqCanvas.Children.Clear();
        var faint = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        var zero = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255));
        var gold = Color.FromRgb(192, 165, 101);

        foreach (int db in new[] { 20, 10, 0, -10, -20 })
        {
            double y = Math.Round(h / 2 - db / 40.0 * (h - 8)) + 0.5;
            EqCanvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = 0, X2 = w, Y1 = y, Y2 = y,
                Stroke = db == 0 ? zero : faint,
                StrokeThickness = 1,
                StrokeDashArray = db == 0 ? null : new DoubleCollection { 3, 4 }
            });
        }

        var points = new List<Point>();
        for (int i = 0; i < 10; i++)
        {
            int gain = _engine.Settings.EqGains.Length > i ? _engine.Settings.EqGains[i] : 0;
            double x = w * (i + 0.5) / 10.0;
            double y = h / 2 - gain / 40.0 * (h - 8);
            points.Add(new Point(x, y));
        }

        // плавная линия
        var line = new PathFigure { StartPoint = points[0] };
        for (int i = 0; i < points.Count - 1; i++)
        {
            Point p0 = points[Math.Max(0, i - 1)], p1 = points[i], p2 = points[i + 1], p3 = points[Math.Min(points.Count - 1, i + 2)];
            var c1 = new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
            var c2 = new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
            line.Segments.Add(new BezierSegment(c1, c2, p2, true));
        }

        // заливка: та же линия, замкнутая по нулевой линии
        var fill = line.Clone();
        fill.Segments.Add(new LineSegment(new Point(points[^1].X, h / 2), false));
        fill.Segments.Add(new LineSegment(new Point(points[0].X, h / 2), false));
        fill.IsClosed = true;
        EqCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new PathGeometry(new[] { fill }),
            Fill = new LinearGradientBrush(Color.FromArgb(90, gold.R, gold.G, gold.B), Color.FromArgb(10, gold.R, gold.G, gold.B), 90)
        });
        EqCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new PathGeometry(new[] { line }),
            Stroke = new SolidColorBrush(gold),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        });

        foreach (var p in points)
        {
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 8, Height = 8, Fill = Brushes.Black, Stroke = new SolidColorBrush(gold), StrokeThickness = 2
            };
            Canvas.SetLeft(dot, p.X - 4);
            Canvas.SetTop(dot, p.Y - 4);
            EqCanvas.Children.Add(dot);
        }
    }
}
