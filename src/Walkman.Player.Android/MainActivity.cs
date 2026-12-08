using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using Walkman.Player.Droid.Core;
using Walkman.Player.Droid.Ui;

namespace Walkman.Player.Droid;

/// <summary>Временная заглушка главного экрана — заменяется полным экраном плеера.</summary>
[Activity(Label = "WALKMAN", MainLauncher = true, Exported = true,
    Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden
                    | ConfigChanges.ScreenLayout | ConfigChanges.UiMode)]
public class MainActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var column = Skin.Column();
        column.SetBackgroundColor(new Android.Graphics.Color(Skin.Bg));
        column.SetPadding(Skin.Dp(20), Skin.Dp(40), Skin.Dp(20), Skin.Dp(20));
        column.AddView(Skin.Title("WALKMAN — проверка сборки"));
        var status = Skin.Label(PlayerHub.Instance.StatusLine, 14, Skin.Text2);
        column.AddView(status);
        SetContentView(column);
    }
}
