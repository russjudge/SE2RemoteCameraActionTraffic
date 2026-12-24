using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>Small building blocks the panels share. UI thread only.</summary>
internal static class Ui
{
    public static TextBlock Text(string text, double size, FontWeight weight = FontWeight.Normal, bool wrap = false) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
    };

    public static TextBlock Section(string title)
    {
        var t = Text(title.ToUpperInvariant(), 13, FontWeight.Bold);
        t.Margin = new Thickness(0, 10, 0, 0);
        return t;
    }

    public static StackPanel Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.AddRange(controls);
        return row;
    }

    public static Button Button(Feature feature, string label, Action onClick, double minWidth = 120)
    {
        var b = new Button { Content = Text(label, 15, FontWeight.SemiBold), Padding = new Thickness(16, 7), MinWidth = minWidth };
        b.Click += (_, _) => feature.Run(onClick);
        return b;
    }

    public static void Label(Button b, string text)
    {
        if (b.Content is TextBlock t && t.Text != text)
            t.Text = text;
    }

    public static void Set(TextBlock t, string text)
    {
        if (t.Text != text)
            t.Text = text;
        t.IsVisible = text.Length > 0;
    }
}
