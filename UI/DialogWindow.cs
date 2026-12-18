using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AmbientBrightness.UI;

internal static class DialogWindow
{
    public static Task ShowInfoAsync(Window? owner, string title, string message, WindowIcon? icon = null) =>
        ShowInternalAsync(owner, title, message, icon, yesNo: false);

    public static Task<bool> ConfirmAsync(Window? owner, string title, string message, WindowIcon? icon = null) =>
        ShowInternalAsync(owner, title, message, icon, yesNo: true);

    private static Task<bool> ShowInternalAsync(Window? owner, string title, string message, WindowIcon? icon, bool yesNo)
    {
        var tcs = new TaskCompletionSource<bool>();
        bool result = false;

        var win = new Window
        {
            Title = title,
            Icon = icon,
            CanResize = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            MinWidth = 320,
            MaxWidth = 440,
        };

        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 14 };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 400,
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };

        if (yesNo)
        {
            var yes = new Button { Content = Strings.Common_Yes, MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
            yes.Click += (_, _) => { result = true; win.Close(); };

            var no = new Button { Content = Strings.Common_No, MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
            no.Click += (_, _) => { result = false; win.Close(); };

            buttons.Children.Add(yes);
            buttons.Children.Add(no);
        }
        else
        {
            var ok = new Button { Content = Strings.Common_Ok, MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
            ok.Click += (_, _) => { result = true; win.Close(); };
            buttons.Children.Add(ok);
        }

        panel.Children.Add(buttons);
        win.Content = panel;

        win.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                result = false;
                win.Close();
                e.Handled = true;
            }
        };
        win.Closed += (_, _) => tcs.TrySetResult(result);

        if (owner is { IsVisible: true })
            _ = win.ShowDialog(owner);
        else
            win.Show();

        return tcs.Task;
    }
}
