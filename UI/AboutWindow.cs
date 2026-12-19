using System.Diagnostics;
using AmbientBrightness.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AmbientBrightness.UI;

public sealed class AboutWindow : Window
{
    public AboutWindow(WindowIcon? icon)
    {
        Title = Strings.About_Title;
        Icon = icon;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        string version = typeof(AboutWindow).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion?.Split('+')[0] ?? "0.1.0";

        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 10, Width = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{Strings.AppName} {version}",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
        });
        panel.Children.Add(new TextBlock
        {
            Text = Strings.About_Description,
            TextWrapping = TextWrapping.Wrap,
        });

        static HyperlinkButton MakeLink(string url)
        {
            var link = new HyperlinkButton
            {
                Content = url,
                NavigateUri = new Uri(url),
                Padding = new Thickness(0),
            };
            link.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch { /* brak domyślnej przeglądarki */ }
            };
            return link;
        }

        panel.Children.Add(new TextBlock
        {
            Text = Strings.About_MoreInfo,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        panel.Children.Add(MakeLink(Strings.GitHubUrl));
        panel.Children.Add(new TextBlock
        {
            Text = Strings.About_SupportText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        panel.Children.Add(MakeLink(Strings.PayPalUrl));

        var ok = new Button
        {
            Content = Strings.Common_Ok,
            MinWidth = 72,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true,
            Margin = new Thickness(0, 6, 0, 0),
        };
        ok.Click += (_, _) => Close();
        panel.Children.Add(ok);

        Content = panel;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
    }
}
