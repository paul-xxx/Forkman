using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Hoditman.Core.Cassette;

namespace Hoditman.PC;

/// <summary>Снимки для README одним запуском: --shots &lt;папка&gt; --mute --session &lt;файл&gt;.</summary>
public partial class MainWindow
{
    internal async Task ShotsAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        void Shot(string name, FrameworkElement? of = null) => SnapshotElement(of ?? (FrameworkElement)Content, Path.Combine(folder, name + ".png"));
        async Task Open(int index)
        {
            Library.SelectedIndex = index;
            await LoadSelectedAsync(play: false);
            await Until(() => !_loading && _engine.Duration > 0);
            await Task.Delay(700);
        }
        async Task Cassette(CassetteMaker maker, int track, string name)
        {
            CassetteChoice.Maker = maker;
            await Open(track);
            _engine.Seek(_engine.Duration * 0.35);
            UpdateCassette(_cassetteKind);
            await Task.Delay(900);                        // слои прозрачной кассеты собираются в фоне
            Shot(name);
        }

        await Until(() => _items.Count >= 8 && !_loading && _engine.Duration > 0, 20000);
        await Task.Delay(1500);                           // обложки и теги
        ShowPlayer(true, animate: false);
        await Open(0);
        _engine.Seek(61);
        await Task.Delay(500);
        Shot("playing");
        ShowLyrics(true);
        await Until(() => _lyricsShown && _lyricsView.Opacity > 0.99 && _lyricsView.OffCenter < 3);
        await Task.Delay(400);
        Shot("lyrics");
        ShowLyrics(false);
        await Task.Delay(500);
        ShowQueueForTest();
        await Task.Delay(300);
        Shot("queue");
        ShowQueue(false);
        await Task.Delay(500);
        ShowLibraryForTest(0);
        await Task.Delay(300);
        Shot("library");

        ShowPlayer(true, animate: false);
        SetCassetteImmediate(true);
        Width = 1200;
        Height = 712;
        await Until(() => _fullCassette && Root.ActualWidth > 1100);
        await Task.Delay(500);
        _sideControls.Toggle();                           // только кассета, без кнопок
        await Until(() => TopBar.Opacity < 0.01);
        await Cassette(CassetteMaker.Sony, 3, "cassette");
        await Cassette(CassetteMaker.Ecp, 1, "cassette_open");
        CassetteChoice.Maker = CassetteMaker.Sony;
        Width = 470;
        Height = 880;
        await Task.Delay(500);

        OpenSoundWindow();
        _soundWindow!.SkipIntroForTest();
        await Task.Delay(300);
        var sound = (FrameworkElement)_soundWindow.Content;
        Shot("equalizer", sound);
        _soundWindow.ShowAnalogForTest();
        await Task.Delay(300);
        Shot("tape", sound);
        await _soundWindow.ShowHeadphonesForTest("Sennheiser HD 650", false);
        await Task.Delay(700);
        Shot("headphones", sound);
        _soundWindow.ShowRxtForTest(2);
        await Task.Delay(300);
        Shot("rooms", sound);
        _soundWindow.Close();

        // окно не должно трогать реестр: показываем тестовую ветку
        _settingsWindow = new SettingsWindow(Settings, () => { }, new FileAssociation(@"Software\HoditmanPlayerAssocTest"));
        ShowOverPlayer(_settingsWindow);
        _settingsWindow.SkipIntroForTest();
        _settingsWindow.ShowThemesForTest(CassetteMaker.Ecp, 2);
        await Task.Delay(1800);
        Shot("themes", (FrameworkElement)_settingsWindow.Content);
    }
}
