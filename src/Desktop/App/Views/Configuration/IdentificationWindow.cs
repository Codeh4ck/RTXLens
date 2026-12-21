using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RTXLens.App.Platform;
using RTXLens.App.ViewModels.Shell;
using RTXLens.App.Views.Shell;
using RTXLens.Client.Http;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Presentation.Telemetry;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed class IdentificationWindow : LensWindow
{
    private const int ObservationSeconds = 45;

    private readonly ShellViewModel _shell;
    private readonly IMonitoringApi _api;
    private readonly AssociationOverview _overview;
    private readonly HardwareDevice[] _gpus;
    private readonly Dictionary<MonitorSource, HardwareLink> _links;
    private readonly Dictionary<MonitorSource, CheckBox> _sources = [];
    private readonly List<(CheckBox Check, HardwareLink Link)> _results = [];
    private readonly StackPanel _setup = new() { Spacing = 12 };
    private readonly StackPanel _content = new() { Spacing = 12 };
    private readonly StackPanel _signals = new() { Spacing = 6 };
    private readonly StackPanel _review = new() { Spacing = 10 };
    private readonly ContentControl _status = Alert();
    private readonly ProgressBar _progress = new() { IsVisible = false, Height = 6 };
    private readonly Button _accept;
    private readonly WrapPanel _actions;
    private readonly CancellationTokenSource _stop;

    private IdentificationFrame? _frame;

    public IdentificationWindow(ShellViewModel shell, AssociationOverview overview, Dictionary<MonitorSource, string> labels,
        Dictionary<MonitorSource, HardwareLink> links)
    {
        _shell = shell;
        _api = shell.Api;
        _overview = overview;
        _links = links;
        _gpus = [.. overview.Inventory.Devices.Where(item => item.PluginId == NvidiaIdentity.Id)];
        _stop = CancellationTokenSource.CreateLinkedTokenSource(shell.StopToken);

        Title = "Check connections";
        Width = 740;
        Height = 630;
        MinWidth = 540;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var unresolved = labels.Keys.Any(source => !links.ContainsKey(source));

        _content.Children.Add(_setup);
        _setup.Children.Add(DialogText("Which connections do you want to check?"));

        foreach (var (source, name) in labels)
        {
            var check = new CheckBox { Content = name, IsChecked = !unresolved || !links.ContainsKey(source) };

            _sources.Add(source, check);
            _setup.Children.Add(check);
        }

        _setup.Children.Add(Caption(shell.IsSimulation
            ? "Automatic identification replays simulated readings. No physical GPU will be tested."
            : $"Automatic identification briefly loads one GPU at a time for about {ConnectionMatcher.SequenceSeconds} seconds each. Save your work and pause other GPU workloads first. RTX Lens temporarily polls all GPUs during either check."));
        _setup.Children.Add(Caption($"Observe activity watches your existing workload for {ObservationSeconds} seconds without generating load. Vary the load on one card at a time."));

        _actions = new WrapPanel
        {
            ItemSpacing = 10, LineSpacing = 8,
            Children =
            {
                ActionButton("Identify automatically", "refresh", () => RunAsync(true)),
                ActionButton("Observe activity", "display-action", () => RunAsync(false))
            }
        };

        _setup.Children.Add(_actions);
        _content.Children.Add(_status);
        _content.Children.Add(_progress);
        _content.Children.Add(_review);
        _content.Children.Add(_signals);

        _accept = CommitButton("Use selected matches", () => Close(_results.Where(item => item.Check.IsChecked == true).Select(item => item.Link).ToArray()));
        _accept.IsVisible = false;

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10,
            Children = { ActionButton("Cancel", "cancel-action", Close), _accept }
        };

        DockPanel.SetDock(footer, Dock.Bottom);

        footer.Margin = new Thickness(0, 14, 0, 0);
        Body = new DockPanel { Margin = new Thickness(20), Children = { footer, Scroll(_content) } };

        Closed += (_, _) =>
        {
            _stop.Cancel();
            _stop.Dispose();
        };
    }

    private async Task RunAsync(bool active)
    {
        var selected = _sources
            .Where(item => item.Value.IsChecked == true)
            .Select(item => item.Key)
            .ToArray();

        if (selected.Length == 0 || _gpus.Any(gpu => gpu.HardwareId is null))
        {
            SetAlert(_status, selected.Length == 0 ? "Select at least one source." : "Every GPU needs a unique identity. Refresh or assign manually.", "warning");
            return;
        }

        _actions.IsEnabled = false;
        _accept.IsVisible = false;

        _results.Clear();
        _review.Children.Clear();
        _signals.Children.Clear();

        _progress.Value = 0;
        _progress.Maximum = active ? _gpus.Length * ConnectionMatcher.SequenceSeconds : ObservationSeconds;
        _progress.IsVisible = true;

        foreach (var check in _sources.Values)
        {
            check.IsEnabled = false;
        }

        var token = _stop.Token;
        try
        {
            SetAlert(_status, "Checking the hardware inventory…");
            await ValidateAsync(token);

            if (!_shell.IsSimulation)
            {
                var ready = Stopwatch.StartNew();
                while (!await PollAsync(token))
                {
                    if (ready.Elapsed.TotalSeconds > 5)
                    {
                        throw new InvalidOperationException("Some GPUs are not reporting. Enable NVIDIA monitoring or assign manually.");
                    }

                    await Task.Delay(250, token);
                }
            }

            var matcher = new ConnectionMatcher(_overview.Inventory);
            _signals.Children.Add(Caption("Measured ranges · Each line has its own scale"));

            foreach (var gpu in _gpus)
            {
                _signals.Children.Add(new Signal(HardwareAssociationsView.GpuLabel(gpu, Array.IndexOf(_gpus, gpu)),
                    () => (matcher.Activity(gpu.HardwareId!, out var unit), unit), _progress.Maximum));
            }

            foreach (var source in selected)
            {
                _signals.Children.Add(new Signal(_sources[source].Content!.ToString()!, () => (matcher.Current(source), "A"), _progress.Maximum));
            }

            if (active)
            {
                for (var index = 0; index < _gpus.Length; index++)
                {
                    await MeasureAsync(matcher, index, token);
                }
            }
            else
            {
                var start = DateTimeOffset.UtcNow;
                var watch = Stopwatch.StartNew();

                while (watch.Elapsed.TotalSeconds < ObservationSeconds)
                {
                    CheckSession(token);

                    if (_frame is not null && !await PollAsync(token))
                    {
                        throw new InvalidOperationException("Lost contact with a GPU. Check monitoring and retry.");
                    }

                    if (Readings() is { } snapshot)
                    {
                        matcher.Add(snapshot, start);
                    }

                    UpdateSignals(watch.Elapsed.TotalSeconds);
                    SetAlert(_status, $"Observing activity · {ObservationSeconds - (int)watch.Elapsed.TotalSeconds} seconds left");

                    await Task.Delay(250, token);
                }
            }

            await ValidateAsync(token);
            Review(selected.Select(matcher.Match), active ? "Automatic" : "Observed");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            SetAlert(_status, error.Message, "error");
        }
        finally
        {
            if (_frame is { } frame)
            {
                _frame = null;

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await _api.IdentificationAsync(new(frame.Session, true), timeout.Token);
                }
                catch (Exception error) when (error is HttpRequestException or MonitoringApiException or OperationCanceledException or IOException)
                {
                }
            }

            _actions.IsEnabled = true;
            _progress.IsVisible = false;

            foreach (var check in _sources.Values)
            {
                check.IsEnabled = true;
            }
        }
    }

    private async Task<bool> PollAsync(CancellationToken token)
    {
        CheckSession(token);
        _frame = await _api.IdentificationAsync(new(_frame?.Session), token);
        CheckSession(token);

        return _frame.Gpus.Length == _gpus.Length && _gpus.All(gpu =>
            _frame.Gpus.Any(item => item.DeviceId == gpu.DeviceId && item.HardwareId == gpu.HardwareId));
    }

    private SensorSnapshot? Readings()
    {
        var current = _shell.IdentificationSnapshot;
        if (current is null || _frame is null)
        {
            return current;
        }

        return current with
        {
            Sensors = [.. current.AllSensors().Where(item => item.Identity.PluginId != NvidiaIdentity.Id)],
            AdditionalSensors = [.. _frame.Gpus.SelectMany(item => item.Readings)]
        };
    }

    private void CheckSession(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (!ReferenceEquals(_shell.Api, _api))
        {
            throw new InvalidOperationException("Monitoring changed. Close this window and refresh.");
        }
    }

    private async Task ValidateAsync(CancellationToken token)
    {
        CheckSession(token);
        var latest = await _api.GetAssociationsAsync(token);
        CheckSession(token);

        if (latest.Inventory.MachineId != _overview.Inventory.MachineId || latest.Settings.Revision != _overview.Settings.Revision ||
            !Keys(latest.Inventory).SequenceEqual(Keys(_overview.Inventory)))
        {
            throw new InvalidOperationException("Hardware or saved connections changed. Close this window and refresh.");
        }

        static IEnumerable<(string, string, string?)> Keys(HardwareInventory inventory) =>
            inventory.Devices.Select(device => (device.PluginId, device.DeviceId, device.HardwareId)).Order();
    }

    private async Task MeasureAsync(ConnectionMatcher matcher, int index, CancellationToken token)
    {
        CheckSession(token);

        var gpu = _gpus[index];
        var offset = index * ConnectionMatcher.SequenceSeconds;
        var label = HardwareAssociationsView.GpuLabel(gpu, index);

        SetAlert(_status, $"Checking {label}");

#if TELEMETRY_DEBUG

        if (_api is Debugging.Api.DebugMonitoringApi simulation)
        {
            var origin = DateTimeOffset.UtcNow;
            for (var second = 0; second < ConnectionMatcher.SequenceSeconds; second++)
            {
                CheckSession(token);

                var level = ConnectionMatcher.Level(second);

                matcher.RecordWork(gpu.HardwareId!, offset + second, level);
                matcher.Add(simulation.ProbeSnapshot(_overview.Inventory, gpu.DeviceId, offset + second, level, origin.AddSeconds(offset + second)), origin);

                UpdateSignals(offset + second + 1);

                if (second % 4 == 0)
                {
                    await Task.Delay(30, token);
                }
            }
            return;
        }

#endif

        if (_shell.IsSimulation)
        {
            throw new InvalidOperationException("Physical GPU identification is unavailable in simulation.");
        }

        _ = CheckReadings();

        using var probe = new IdentificationProbe(gpu.DeviceId);
        await probe.ReadyAsync(token);

        var start = DateTimeOffset.UtcNow.AddSeconds(-offset);
        var watch = Stopwatch.StartNew();

        while (watch.Elapsed.TotalSeconds < ConnectionMatcher.SequenceSeconds)
        {
            CheckSession(token);
            if (!await PollAsync(token))
            {
                throw new InvalidOperationException("A GPU changed or stopped reporting. Check monitoring and retry.");
            }

            var snapshot = CheckReadings();
            var second = (int)watch.Elapsed.TotalSeconds;

            if (second >= ConnectionMatcher.SequenceSeconds)
            {
                break;
            }

            var level = ConnectionMatcher.Level(second);
            matcher.Add(snapshot, start);

            UpdateSignals(offset + second);
            SetAlert(_status, $"{label} · {(level == 0 ? "Idle" : $"Pulse {level} of 3")} · {second} s");

            await probe.PulseAsync(level, token);

            matcher.RecordWork(gpu.HardwareId!, offset + second, level);
        }

        if (!matcher.Responded(gpu.HardwareId!))
        {
            throw new InvalidOperationException($"No clear load response from {label}. Retry or assign manually.");
        }
    }

    private SensorSnapshot CheckReadings()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = Readings();

        if (snapshot is null || (now - snapshot.Timestamp).Duration().TotalSeconds > 3)
        {
            throw new InvalidOperationException("Waiting for fresh live telemetry. Retry when monitoring resumes.");
        }

        if (snapshot.Warnings?.States.Length > 0 || snapshot.Alerts.Length > 0 ||
            snapshot.AllSensors().Any(item => item.Identity.Metric == SensorMetric.FaultStatus && item.Value > 0))
        {
            throw new InvalidOperationException("A hardware fault or warning is present. Resolve it before testing.");
        }

        foreach (var gpu in _gpus)
        {
            if (!snapshot.AllSensors().Any(item =>
                    item.Identity.PluginId == NvidiaIdentity.Id
                    && item.Identity.DeviceId == gpu.DeviceId
                    && item.Identity.Metric is SensorMetric.Power or SensorMetric.Utilization &&
                    item is { Quality: ReadingQuality.Valid, Value: not null }
                    && (now - item.ObservedAt).Duration().TotalSeconds <= 3))
            {
                throw new InvalidOperationException($"No fresh data from {gpu.Name}. Check NVIDIA polling or assign manually.");
            }
        }

        return snapshot;
    }

    private void UpdateSignals(double elapsed)
    {
        _progress.Value = elapsed;
        foreach (var chart in _signals.Children.OfType<Signal>())
        {
            chart.Update();
        }
    }

    private sealed class Signal : Grid
    {
        private readonly TextBlock _range = Caption();
        private readonly Func<(IReadOnlyDictionary<int, double>? Samples, string Unit)> _read;
        private readonly Trace _line;

        public Signal(string name, Func<(IReadOnlyDictionary<int, double>?, string)> read, double seconds)
        {
            _read = read;
            _line = new Trace(seconds) { Height = 32 };

            ColumnDefinitions = new ColumnDefinitions("*,145,*");
            ColumnSpacing = 10;

            SetColumn(_range, 1);
            SetColumn(_line, 2);

            Children.Add(Caption(name));
            Children.Add(_range);
            Children.Add(_line);
        }

        public void Update()
        {
            var (samples, unit) = _read();

            if (samples is { Count: > 0 })
            {
                var min = samples.Values.Min();
                var max = samples.Values.Max();

                _range.Text = $"{min:0.##} – {max:0.##} {unit}";
                _line.Samples = samples;

                _line.InvalidateVisual();
            }
            else
            {
                _range.Text = "No readings";
            }
        }
    }

    private sealed class Trace(double seconds) : Control
    {
        public IReadOnlyDictionary<int, double>? Samples { get; set; }

        public override void Render(DrawingContext context)
        {
            if (Samples is not { Count: > 0 } samples)
            {
                return;
            }

            var min = samples.Values.Min();
            var span = Math.Max(0.5, samples.Values.Max() - min);
            var pen = new Pen(this.TryFindResource("IconBrush", out var brush) ? brush as IBrush : Brushes.Teal, 1.6);

            Point? previous = null;
            var last = -1;

            foreach (var (time, value) in samples)
            {
                var point = new Point(Math.Min(1, time / (seconds - 1)) * Bounds.Width, 30 - (28 * (value - min) / span));
                if (previous is { } start && time - last <= 2)
                {
                    context.DrawLine(pen, start, point);
                }

                previous = point;
                last = time;
            }
        }
    }

    private void Review(IEnumerable<ConnectionMatch> matches, string method)
    {
        _setup.IsVisible = false;

        var retry = ActionButton("Check again", "refresh", () =>
        {
            _review.Children.Clear();
            _signals.Children.Clear();

            _accept.IsVisible = false;
            _setup.IsVisible = true;

            SetAlert(_status, null);
        });

        retry.HorizontalAlignment = HorizontalAlignment.Right;
        _review.Children.Add(Columns(DialogText("Review connections"), retry));

        foreach (var (source, gpuId, reason) in matches)
        {
            var name = _sources[source].Content;
            var index = Array.FindIndex(_gpus, gpu => gpu.HardwareId == gpuId);

            if (index < 0)
            {
                _review.Children.Add(Caption($"{name} · {reason}"));
                continue;
            }

            var conflict = _links.TryGetValue(source, out var saved) && saved.GpuId != gpuId;
            var check = new CheckBox { Content = $"{name} → GPU {index + 1}", IsChecked = false };

            _results.Add((check, new(source, gpuId, method, default)));
            _review.Children.Add(check);

            var previous = Array.FindIndex(_gpus, gpu => gpu.HardwareId == saved?.GpuId);
            var prior = saved?.GpuId is null ? "Unused" : previous < 0 ? "Offline GPU" : $"GPU {previous + 1}";
            var detail = conflict ? $"Changes assignment from {prior}" : reason;

            _review.Children.Add(Caption($"{detail} · {HardwareAssociationsView.GpuLabel(_gpus[index], index)}"));
        }

        _accept.IsVisible = _results.Count > 0;
        _accept.IsEnabled = false;

        foreach (var (check, _) in _results)
        {
            check.IsCheckedChanged += (_, _) => _accept.IsEnabled = _results.Any(item => item.Check.IsChecked == true);
        }

        SetAlert(_status, _results.Count > 0
            ? "Select matches to review on the previous page. Nothing changes until you save."
            : "No clear matches. Retry with independent activity or assign manually.", _results.Count > 0 ? "info" : "warning");
    }
}
