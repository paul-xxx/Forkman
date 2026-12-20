using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Hoditman.PC;

public partial class MainWindow
{
    /// <summary>Ждёт условие (а не «на глазок» время); false — не дождались.</summary>
    private static async Task<bool> Until(Func<bool> done, int ms = 5000)
    {
        for (int i = 0; i < ms / 15; i++)
        {
            if (done()) return true;
            await Task.Delay(15);
        }
        return done();
    }

    /// <summary>Автотест жестов: те же методы, что вызывает мышь. Звук выключен, сессия — своя (--mute --session).</summary>
    internal async Task<int> GestureTestAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new StringBuilder();
        bool failed = false;
        void Check(bool ok, string what) { failed |= !ok; log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what); }
        void Shot(string name) => Snapshot(Path.Combine(folder, name + ".png"));
        double X() => SideShift.X;

        // переезд настроек прежнего плеера: копируются один раз и чужого не затирают
        string before = Path.Combine(folder, "old"), after = Path.Combine(folder, "new");
        Directory.CreateDirectory(before);
        File.WriteAllText(Path.Combine(before, "wear.json"), "1");
        AdoptOldSettings(after, before);
        bool moved = File.Exists(Path.Combine(after, "wear.json"));
        File.WriteAllText(Path.Combine(before, "wear.json"), "2");
        AdoptOldSettings(after, before);
        Check(moved && File.ReadAllText(Path.Combine(after, "wear.json")) == "1" && File.Exists(Path.Combine(before, "wear.json")),
            "настройки прежнего плеера перенесены один раз, старые на месте");

        Check(await Until(() => _items.Count >= 3 && !_loading && _engine.Duration > 0, 20000), $"очередь: {_items.Count} треков");
        ShowPlayer(true, animate: false);
        UpdateLayout();
        Library.SelectedIndex = 1;
        await LoadSelectedAsync(play: false);
        Check(_currentIndex == 1, "открыт второй трек");
        await Until(() => Math.Abs(X()) < 0.5);

        // недотянул — вернулась
        double limit = Threshold;
        SideDrag(-limit * 0.7);
        double stretched = Math.Abs(X());
        Check(stretched > 8 && stretched < limit * 0.5 && !_armed, $"резинка: мышь {limit * 0.7:F0} px, обложка {stretched:F0} px");
        SideReleased(-limit * 0.7, -100);
        await Until(() => !SideShift.HasAnimatedProperties || Math.Abs(X()) < 0.2 && CoverFrame.Opacity > 0.99);
        Check(_currentIndex == 1 && Math.Abs(X()) < 3, "недотянул — трек тот же, обложка на месте");

        // дотянул — сорвалась и переключила
        SideDrag(-limit * 0.5);
        SideDrag(-limit * 1.4);
        Check(_armed && await Until(() => _loose >= 0.99), "на пороге сорвалась с резинки");
        Shot("1_armed");
        SideReleased(-limit * 1.4, 0);
        Check(await Until(() => _currentIndex == 2 && !_loading), "дотянул — следующий трек");
        Check(await Until(() => Math.Abs(X()) < 0.5 && CoverFrame.Opacity > 0.99), "новая обложка встала на место");

        // дотянул и вернул; рывок; край очереди
        SideDrag(limit * 1.3);
        SideDrag(limit * 0.3);
        SideReleased(limit * 0.3, 0);
        await Until(() => Math.Abs(X()) < 0.2);
        Check(_currentIndex == 2, "дотянул и вернул — трек тот же");
        SideDrag(60);
        SideReleased(60, 2000);
        Check(await Until(() => _currentIndex == 1 && !_loading), "резкий рывок назад — предыдущий трек");
        await Until(() => Math.Abs(X()) < 0.5);
        Library.SelectedIndex = _items.Count - 1;
        await LoadSelectedAsync(play: false);
        await Until(() => Math.Abs(X()) < 0.5 && CoverFrame.Opacity > 0.99);
        SideDrag(-limit * 2);
        Check(!_armed && Math.Abs(X()) < limit * 0.31, $"в конце очереди упирается ({Math.Abs(X()):F0} px)");
        SideReleased(-limit * 2, -3000);
        await Until(() => Math.Abs(X()) < 0.2);
        Check(_currentIndex == _items.Count - 1, "в конце очереди листать некуда");

        // вниз: обложка летит в мини-плеер
        _drag = Drag.Down;
        DownDrag(SlideHeight * 0.3);
        UpdateLayout();
        Check(_flying && CoverFrame.Visibility == Visibility.Hidden && _flyScale.ScaleX < 0.9, $"летит: масштаб {_flyScale.ScaleX:F2}");
        Shot("2_flight30");
        DownDrag(SlideHeight * 0.75);
        UpdateLayout();
        Shot("3_flight75");
        DownDrag(SlideHeight * 0.998);
        UpdateLayout();
        Rect fly = _fly.TransformToAncestor(Stage).TransformBounds(new Rect(_fly.RenderSize));
        Rect mini = MiniCover.TransformToAncestor(LibraryLayer).TransformBounds(new Rect(MiniCover.RenderSize));
        Check(Math.Abs(fly.X - mini.X) < 2 && Math.Abs(fly.Y - mini.Y) < 4 && Math.Abs(fly.Width - mini.Width) < 2,
            $"садится точно: {fly.X:F0},{fly.Y:F0} {fly.Width:F0} px → место {mini.X:F0},{mini.Y:F0} {mini.Width:F0} px");
        _drag = Drag.None;
        DownReleased(0);
        Check(await Until(() => PlayerLayer.Visibility == Visibility.Collapsed && !_flying), "свернулся, мини-обложка на месте");
        Check(MiniCover.Visibility == Visibility.Visible && CoverFrame.Visibility == Visibility.Visible && PlayerLayer.Opacity == 1, "после полёта всё видно");
        ShowPlayer(true);
        bool flew = await Until(() => _flying, 1000);
        Check(flew && await Until(() => !_flying && PlayerSlide.Y < 0.5), "открыли — обложка выросла обратно");

        // кассета: без обложки в полёте, на всё окно и обратно
        SetCassetteImmediate(true);
        Check(!_fullCassette, "узкое окно: кассета обычная");
        _drag = Drag.Down;
        DownDrag(SlideHeight * 0.3);
        Check(!_flying, "на кассете обложка не вылезает");
        _drag = Drag.None;
        ShowPlayer(true, animate: false);
        Width = 1280;
        Height = 760;
        Check(await Until(() => _fullCassette && Root.ActualWidth > 1200), "широкое окно: кассета на всё окно");
        UpdateLayout();
        await Until(() => _sideControls.Opacity > 0.99 && Math.Abs(CassetteTurn.Angle - 90) < 0.1);
        Check(TransportPanel.Visibility == Visibility.Collapsed && Cassette.RenderSize.Width > 690 * 0.95, $"кассета {Cassette.RenderSize.Height:F0}×{Cassette.RenderSize.Width:F0} px");
        Shot("4_cassette");
        SideDrag(limit * 1.5);
        await Until(() => _loose >= 0.99);
        SideReleased(limit * 1.5, 0);
        int want = _items.Count - 2;
        Check(await Until(() => _currentIndex == want && !_loading), "кассета листается свайпом");
        await Until(() => Math.Abs(X()) < 0.5 && CassetteHost.Opacity > 0.99);
        _sideControls.Toggle();
        await Until(() => TopBar.Opacity < 0.01);
        Shot("5_cassette_clean");
        _sideControls.Toggle();
        await Until(() => TopBar.Opacity > 0.99);
        Width = 470;
        Height = 880;
        Check(await Until(() => !_fullCassette && Root.ActualWidth < 500), "вернули узкое окно — кнопки внизу");
        UpdateLayout();
        await Until(() => Math.Abs(CassetteTurn.Angle) < 0.1);
        Check(TransportPanel.Visibility == Visibility.Visible && TopBar.Opacity > 0.99, "панель управления вернулась");
        Shot("6_back");

        // перетаскивание в очереди: первая строка едет на третье место
        ShowQueueForTest();
        UpdateLayout();
        var names = _items.ToList();
        var playing = _items[_currentIndex];
        bool lifted = _queueDrag.Lift(0, 20);
        _queueDrag.Follow(62 * 2 + 25);
        Check(await Until(() => Library.ItemContainerGenerator.ContainerFromIndex(1) is FrameworkElement { RenderTransform: TranslateTransform { Y: < -60 } }), "строка приподнята, соседи расступились");
        Shot("8_queue_drag");
        _queueDrag.Drop(keep: true);
        Check(lifted && await Until(() => !_queueDrag.Active && _items[2] == names[0]) && _items[0] == names[1] && _items[1] == names[2] && _items.Count == names.Count, "трек переехал на третье место");
        Check(_items[_currentIndex] == playing && Library.SelectedIndex == _currentIndex, "играющий трек остался играющим");
        _queueDrag.Lift(2, 62 * 2 + 20);
        _queueDrag.Follow(5);
        _queueDrag.Drop(keep: false);
        Check(await Until(() => !_queueDrag.Active) && _items[2] == names[0], "перетаскивание отменили — всё на месте");
        ShowQueue(false);

        // альбом: по номерам из тегов, свой порядок и возврат к номерам
        _library.Clear();
        _library.AddRange(_items);
        for (int i = 0; i < _items.Count; i++) _items[i].SetTags(_items[i].Title, "Кто-то", "Альбом", 1000 + _items.Count - i);
        RebuildGroups();
        ShowPlayer(false, animate: false);
        _drill = _albums.Single();
        RefreshLibraryView();
        UpdateLayout();
        var natural = _drill.Tracks.ToList();
        Check(natural.Select(t => t.Number).SequenceEqual(natural.Select(t => t.Number).OrderBy(n => n)) && natural[0].Subtitle.StartsWith("1 "), "альбом стоит по номерам из тегов");
        _albumDrag.Lift(natural.Count - 1, 62 * (natural.Count - 1) + 20);
        RebuildGroups();                     // фоновое сканирование закончилось, пока строку держат
        RefreshLibraryView();
        _albumDrag.Follow(10);
        _albumDrag.Drop(keep: true);
        Check(await Until(() => !_albumDrag.Active && _drill.Tracks[0] == natural[^1]) && OrderResetButton.Visibility == Visibility.Visible, "последний трек альбома перетащен в начало");
        RebuildGroups();
        Check(_drill.Tracks[0] == natural[^1], "свой порядок пережил пересборку библиотеки");
        Shot("9_album_order");
        OrderReset_Click(this, new RoutedEventArgs());
        Check(_drill.Tracks.SequenceEqual(natural) && OrderResetButton.Visibility == Visibility.Collapsed, "вернули порядок по номерам");

        OpenSoundWindow();
        _soundWindow?.SkipIntroForTest();
        _soundWindow?.ShowAnalogForTest();
        if (_soundWindow?.Content is FrameworkElement sound) SnapshotElement(sound, Path.Combine(folder, "7_sound.png"));

        File.WriteAllText(Path.Combine(folder, "gestures.txt"), log.ToString());
        return failed ? 1 : 0;
    }
}
