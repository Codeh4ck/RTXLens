using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RTXLens.App.Controls;

internal sealed class PowerTrace(TextBlock reading) : Control
{
    public static readonly StyledProperty<IBrush?> LineBrushProperty = AvaloniaProperty.Register<PowerTrace, IBrush?>(nameof(LineBrush));

    static PowerTrace()
    {
        AffectsRender<PowerTrace>(LineBrushProperty);
    }

    public IBrush? LineBrush
    {
        get => GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public int Seconds { get; set; }
    public IReadOnlyDictionary<int, double>? Samples { get; set; }

    public override void Render(DrawingContext context)
    {
        if (Samples is not { Count: > 0 } samples)
        {
            return;
        }

        var min = samples.Values.Min();
        var span = Math.Max(0.5, samples.Values.Max() - min);
        var brush = (LineBrush ?? reading.Foreground) as ISolidColorBrush ?? Brushes.Teal;
        var pen = new Pen(brush, 2);
        var grid = new Pen(brush, 1, DashStyle.Dash);

        using (context.PushOpacity(0.12))
        {
            for (var y = 5; y < Bounds.Height; y += 12)
            {
                context.DrawLine(grid, new Point(0, y), new Point(Bounds.Width, y));
            }
        }

        var fill = new StreamGeometry();
        using (var path = fill.Open())
        {
            Point? previous = null;
            var last = -1;

            foreach (var (time, value) in samples)
            {
                var x = time * Bounds.Width / Math.Max(1, Seconds - 1);
                var point = new Point(x, Bounds.Height - 5 - ((Bounds.Height - 10) * (value - min) / span));

                if (previous is { } start && time - last <= 2)
                {
                    context.DrawLine(pen, start, point);
                }
                else
                {
                    if (previous is { } end)
                    {
                        path.LineTo(new Point(end.X, Bounds.Height));
                        path.EndFigure(true);
                    }

                    path.BeginFigure(new Point(x, Bounds.Height), true);
                }

                path.LineTo(point);

                previous = point;
                last = time;
            }

            if (previous is { } final)
            {
                path.LineTo(new Point(final.X, Bounds.Height));
                path.EndFigure(true);
            }
        }

        var color = brush.Color;
        var shade = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(color, 0), new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1) }
        };

        using (context.PushOpacity(0.22))
        {
            context.DrawGeometry(shade, null, fill);
        }
    }
}
