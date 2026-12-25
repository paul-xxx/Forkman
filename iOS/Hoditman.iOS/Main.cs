using System;
using AVFoundation;
using Foundation;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch;

public static class Program
{
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Files.Log("crash: " + e.ExceptionObject);
        UIApplication.Main(args, null, typeof(AppDelegate));
    }
}

[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        Player.I.Start();
        return true;
    }

    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session, UISceneConnectionOptions options)
        => new("Default", session.Role);
}

[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene windowScene) return;
        Window = new UIWindow(windowScene) { OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark };
        Rebuild();
        Window.MakeKeyAndVisible();
#if DEBUG
        Tour.StartIfAsked(Window);
#endif
    }

    /// <summary>Собрать экраны заново: после смены языка или цвета.</summary>
    public void Rebuild()
    {
        Ui.Skin.SetAccent(Player.I.Settings.Accent);
        Window!.TintColor = Ui.Skin.Accent;
        var root = new Ui.RootController();
        Window.RootViewController = root;
        if (!Ui.ThemesController.Reopen) return;
        Ui.ThemesController.Reopen = false;
        root.PresentViewController(new Ui.ThemesController(1), false, null);
    }

    [Export("sceneDidBecomeActive:")]
    public void DidBecomeActive(UIScene scene) => Player.I.SetActive(true);

    [Export("sceneWillResignActive:")]
    public void WillResignActive(UIScene scene) => Player.I.SetActive(false);

    /// <summary>Вернулись из «Файлов»: там могли положить новую музыку.</summary>
    [Export("sceneWillEnterForeground:")]
    public void WillEnterForeground(UIScene scene) => _ = Player.I.ScanAsync();
}
