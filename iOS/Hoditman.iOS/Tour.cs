#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Droid;
using Hoditman.Touch.Ui;
using UIKit;

namespace Hoditman.Touch;

/// <summary>Обход экранов для симулятора: тишина вместо музыки, снимок каждого экрана, в журнале — где упало. В обычную сборку не входит.</summary>
public static class Tour
{
    private static readonly string Shots = Path.Combine(Files.Data, "shots");

    public static void StartIfAsked(UIWindow window)
    {
        if (Environment.GetEnvironmentVariable("HODITMAN_TOUR") is null) return;
        Directory.CreateDirectory(Shots);
        foreach (string name in new[] { "Side A", "Side B", "Long title of a song that does not fit" }) Silence(Path.Combine(Files.Music, "Tour", name + ".wav"));
        var p = Player.I;
        var root = (RootController)window.RootViewController!;
        void Cassette(CassetteKind kind) { p.Settings.PinnedCassette = CassetteChoice.FileName(kind); p.Apply(); }
        void Turn(UIInterfaceOrientationMask to) => window.WindowScene!.RequestGeometryUpdate(new UIWindowSceneGeometryPreferencesIOS(to), e => Files.Log("tour: turn: " + e.LocalizedDescription));
        void Page(UIViewController? page) { root.DismissViewController(false, null); if (page is not null) root.PresentViewController(page, false, null); }
        var steps = new List<(string Name, Action Go)>
        {
            ("library", () => _ = p.ScanAsync()),
            ("mini", () => p.PlayList(p.Library, 0)),
            ("player", root.Open),
            ("sony", () => root.TourCassette()),
            ("open_reels", () => Cassette(CassetteKind.EcpGreen)),
            ("lying", () => Turn(UIInterfaceOrientationMask.LandscapeRight)),
            ("apart", () => p.TakeApart()),
            ("upright", () => { p.Assemble(); Turn(UIInterfaceOrientationMask.Portrait); }),
            ("queue", () => Page(new QueueController())),
            ("sound", () => Page(new SoundController())),
            ("rxt", () => Page(new RxtController(() => { }))),
            ("settings", () => Page(new SettingsController())),
            ("themes", () => Page(new ThemesController())),
            ("accent", () => Page(new ThemesController(1))),
            ("end", () => Page(null))
        };
        int at = 0;
        NSTimer.CreateRepeatingScheduledTimer(2.5, timer =>
        {
            if (at > 0) Shoot(window, at, steps[at - 1].Name);
            if (at == steps.Count) { timer.Invalidate(); Files.Log($"tour: done, tracks {p.Library.Count}, position {p.Position:F1}, error {p.Engine.LastError ?? "none"}"); return; }
            Files.Log("tour: " + steps[at].Name);
            steps[at++].Go();
        });
    }

    private static void Shoot(UIWindow window, int number, string name)
    {
        var size = window.Bounds.Size;
        using var picture = new UIGraphicsImageRenderer(size).CreateImage(_ => window.DrawViewHierarchy(window.Bounds, true));
        picture.AsPNG()?.Save(Path.Combine(Shots, $"{number:00}_{name}.png"), true);
    }

    private static void Silence(string file)
    {
        if (File.Exists(file)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        const int rate = 44_100, bytes = rate * 4 * 90;
        using var w = new BinaryWriter(File.Create(file));
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes); w.Write(new byte[bytes]);
    }
}
#endif
