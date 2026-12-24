using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Hoditman.Core.Library;

namespace Hoditman.PC;

/// <summary>
/// Текст песни на экране «Сейчас играет». Значок виден, только когда текст есть. Включённый
/// текст остаётся включённым: у следующего трека без текста покажется обложка, у трека с текстом — снова текст.
/// </summary>
public partial class MainWindow
{
    private readonly TranslateTransform _lyricsShift = new();
    private LyricsView _lyricsView = null!;
    private DispatcherTimer _lyricsTimer = null!;
    private Lyrics? _lyrics;
    private string? _lyricsPath;
    private bool _lyricsOn, _lyricsShown;
    private int _lyricsRun;

    private void InitLyrics()
    {
        _lyricsView = new LyricsView(TrackTitle, TrackArtist) { Visibility = Visibility.Collapsed, RenderTransform = _lyricsShift };
        _lyricsView.SeekRequested += seconds =>
        {
            if (_engine.Duration <= 0) return;
            _engine.Seek(seconds);
            UpdateTransport();
            _lyricsView.Update(seconds);
        };
        ArtArea.Children.Add(_lyricsView);
        // слова караоке меняются чаще, чем обновляется полоса перемотки
        _lyricsTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _lyricsTimer.Tick += (_, _) => { if (_playerOpen && !_loading) _lyricsView.Update(_engine.PositionSeconds); };
    }

    private async void LoadLyrics(string path)
    {
        if (path == _lyricsPath) return;
        _lyricsPath = path;
        int run = ++_lyricsRun;
        var lyrics = await Task.Run(() => ReadLyrics(path));
        if (run != _lyricsRun) return;                 // уже выбрали другой трек
        _lyrics = lyrics;
        _lyricsView.Show(lyrics);
        LyricsButton.Visibility = lyrics is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateLyricsScreen();
    }

