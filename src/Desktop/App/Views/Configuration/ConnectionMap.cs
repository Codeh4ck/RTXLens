using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.Contracts.Discovery;
using RTXLens.Presentation.Telemetry;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal enum ConnectionOutcome
{
    Verified,
    Unverified,
    Suggested,
    Conflict,
    Incomplete
}

internal sealed class ConnectionMap : Grid
{
    private readonly Signal _gpu = new("PrimaryBrush");
    private readonly Signal _monitor = new("TertiaryBrush");

    private const string Links =
        "M9 7L13 3A6 6 0 0 1 21 11L17 15L15.5 13.5L19.5 9.5A3.9 3.9 0 0 0 14.5 4.5L10.5 8.5Z " +
        "M15 17L11 21A6 6 0 0 1 3 13L7 9L8.5 10.5L4.5 14.5A3.9 3.9 0 0 0 9.5 19.5L13.5 15.5Z ";

    private static readonly Geometry LinkIcon = Geometry.Parse(Links + "M7 15.5L15.5 7L17 8.5L8.5 17Z");
    private static readonly Geometry InterruptedIcon = Geometry.Parse(Links + "M1 4H6V6H1Z M5 0H7V4H5Z M18 18H23V20H18Z M17 20H19V24H17Z M8 10L10 8L16 14L14 16Z");

    private static readonly Geometry CheckIcon = Geometry.Parse("M2 12L4 10L9 15L20 4L22 6L9 19Z");
    private static readonly Geometry AttentionIcon = Geometry.Parse("M10 2H14L13.5 14H10.5Z M10 17H14V21H10Z");
    private static readonly Geometry CrossIcon = Geometry.Parse("M3 5L5 3L12 10L19 3L21 5L14 12L21 19L19 21L12 14L5 21L3 19L10 12Z");

