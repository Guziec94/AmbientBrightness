using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AmbientBrightness.UI;

internal static class UiHelpers
{
    public static Border MakeGroup(Control content) => new()
    {
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        BorderBrush = new SolidColorBrush(Color.FromArgb(48, 128, 128, 128)),
        Background = new SolidColorBrush(Color.FromArgb(14, 128, 128, 128)),
        Padding = new Thickness(12),
        Child = content,
    };

    public static void AddRow(Grid grid, int row, string label, Control input, double bottomMargin = 8, string? tooltip = null)
    {
        var lbl = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, bottomMargin),
        };
        if (tooltip is not null)
        {
            ToolTip.SetTip(lbl, tooltip);
            ToolTip.SetTip(input, tooltip);
        }
        Grid.SetRow(lbl, row);
        Grid.SetColumn(lbl, 0);
        grid.Children.Add(lbl);

        input.Margin = new Thickness(0, 0, 0, bottomMargin);
        Grid.SetRow(input, row);
        Grid.SetColumn(input, 1);
        grid.Children.Add(input);
    }
}
