using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Hoditman.PC;

/// <summary>Маленькое тёмное окно: вопрос или пара полей и две кнопки.</summary>
internal sealed class AskWindow : Window
{
    private readonly StackPanel _body = new();
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    /// <summary>null — всё хорошо, окно закроется; иначе текст ошибки.</summary>
    public Func<string?>? Check { get; set; }

    public AskWindow(Window owner, string title, string? text, string yes)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = Math.Min(400, Math.Max(280, owner.ActualWidth - 40));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        _body.Children.Add(new TextBlock { Text = title, FontSize = 17, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
        if (text is not null) _body.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        var fields = Fields;
        var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        keys.Children.Add(Key(Loc.T("cancel"), Close, new Thickness(0, 0, 10, 0)));
        keys.Children.Add(Key(yes, Accept, default));
        var all = new StackPanel();
        all.Children.Add(_body);
        all.Children.Add(fields);
        all.Children.Add(_error);
        all.Children.Add(keys);
        Content = new Border { Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(22, 18, 22, 18), Child = all };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Enter) { Accept(); e.Handled = true; }
        };
    }

    private StackPanel Fields { get; } = new();

    private static Button Key(string text, Action click, Thickness margin)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource("CardButton"), Margin = margin };
        b.Click += (_, _) => click();
        return b;
    }

    public TextBox Field(string caption, string text)
    {
        Fields.Children.Add(new TextBlock { Text = caption, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0x90, 255, 255, 255)), Margin = new Thickness(0, 12, 0, 4) });
        var box = new TextBox { Text = text, FontSize = 14, Foreground = Brushes.White, CaretBrush = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255)), BorderThickness = new Thickness(0), Padding = new Thickness(8, 7, 8, 7) };
        if (Fields.Children.Count == 2) Loaded += (_, _) => box.Focus();
        Fields.Children.Add(box);
        return box;
    }

    private void Accept()
    {
        if (Check?.Invoke() is { } wrong) { _error.Text = wrong; _error.Visibility = Visibility.Visible; return; }
        DialogResult = true;
    }
}