    private readonly Border _line = new() { Height = 1 };
    private readonly Border _marker = new()
    {
        Width = 36, Height = 36, CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1)
    };

    public ConnectionMap()
    {
        ColumnDefinitions = new ColumnDefinitions("*,64,*");

        var bridge = new Grid { Children = { _line, _marker } };

        SetColumn(bridge, 1);
        SetColumn(_monitor, 2);

        Children.Add(_gpu);
        Children.Add(bridge);
        Children.Add(_monitor);
    }

    private static string Tone(ConnectionOutcome? outcome) => outcome switch
    {
        ConnectionOutcome.Verified => "Success",
        ConnectionOutcome.Unverified or ConnectionOutcome.Incomplete => "Warning",
        ConnectionOutcome.Conflict => "Error",
        _ => "Primary"
    };

    private static string Surface(ConnectionOutcome? outcome) =>
        outcome is null or ConnectionOutcome.Suggested ? "TrackBrush" : Tone(outcome) + "SurfaceBrush";

    private static PathIcon Symbol(ConnectionOutcome? outcome, double size, string brush)
    {
        var shape = outcome switch
        {
            ConnectionOutcome.Verified => CheckIcon,
            ConnectionOutcome.Unverified => AttentionIcon,
            ConnectionOutcome.Conflict => CrossIcon,
            ConnectionOutcome.Incomplete => InterruptedIcon,
            _ => LinkIcon
        };

        return new PathIcon
        {
            Data = shape, Width = size, Height = size,
            [!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension(brush)
        };
    }

    public static Border Banner(ConnectionOutcome outcome, string title, string description)
    {
        var accent = Tone(outcome) + "Brush";

        var icon = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            [!Border.BackgroundProperty] = new DynamicResourceExtension(accent),
            Child = Symbol(outcome, 24, "WindowBackgroundBrush")
        };

        var text = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 21,
                    FontWeight = FontWeight.Bold,
                    TextWrapping = TextWrapping.Wrap,
                    [!TextBlock.ForegroundProperty] = new DynamicResourceExtension(accent)
                },
                DialogText(description)
            }
        };

        SetColumn(text, 1);

        return new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(16, 12),
            [!Border.BackgroundProperty] = new DynamicResourceExtension(Surface(outcome)),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(accent),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, Children = { icon, text } }
        };
    }

    public static Border InterruptedConnections(IEnumerable<(MonitorSource Source, string Name, string? Gpu, bool Missing)> connections)
    {
        var rows = new StackPanel();
        var header = Columns(Caption("Selected connection"), Caption("GPU before the check"));

        rows.Children.Add(new Border
        {
            Padding = new Thickness(16, 10),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("InsetBrush"),
            Child = header
        });

        foreach (var (source, name, gpu, missing) in connections)
        {
            var monitor = Device(source.ConnectorId is null ? "connection-wireview" : "connection-psu", name);
            var card = gpu is null ? Caption("No GPU assigned") : Device("connection-gpu", gpu, true, missing);

            card.VerticalAlignment = VerticalAlignment.Center;

            rows.Children.Add(new Border
            {
                Padding = new Thickness(16, 18),
                BorderThickness = new Thickness(0, 1, 0, 0),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush"),
                Child = Columns(monitor, card)
            });
        }

        return new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Child = rows,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("PanelBrush"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush")
        };

        static Control Device(string icon, string label, bool gpu = false, bool missing = false)
        {
            var split = label.LastIndexOf(" · ", StringComparison.Ordinal);
            var title = split < 0 ? label : gpu ? label[(split + 3)..].Replace("NVIDIA ", "") : label[..split];
            var detail = split < 0 ? "" : gpu ? label[..split] : label[(split + 3)..];
            var subtitle = Caption(missing ? $"{detail} · Missing" : detail);

            if (missing)
            {
                subtitle[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("WarningBrush");
            }

            var text = new StackPanel
            {
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, subtitle }
            };

            SetColumn(text, 1);

            return new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 12,
                Children = { new Image { Source = Icon(icon), Width = 78, Height = 42, Opacity = missing ? 0.5 : 1 }, text }
            };
        }
    }

    public static Button ResultButton(ConnectionOutcome outcome, Action inspect)
    {
        var text = outcome switch
        {
            ConnectionOutcome.Verified => "Verified",
            ConnectionOutcome.Suggested => "Suggested",
            ConnectionOutcome.Conflict => "Mismatch",
            _ => "Not verified"
        };

        var accent = Tone(outcome) + "Brush";
        var button = ActionButton(text, Symbol(outcome, 13, accent), inspect);

        button[!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension(accent);
        button.Width = 138;
        button.Padding = new Thickness(7, 3);

        return button;
    }

    public void ShowPair(string gpuLabel, string monitorLabel, MonitorSource source, ConnectionOutcome? outcome)
    {
        var location = gpuLabel.LastIndexOf(" · ", StringComparison.Ordinal);
        _gpu.Describe("connection-gpu", gpuLabel[(location + 3)..].Replace("NVIDIA ", ""), gpuLabel[..location]);

        var split = monitorLabel.LastIndexOf(" · ", StringComparison.Ordinal);

        _monitor.Describe(source.ConnectorId is null ? "connection-wireview" : "connection-psu",
            split < 0 ? monitorLabel : monitorLabel[..split], split < 0 ? "" : monitorLabel[(split + 3)..]);

        var accent = Tone(outcome) + "Brush";

        _line[!Border.BackgroundProperty] = new DynamicResourceExtension(accent);
        _marker[!Border.BorderBrushProperty] = new DynamicResourceExtension(accent);
        _marker[!Border.BackgroundProperty] = new DynamicResourceExtension(Surface(outcome));
        _marker.Child = Symbol(outcome, 18, accent);
    }

    public void Update(ConnectionMatcher matcher, HardwareDevice gpu, MonitorSource source, bool peaks)
    {
        var activity = matcher.Activity(gpu.HardwareId!, out var unit);

        _gpu.Update(activity, unit, matcher.ElapsedSeconds, peaks);
        _monitor.Update(matcher.Current(source), "A", matcher.ElapsedSeconds, peaks);
    }

    public string Ranges => $"GPU · {_gpu.Range}      Monitor · {_monitor.Range}";

    private sealed class Signal : Border
    {
        private readonly Image _image = new() { Height = 74, Width = 148 };

        private readonly TextBlock _name = new()
        {
            FontSize = 14, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };

        private readonly TextBlock _location = Caption();
        private readonly TextBlock _reading = new() { FontSize = 23, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center };
        private readonly Trace _line;

        public string? Range { get; private set; }

        public Signal(string color)
        {
            _line = new Trace(_reading) { Height = 36, Margin = new Thickness(0, 4, 0, 0) };
            _location.TextAlignment = TextAlignment.Center;
            _location.TextWrapping = TextWrapping.NoWrap;
            _location.TextTrimming = TextTrimming.CharacterEllipsis;
            _reading[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(color);

            Padding = new Thickness(14);
            CornerRadius = new CornerRadius(9);
            BorderThickness = new Thickness(1);

            this[!BackgroundProperty] = new DynamicResourceExtension("PanelBrush");
            this[!BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush");

            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    _image,
                    _name,
                    _location,
                    _reading,
                    _line
                }
            };
        }

        public void Describe(string icon, string title, string location)
        {
            _image.Source = Icon(icon);
            _name.Text = title;
            _location.Text = location;

            ToolTip.SetTip(this, $"{title} · {location}");
        }

        public void Update(IReadOnlyDictionary<int, double>? samples, string unit, int seconds, bool peaks)
        {
            _line.Samples = samples;
            _line.Seconds = seconds;
            _line.InvalidateVisual();

            if (samples is not { Count: > 0 })
            {
                Range = "No readings";
                _reading.Text = "—";
                return;
            }

            var last = samples.Last();
            var max = samples.Values.Max();

            Range = $"{samples.Values.Min():0.##} – {max:0.##} {unit}";
            _reading.Text = !peaks && seconds - last.Key > 3 ? "—" : $"{(peaks ? max : last.Value):0.##} {unit}";
        }
    }

    private sealed class Trace(TextBlock reading) : Control
    {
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
            var brush = reading.Foreground as ISolidColorBrush ?? Brushes.Teal;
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
}
