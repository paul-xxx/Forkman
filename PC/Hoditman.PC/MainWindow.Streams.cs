using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Hoditman.Core.Streams;

namespace Hoditman.PC;

/// <summary>Вкладка «Потоки» и то, чем эфир отличается от файла на экране.</summary>
public partial class MainWindow
{
    private List<RadioStation> _streams = new();
    private bool InStreams => _tab == LibTab.Streams && _drill is null;

    /// <summary>Есть что играть: файл на диске или ссылка.</summary>
    private static bool Playable(string path) => RadioLink.Is(path) || File.Exists(path);

    private LibraryTrack StreamTrack(string url)
    {
        if (_byPath.TryGetValue(url, out var known)) return known;
        var track = _byPath[url] = new LibraryTrack { Path = url };
        Fill(track, _streams.Find(s => s.Url == url));
        return track;
    }

    private static void Fill(LibraryTrack track, RadioStation? station)
    {
        track.StreamLine = station?.Line ?? "";
        track.SetTags(station is { Name.Length: > 0 } ? station.Name : RadioLink.HostOf(track.Path), "", "", 0);
    }

    private void AddStream_Click(object sender, RoutedEventArgs e) => EditStream(null);

    /// <summary>Новая ссылка или новое имя станции. Подключения здесь нет: оно только при прослушивании.</summary>
    private void EditStream(RadioStation? station)
    {
        var ask = new AskWindow(this, Loc.T(station is null ? "stream_add" : "stream_rename"), null, Loc.T("stream_save"));
        var link = station is null ? ask.Field(Loc.T("stream_link"), "") : null;
        var name = ask.Field(Loc.T("stream_name"), station?.Name ?? "");
        ask.Check = () => link is null || RadioLink.Clean(link.Text) is not null ? null : Loc.T("stream_bad_link");
        if (ask.ShowDialog() != true) return;
        if (station is null)
        {
            string url = RadioLink.Clean(link!.Text)!;
            station = _streams.Find(s => s.Url == url);
            if (station is null) _streams.Add(station = new RadioStation { Url = url });
        }
        string typed = name.Text.Trim();
        station.Named = typed.Length > 0;
        if (typed.Length > 0) station.Name = typed;
        Fill(StreamTrack(station.Url), station);
        SaveSession();
        ShowLibraryView(animate: false);
    }

    private void StreamMenu(ListBoxItem container, LibraryTrack track)
    {
        if (_streams.Find(s => s.Url == track.Path) is not { } station) return;
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = Loc.T("stream_rename") };
        rename.Click += (_, _) => EditStream(station);
        var delete = new MenuItem { Header = Loc.T("stream_delete") };
        delete.Click += (_, _) => { _streams.Remove(station); SaveSession(); ShowLibraryView(animate: false); };
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        menu.PlacementTarget = container;
        menu.IsOpen = true;
    }

    /// <summary>Первый поток: только здесь спрашиваем про сеть, при запуске и для своих файлов она не нужна.</summary>
    private bool MayPlay(string path)
    {
        if (!RadioLink.Is(path) || Settings.Network) return true;
        if (new AskWindow(this, Loc.T("net_title"), Loc.T("net_text"), Loc.T("net_allow")).ShowDialog() != true) return false;
        Settings.Network = true;
        SaveSession();
        return true;
    }

    /// <summary>Сменилась песня или связь: имя станции, исполнитель, строка формата.</summary>
    private void OnRadio()
    {
        if (!_loading) OnRadioShown();
    }

    private void OnRadioShown()
    {
        if (_engine.Radio is not { } radio || _currentTrack is not { } track || track.Path != radio.Url) return;
        if (_streams.Find(s => s.Url == radio.Url) is { } station
            && ((!station.Named && radio.Name.Length > 0 && radio.Name != station.Name) || (radio.Codec.Length > 0 && radio.Codec != station.Codec) || (radio.Kbps > 0 && radio.Kbps != station.Kbps)))
        {
            if (!station.Named && radio.Name.Length > 0) station.Name = radio.Name;
            if (radio.Codec.Length > 0) station.Codec = radio.Codec;
            if (radio.Kbps > 0) station.Kbps = radio.Kbps;
            Fill(track, station);
            SaveSession();
        }
        var (artist, title) = RadioLink.Split(radio.Song);
        TrackTitle.Text = title.Length > 0 ? title : track.Title;
        TrackArtist.Text = radio.State switch
        {
            LiveState.Connecting => Loc.T("stream_connecting"),
            LiveState.Failed => Loc.T("stream_failed"),
            _ => title.Length == 0 ? "" : artist.Length > 0 ? artist : track.Title
        };
        AlbumLine.Text = artist.Length > 0 ? track.Title : "";
        FormatLine.Text = new TrackFormat { CodecName = radio.Codec, BitRate = radio.Kbps * 1000 }.Label;
        Cassette.TitleText = TrackTitle.Text;
        Cassette.ArtistText = TrackArtist.Text;
        UpdateMiniPlayer();
    }

    // ─── две клавиши сразу: ⏭ мышью и пробел ───────────────────────────────
    private bool _fast;
    private long _fastEnded;

    private bool NextPressed => Mouse.LeftButton == MouseButtonState.Pressed && Mouse.Captured is ButtonBase { IsPressed: true } key && (key == NextButton || key == _sideControls.NextKey);

    private void SetFast(bool on)
    {
        if (_fast == on) return;
        _fast = on;
        _engine.Fast = on;
        if (!on) _fastEnded = Environment.TickCount64;
    }

    /// <summary>⏭ отпустили после ускорения: это не переключение трека.</summary>
    private bool FastJustEnded => _fast || Environment.TickCount64 - _fastEnded < 250;

    // ─── винты ─────────────────────────────────────────────────────────────
    private Point _screwDown;
    private int _screwTime;

    private void InitScrews()
    {
        // до всех остальных: управление поверх кассеты винтам не мешает
        PlayerLayer.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) => (_screwDown, _screwTime) = (e.GetPosition(this), e.Timestamp)), true);
        PlayerLayer.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if ((e.GetPosition(this) - _screwDown).Length > 6 || e.Timestamp - _screwTime > 400) return;
            if (!_playerOpen || _queueOpen || !_cassetteScreen || _lyricsShown || !Cassette.IsVisible || Cassette.Apart || _engine.Radio is not null || !_engine.HasTrack) return;
            if (Cassette.Unscrew(e.GetPosition(Cassette)) != true) return;
            _engine.Wear.SetApart(true);
            _engine.Pause();
            SetPlayGlyphs(false);
            Cassette.SetPlayState(Hoditman.Core.Cassette.PlayState.Paused);
            CheckTorn();
        }), true);
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Space) SetFast(false); };
        PreviewMouseLeftButtonUp += (_, _) => SetFast(false);
        Deactivated += (_, _) => SetFast(false);
    }
}
