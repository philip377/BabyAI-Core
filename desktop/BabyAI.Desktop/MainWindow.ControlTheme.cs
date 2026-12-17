using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private static LinearGradientBrush ControlGradient(uint start, uint end) => new()
    {
        StartPoint = new Point(0.48, 0), EndPoint = new Point(0.52, 1),
        GradientStops =
        {
            new GradientStop { Color = ControlBrush(start).Color, Offset = 0 },
            new GradientStop { Color = ControlBrush(end).Color, Offset = 1 },
        },
    };

    private static LinearGradientBrush ControlPrimaryBrush() => ControlGradient(0xff9372ff, 0xff5233b5);

    internal static FrameworkElement ControlOrb(double size)
    {
        var core = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.32, 0.63), Center = new Point(0.48, 0.5), RadiusX = 0.54, RadiusY = 0.54,
            GradientStops =
            {
                new GradientStop { Color = ControlBrush(0xff811ae6).Color, Offset = 0 },
                new GradientStop { Color = ControlBrush(0xff4924b9).Color, Offset = 0.43 },
                new GradientStop { Color = ControlBrush(0xff357af7).Color, Offset = 0.79 },
                new GradientStop { Color = ControlBrush(0xff75f4ff).Color, Offset = 1 },
            },
        };
        return new Grid
        {
            Height = size, Width = size, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Ellipse { Fill = ControlBrush(0x447e58ee) },
                new Ellipse { Fill = core, Margin = new Thickness(1.5), Stroke = ControlBrush(0xa6c0b9ff), StrokeThickness = 1 },
                new Ellipse { Fill = ControlGradient(0xa6f7edff, 0x00b277ff), Margin = new Thickness(size * .14, size * .1, size * .25, size * .43) },
            },
        };
    }

    private static FontIcon ControlIcon(string glyph, double size = 17, uint color = 0xffe6e2fc) => new()
    {
        Glyph = glyph, FontSize = size, Foreground = ControlBrush(color), FontFamily = new FontFamily("Segoe MDL2 Assets"),
    };

    private Button ControlActionButton(string text, string symbol, Action run, bool primary = false)
    {
        var button = ControlButton(text, run, accent: primary);
        button.MinHeight = 44;
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 11,
            Children = { ControlIcon(symbol), ControlLabel(text, 16, bold: primary) },
        };
        return button;
    }

    private Button ControlFlatButton(string label, Action click, string? icon = null)
    {
        var button = ControlButton(label, click, icon);
        button.Background = ControlBrush(0);
        button.BorderBrush = ControlBrush(0);
        button.Padding = new Thickness(3);
        return button;
    }
}