    /// <summary>Текст из самого файла; рядом может лежать «песня.lrc» — караоке из него важнее обычного текста.</summary>
    internal static Lyrics? ReadLyrics(string path)
    {
        if (Hoditman.Core.Streams.RadioLink.Is(path)) return null;
        Lyrics? inside = null;
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) inside = LyricsReader.Read(file);
            if (inside is { Synced: true }) return inside;
            string near = Path.ChangeExtension(path, ".lrc");
            if (File.Exists(near) && new FileInfo(near).Length < 1 << 20
                && Lyrics.Parse(LyricsReader.Decode(File.ReadAllBytes(near))) is { } lrc && (lrc.Synced || inside is null)) return lrc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return inside;
    }

    private void Lyrics_Click(object sender, RoutedEventArgs e) => ShowLyrics(!_lyricsOn);

    private void ShowLyrics(bool on)
    {
        _lyricsOn = on;
        UpdateLyricsScreen();
    }

    /// <summary>Текст проявляется на месте обложки или кассеты; фон — размытая обложка.</summary>
    private void UpdateLyricsScreen()
    {
        bool show = _lyricsOn && _lyrics is not null;
        LyricsIcon.Stroke = show ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255));
        _lyricsTimer.IsEnabled = show && _lyrics!.Synced;
        if (show)
        {
            _lyricsView.Visibility = Visibility.Visible;
            _lyricsView.Update(_engine.PositionSeconds, animate: false);
        }
        if (show == _lyricsShown) return;
        _lyricsShown = show;
        UpdateFullCassette();

        FrameworkElement host = _cassetteScreen ? CassetteHost : ArtGroup;
        var d = TimeSpan.FromMilliseconds(260);
        Backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(show || !_cassetteScreen ? 1 : 0, TimeSpan.FromMilliseconds(420)));
        if (!show) host.Visibility = Visibility.Visible;
        var hide = new DoubleAnimation(show ? 0 : 1, d);
        hide.Completed += (_, _) => { if (_lyricsShown) ArtGroup.Visibility = CassetteHost.Visibility = Visibility.Hidden; };
        host.BeginAnimation(OpacityProperty, hide);
        var appear = new DoubleAnimation(show ? 1 : 0, d);
        appear.Completed += (_, _) => { if (!_lyricsShown) _lyricsView.Visibility = Visibility.Collapsed; };
        _lyricsView.BeginAnimation(OpacityProperty, appear);
        if (show)
            _lyricsShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Автотест текста: треки — с караоке, с обычным текстом и без текста, по порядку. Без звука.</summary>
    internal async Task<int> LyricsTestAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new StringBuilder();
        bool failed = false;
        void Check(bool ok, string what) { failed |= !ok; log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what); }
        async Task Open(int index)
        {
            Library.SelectedIndex = index;
            await LoadSelectedAsync(play: false);
            await Until(() => _lyricsPath == _items[index].Path && !_loading);
            await Until(() => Math.Abs(SideShift.X) < 0.5);
        }

        Check(await Until(() => _items.Count >= 3 && !_loading && _engine.Duration > 0, 20000), $"очередь: {_items.Count} треков");
        ShowPlayer(true, animate: false);
        UpdateLayout();
        var kinds = _items.Select(i => ReadLyrics(i.Path)).Select(l => l is null ? "нет" : l.Synced ? "караоке" : "обычный").ToArray();
        for (int i = 0; i < kinds.Length; i++)
            Check(Path.GetFileName(_items[i].Path).StartsWith(kinds[i], StringComparison.Ordinal), $"{Path.GetFileName(_items[i].Path)}: {kinds[i]}");
        int karaoke = Array.IndexOf(kinds, "караоке"), plain = Array.IndexOf(kinds, "обычный"), none = Array.IndexOf(kinds, "нет");

        await Open(none);
        Check(await Until(() => LyricsButton.Visibility == Visibility.Collapsed) && !_lyricsShown, "нет текста — нет значка");
        await Open(karaoke);
        Check(await Until(() => LyricsButton.Visibility == Visibility.Visible) && !_lyricsShown && ArtGroup.Visibility == Visibility.Visible, "есть текст — есть значок, обложка на месте");
        Lyrics_Click(this, new RoutedEventArgs());
        Check(await Until(() => _lyricsShown && _lyricsView.Opacity > 0.99 && ArtGroup.Visibility == Visibility.Hidden) && Backdrop.Opacity > 0.99, "нажали — текст поверх размытой обложки");

        // щелчок по строке перематывает, строка встаёт посередине и светится
        int target = _lyrics!.Lines.Count / 2;
        double start = _lyrics.Lines[target].Start;
        await Until(() => _lyricsView.ActiveLine >= 0 || _lyricsView.OffCenter < 3);
        _lyricsView.ClickLine(target);
        bool pulled = await Until(() => _lyricsView.Lag(target + 3) > _lyricsView.Lag(target) + 20, 600);
        Check(pulled, $"нижние строки подтягиваются: +3 строка отстаёт на {_lyricsView.Lag(target + 3) - _lyricsView.Lag(target):F0} px");
        Snapshot(Path.Combine(folder, "lyrics_pull.png"));
        Check(Math.Abs(_engine.PositionSeconds - start) < 0.25, $"щелчок по строке {target}: позиция {_engine.PositionSeconds:F2} с, строка на {start:F2} с");
        Check(await Until(() => _lyricsView.ActiveLine == target && _lyricsView.OffCenter < 3), $"строка подсвечена и посередине ({_lyricsView.OffCenter:F1} px)");
        Snapshot(Path.Combine(folder, "lyrics_karaoke.png"));
        var worded = _lyrics.Lines.Select((l, i) => (l, i)).FirstOrDefault(x => x.l.Words.Count > 1);
        if (worded.l is not null)
        {
            _engine.Seek(worded.l.Words[1].Start - 0.05);
            Check(await Until(() => _lyricsView.ActiveLine == worded.i && _lyricsView.SungLetters == worded.l.Words[1].Offset), "пословная подсветка");
            await Until(() => _lyricsView.OffCenter < 3);
            Snapshot(Path.Combine(folder, "lyrics_words.png"));
        }

        // листает слушатель — караоке не мешает, потом возвращается
        _engine.Seek(start + 0.05);
        await Until(() => _lyricsView.ActiveLine == target && _lyricsView.OffCenter < 3);
        _lyricsView.WheelForTest(0);
        await Task.Delay(600);
        Check(_lyricsView.ScrollOffset < 1, "листают рукой — текст не дёргается");
        Check(await Until(() => _lyricsView.OffCenter < 3, 7000), "перестали листать — вернулся к текущей строке");

        await Open(plain);
        Check(await Until(() => _lyricsShown && _lyrics is { Synced: false }) && _lyricsView.LineCount > 3, "следующий трек: обычный текст");
        _engine.Seek(5);
        await Task.Delay(300);
        double before = _engine.PositionSeconds;
        _lyricsView.ClickLine(2);
        await Task.Delay(150);
        Check(_lyricsView.ActiveLine == -1 && Math.Abs(_engine.PositionSeconds - before) < 0.2, "обычный текст: без подсветки, щелчок не перематывает");
        Snapshot(Path.Combine(folder, "lyrics_plain.png"));

        await Open(none);
        Check(await Until(() => !_lyricsShown && ArtGroup.Visibility == Visibility.Visible && ArtGroup.Opacity > 0.99 && _lyricsView.Visibility == Visibility.Collapsed), "трек без текста — снова обложка");
        await Open(karaoke);
        Check(await Until(() => _lyricsShown), "у следующего с текстом текст появился сам");

        // с кассетой: текст вместо неё, потом кассета возвращается
        ShowLyrics(false);
        await Until(() => ArtGroup.Opacity > 0.99 && _lyricsView.Visibility == Visibility.Collapsed);
        SetCassetteImmediate(true);
        ShowLyrics(true);
        Check(await Until(() => CassetteHost.Visibility == Visibility.Hidden && Backdrop.Opacity > 0.99), "на кассете: текст на размытой обложке");
        ShowLyrics(false);
        Check(await Until(() => CassetteHost.Visibility == Visibility.Visible && CassetteHost.Opacity > 0.99 && Backdrop.Opacity < 0.01), "закрыли текст — кассета на месте");
        File.WriteAllText(Path.Combine(folder, "lyrics.txt"), log.ToString());
        return failed ? 1 : 0;
    }
}
