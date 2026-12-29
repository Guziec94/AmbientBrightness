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

    internal static readonly double[] IntervalSteps =
    {
        0, 1, 1.5, 2, 3, 4, 5, 6, 8, 10,
        15, 20, 30, 45, 60,
        90, 120, 150, 180, 240, 300,
    };

    internal static int FindNearestIntervalIndex(double seconds)
    {
        int best = 0;
        double bestDiff = Math.Abs(IntervalSteps[0] - seconds);
        for (int i = 1; i < IntervalSteps.Length; i++)
        {
            double diff = Math.Abs(IntervalSteps[i] - seconds);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = i;
            }
        }
        return best;
    }

    internal static string FormatInterval(double seconds)
    {
        if (seconds < 60.0)
            return $"{seconds:0.#} s";
        int mins = (int)(seconds / 60);
        int rem = (int)Math.Round(seconds - mins * 60);
        return rem == 0 ? $"{mins} min" : $"{mins} min {rem} s";
    }
}
