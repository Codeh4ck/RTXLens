using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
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
    private readonly Dictionary<MonitorSource, string> _labels;
    private readonly StackPanel _setup = new() { Spacing = 14 };
    private readonly StackPanel _review = new() { Spacing = 6, IsVisible = false };
    private readonly Border _outcome = new() { IsVisible = false };
    private readonly List<Button> _inspect = [];
    private readonly Dictionary<MonitorSource, ConnectionOutcome> _outcomes = [];
    private readonly Dictionary<MonitorSource, int> _previousGpu = [];
    private readonly Button _close;
    private readonly Button _refresh;
    private readonly StackPanel _levels = new() { Spacing = 4 };
    private readonly DockPanel _header;
    private readonly TextBlock _heading = new() { FontSize = 21, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Text = "Choose connections" };
    private readonly TextBlock _method = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stage = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _timing = Caption();
    private readonly TextBlock _duty = Caption();
    private readonly TextBlock _ranges = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _peaks = Caption();
    private readonly ContentControl _status = Alert();
    private readonly ConnectionMap _map = new() { IsVisible = false };
    private readonly ComboBox _monitors = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _cards = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressBar _progress = new() { Height = 5 };
    private readonly StackPanel _running = new() { IsVisible = false, Spacing = 8 };
    private readonly Button _start;
    private readonly Button _cancel;
    private readonly Button _retry;
    private readonly Button _accept;
    private readonly ScrollViewer _scroll;
    private readonly CancellationTokenSource _stop;

    private bool _refreshNeeded;
    private HardwareDevice? _missingGpu;
    private LensWindow? _detailsWindow;
    private bool _automatic;
    private ConnectionMatcher? _matcher;
    private MonitorSource[] _selected = [];
    private ConnectionMatch[] _matches = [];
    private IdentificationFrame? _frame;

    public bool RefreshRequested { get; private set; }

    public IdentificationWindow(ShellViewModel shell, AssociationOverview overview, Dictionary<MonitorSource, string> labels, Dictionary<MonitorSource, HardwareLink> links)
    {
        _shell = shell;
        _api = shell.Api;
        _overview = overview;
        _links = links;
        _labels = labels;
        _gpus = [.. overview.Inventory.Devices.Where(item => item.PluginId == NvidiaIdentity.Id)];
        _stop = CancellationTokenSource.CreateLinkedTokenSource(shell.StopToken);

        Title = _gpus.Length == 1 ? "Verify connections" : "Check connections";
        Width = 680;

        Height = labels.Count switch
        {
            > 4 => 780,
            > 2 => 680,
            2 when _gpus.Length > 1 => 620,
            _ => 540
        };

        SizeToContent = SizeToContent.Manual;
        MinWidth = 540;
        MinHeight = 360;

        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling);
            }
        };

        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        AddSources();

        var automatic = Method("Automatic", shell.IsSimulation ? "Simulated readings" : $"GPU load · Up to {IdentificationLoad.MaximumSeconds} s per GPU");
        var observe = Method("Observe activity", $"No added load · {ObservationSeconds} s");
        var hint = Caption();

        automatic.IsCheckedChanged += (_, _) =>
        {
            var active = automatic.IsChecked == true;
            hint.Text = !active ? "Start and stop a workload twice on one GPU. Leave several seconds between changes."
                : shell.IsSimulation ? "Simulated readings only. No physical GPU will be tested."
                : "Save your work and pause GPU tasks. Stops at a 150 W reading. Brief spikes are possible.";
            hint[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(active && !shell.IsSimulation ? "WarningBrush" : "MutedTextBrush");
        };

        automatic.IsChecked = true;

        _setup.Children.Add(Columns(Option(automatic), Option(observe)));
        _setup.Children.Add(hint);

        _method[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("PrimaryBrush");
        _method.HorizontalAlignment = HorizontalAlignment.Right;
        _header = new DockPanel { Children = { _method, _heading } };

        DockPanel.SetDock(_method, Dock.Right);

        _timing.HorizontalAlignment = HorizontalAlignment.Right;
        _running.Children.Add(Columns(_stage, _timing));
        _running.Children.Add(_progress);
        _peaks.IsVisible = false;

        AutomationProperties.SetName(_monitors, "Monitor shown");
        AutomationProperties.SetName(_cards, "GPU shown");

        _monitors.SelectionChanged += (_, _) =>
        {
            if (_peaks.IsVisible && _matches.Length == 0)
            {
                SelectPreviousGpu();
            }

            ShowPair();
        };

        _cards.SelectionChanged += (_, _) => ShowPair();
        _duty.IsVisible = _ranges.IsVisible = false;

        _scroll = Scroll(new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(22),
            Children =
            {
                _header,
                _setup,
                _status,
                _outcome,
                _review,
                _cards,
                _monitors,
                _map,
                _running,
                _peaks
            }
        });

        _start = ActionButton("Start check", new PathIcon { Width = 14, Height = 14, Data = Geometry.Parse("M4 2 L19 12 L4 22 Z") }, () => RunAsync(automatic.IsChecked == true));

        _start[!BackgroundProperty] = new DynamicResourceExtension("PrimaryBrush");
        _start[!ForegroundProperty] = new DynamicResourceExtension("WindowBackgroundBrush");

        _cancel = ActionButton("Stop test", "chart-stop", Close);
        _cancel.IsVisible = false;

        _retry = ActionButton("Check again", "refresh", Reset);
        _retry.IsVisible = false;

        _close = ActionButton("Close", "cancel-action", Close);
        _close.IsVisible = false;

        _refresh = ActionButton("Refresh devices", "refresh", () =>
        {
            RefreshRequested = true;
            Close();
        });

        _refresh.Classes.Add("primary-action");
        _refresh.IsVisible = false;

        _accept = CommitButton("Use selected matches", () => Close(_results.Where(item => item.Check.IsChecked == true).Select(item => item.Link).ToArray()));
        _accept.IsVisible = false;

        var details = ActionButton("Test details", "info-action", ShowDetails);

        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children =
            {
                _start,
                _cancel,
                _retry,
                _accept,
                _close,
                _refresh
            }
        };

        DockPanel.SetDock(details, Dock.Left);

        var footer = new Border
        {
            [!Border.BackgroundProperty] = new DynamicResourceExtension("InsetBrush"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 12),
            Child = new DockPanel { Children = { details, actions } }
        };

        DockPanel.SetDock(footer, Dock.Bottom);
        Body = new DockPanel { Children = { footer, _scroll } };

        Closed += (_, _) =>
        {
            _stop.Cancel();
            _stop.Dispose();
        };
    }

    private void ShowDetails()
    {
        if (_detailsWindow is not null)
        {
            _detailsWindow.Activate();
            return;
        }

        var dialog = new LensWindow
        {
            Title = "Test details",
            Width = 540,
            Height = 460,
            SizeToContent = SizeToContent.Manual,
            CanResize = false,
            CanMaximize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var close = ActionButton("Close", "cancel-action", dialog.Close);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 14, 0, 0);
        close.IsCancel = true;

        DockPanel.SetDock(close, Dock.Bottom);

        var measurements = new StackPanel { Spacing = 6, Children = { _ranges, _duty, _levels } };

        var content = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                Guide("How the check works",
                    Caption("RTX Lens polls all GPUs and compares changes in GPU activity and connector current. Each trace uses its own scale.")),
                Guide("Automatic",
                    DialogText($"60 W  →  100 W  →  140 W    ·    {ConnectionMatcher.HoldSeconds} seconds per level"),
                    Caption(_shell.IsSimulation
                        ? "Simulation replays readings without loading your GPU."
                        : "One GPU at a time. If power settles below a target, RTX Lens uses the measured level."),
                    Caption("The test stops at a 150 W reading or if readings go stale. Power can spike between readings.")),
                Guide("Observe activity",
                    Caption($"No added load. Start and stop a workload twice on one GPU during the {ObservationSeconds}-second check.")),
                measurements
            }
        };

        dialog.Body = new DockPanel { Margin = new Thickness(20), Children = { close, Scroll(content) } };

        dialog.Closed += (_, _) =>
        {
            measurements.Children.Clear();
            _detailsWindow = null;
        };

        _detailsWindow = dialog;

        dialog.Show(this);
        return;

        static StackPanel Guide(string title, params Control[] lines)
        {
            var panel = new StackPanel { Spacing = 4 };

            panel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("PrimaryBrush")
            });

            panel.Children.AddRange(lines);
            return panel;
        }
    }

    private void AddSources()
    {
        var assigned = _gpus.Length == 1 ? _labels.Keys.Where(source => CurrentAssignment(source) is not null).ToHashSet() : [];
        var unresolved = _labels.Keys.Any(source => !_links.ContainsKey(source));

        foreach (var group in _labels.GroupBy(item => (item.Key.PluginId, item.Key.HardwareId)))
        {
            var rows = new StackPanel();
            var first = group.First();

            if (first.Key.ConnectorId is not null)
            {
                _setup.Children.Add(Caption(first.Value[..first.Value.LastIndexOf(" · ", StringComparison.Ordinal)]));
            }

            foreach (var (source, name) in group)
            {
                var selected = assigned.Count > 0 ? assigned.Contains(source) : !unresolved || !_links.ContainsKey(source);
                var check = new CheckBox { Content = source.ConnectorId is null ? name : $"Connector {source.ConnectorId}", IsChecked = selected };

                AutomationProperties.SetName(check, name);

                _sources.Add(source, check);

                var link = _links.GetValueOrDefault(source);

                var index = link is null
                    ? assigned.Contains(source) ? 0 : -1
                    : Array.FindIndex(_gpus, gpu => link.GpuId is not null && gpu.HardwareId == link.GpuId);

                _previousGpu.Add(source, index);

                var label = Caption(link is null ? "Unassigned" : link.GpuId is null ? "Unused" : "GPU offline");
                label.HorizontalAlignment = HorizontalAlignment.Right;
                label.VerticalAlignment = VerticalAlignment.Center;

                if (index >= 0)
                {
                    var model = _overview.GpuName(_gpus[index]);
                    if (model.StartsWith("Virtual GPU ", StringComparison.Ordinal))
                    {
                        model = model.Split(" · ").Last();
                    }

                    model = model.Replace("NVIDIA GeForce ", "");
                    label.Text = $"GPU {index + 1} · {model}";
                    label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("PrimaryBrush");
                }

                rows.Children.Add(new Border
                {
                    BorderThickness = new Thickness(0, rows.Children.Count == 0 ? 0 : 1, 0, 0),
                    [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush"),
                    Padding = new Thickness(14, 8),
                    Child = Columns(check, label)
                });
            }

            _setup.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Child = rows,
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush"),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("PanelBrush")
            });
        }
    }

    private static RadioButton Method(string name, string description)
    {
        var option = new RadioButton
        {
            GroupName = "Check method",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 3, Children = { new TextBlock { Text = name, FontWeight = FontWeight.SemiBold }, Caption(description) }
            }
        };

        AutomationProperties.SetName(option, name);
        return option;
    }

    private static Border Option(RadioButton option)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8), Child = option
        };

        Update();

        option.IsCheckedChanged += (_, _) => Update();
        return border;

        void Update()
        {
            var selected = option.IsChecked == true;
            border[!Border.BorderBrushProperty] = new DynamicResourceExtension(selected ? "PrimaryBrush" : "PanelBorderBrush");
            border[!Border.BackgroundProperty] = new DynamicResourceExtension(selected ? "SuccessSurfaceBrush" : "PanelBrush");
        }
    }

    private void Reset()
    {
        _heading.Text = "Choose connections";

        _setup.IsVisible = _start.IsVisible = true;
        _review.IsVisible = _accept.IsVisible = _retry.IsVisible = false;
        _map.IsVisible = _peaks.IsVisible = _monitors.IsVisible = _cards.IsVisible = false;
        _outcome.IsVisible = _ranges.IsVisible = _duty.IsVisible = false;
        _header.IsVisible = true;

        _inspect.Clear();
        _levels.Children.Clear();
        _review.Children.Clear();
        _results.Clear();

        _matches = [];

        _outcomes.Clear();

        _matcher = null;
        _scroll.Offset = default;

        SetAlert(_status, null);
    }

    private void ShowPair()
    {
        if (_matcher is null || _monitors.SelectedIndex < 0 || _cards.SelectedIndex < 0)
        {
            return;
        }

        var source = _selected[_monitors.SelectedIndex];
        var match = _matches.FirstOrDefault(item => item.Source == source);
        var index = _cards.SelectedIndex;

        if (match?.GpuId is { } id)
        {
            index = Array.FindIndex(_gpus, gpu => gpu.HardwareId == id);
        }

        _cards.IsVisible = _map.IsVisible && _gpus.Length > 1 && match?.GpuId is null && (!_running.IsVisible || !_automatic);

        for (var i = 0; i < _inspect.Count; i++)
        {
            _inspect[i].Classes.Set("primary-action", i == _monitors.SelectedIndex);
        }

        ConnectionOutcome? outcome = _running.IsVisible ? null : _outcomes.GetValueOrDefault(source, ConnectionOutcome.Incomplete);
        _map.ShowPair(HardwareAssociationsView.GpuLabel(_gpus[index], index), _labels[source], source, outcome);

        UpdateReadings(index);
    }

    private void UpdateReadings(int index)
    {
        if (_matcher is null || index < 0 || _monitors.SelectedIndex < 0)
        {
            return;
        }

        _map.Update(_matcher, _gpus[index], _selected[_monitors.SelectedIndex], _peaks.IsVisible);
        _ranges.Text = _map.Ranges;
    }

    private async Task RunAsync(bool active)
    {
        var selected = _sources
            .Where(item => item.Value.IsChecked == true)
            .Select(item => item.Key)
            .ToArray();

        if (selected.Length == 0 || _gpus.Length == 0 || _gpus.Any(gpu => gpu.HardwareId is null))
        {
            SetAlert(_status, selected.Length == 0 ? "Select at least one source." : "Every GPU needs a unique identity. Refresh or assign manually.", "warning");
            return;
        }

        _setup.IsVisible = _start.IsVisible = false;
        _cancel.IsVisible = _running.IsVisible = _method.IsVisible = true;

        _method.Text = active ? "●  Automatic" : "●  Observe activity";
        _heading.Text = !active ? "Observing activity" : selected.Length == 1 ? "Checking the connection" : "Checking connections";
        _stage.Text = "Checking hardware…";
        _timing.Text = "";
        _progress.Value = 0;
        _progress.Maximum = active ? _gpus.Length * ConnectionMatcher.StageCount : ObservationSeconds;
        _scroll.Offset = default;

        SetAlert(_status, null);

        _selected = selected;
        _monitors.ItemsSource = selected.Select(source => _labels[source]).ToArray();
        _monitors.SelectedIndex = 0;
        _monitors.IsVisible = selected.Length > 1;
        _cards.ItemsSource = _gpus.Select(HardwareAssociationsView.GpuLabel).ToArray();
        _cards.SelectedIndex = 0;
        _automatic = active;

        var matcher = new ConnectionMatcher(_overview.Inventory);
        _matcher = matcher;

        _map.IsVisible = _ranges.IsVisible = true;

        ShowPair();

        var token = _stop.Token;
        try
        {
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

            if (active)
            {
                var origin = DateTimeOffset.UtcNow;

                for (var index = 0; index < _gpus.Length; index++)
                {
                    var responded = await MeasureAsync(matcher, index, origin, token);

                    if (matcher.BoardStages(_gpus[index].HardwareId!) is { } watts)
                    {
                        var levels = string.Join(" → ", watts.Select(value => $"{value:0.#} W"));
                        _levels.Children.Add(Caption($"GPU {index + 1} · Median power from idle to recovery · {levels}"));
                    }

                    if (!responded)
                    {
                        var label = HardwareAssociationsView.GpuLabel(_gpus[index], index);

                        var next = selected.All(source => CurrentAssignment(source) is not null)
                            ? "Existing assignments are unchanged."
                            : "Try Observe activity or assign manually.";

                        SetAlert(_status, $"No clear load response from {label}. {next}", "warning");
                        return;
                    }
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

                    _progress.Value = watch.Elapsed.TotalSeconds;

                    _stage.Text = "Start and stop a workload twice";
                    _timing.Text = $"{Math.Max(0, ObservationSeconds - (int)watch.Elapsed.TotalSeconds)} seconds left";

                    UpdateReadings(_cards.SelectedIndex);

                    await Task.Delay(250, token);
                }
            }

            await ValidateAsync(token);
            _matches = [.. selected.Select(matcher.Match)];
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

            _cancel.IsVisible = _running.IsVisible = _method.IsVisible = false;
            _peaks.IsVisible = matcher.ElapsedSeconds > 0;
            _map.IsVisible = _ranges.IsVisible = _peaks.IsVisible;
            _monitors.IsVisible = _map.IsVisible && selected.Length > 1 && _matches.Length == 0;

            if (_matches.Length == 0)
            {
                var reason = _status.Content as string ?? "The check stopped before there were enough readings.";

                SetAlert(_status, null);
                ShowInterruption(reason);
            }
            else
            {
                _retry.IsVisible = true;
                _peaks.Text = "Peak readings shown · Each trace has its own scale";

                Review(active ? "Automatic" : "Observed");
            }

            ShowPair();
            _scroll.Offset = default;

            FitHeightAfterLayout(_scroll);
        }
    }

    private void ShowInterruption(string reason)
    {
        ShowOutcome(ConnectionOutcome.Incomplete, "Verification interrupted", reason);

        _refresh.IsVisible = _refreshNeeded;
        _close.IsVisible = _refreshNeeded;
        _retry.IsVisible = !_refreshNeeded;

        _review.IsVisible = true;

        if (_map.IsVisible)
        {
            _peaks.Text = "Partial readings only · Each trace has its own scale";
            if (_missingGpu is not null)
            {
                var missing = Array.IndexOf(_gpus, _missingGpu);
                var affected = Array.FindIndex(_selected, source => _previousGpu[source] == missing);

                if (affected >= 0)
                {
                    _monitors.SelectedIndex = affected;
                }
            }

            SelectPreviousGpu();
        }
        else
        {
            _review.Children.Add(ConnectionMap.InterruptedConnections(_selected.Select(source =>
            {
                var index = _previousGpu[source];
                var gpu = index < 0 ? null : HardwareAssociationsView.GpuLabel(_gpus[index], index);

                return (source, _labels[source], gpu, index >= 0 && _gpus[index] == _missingGpu);
            })));
        }

        var count = _selected.Length == 1 ? "1 connection" : $"{_selected.Length} connections";

        var note = _refreshNeeded
            ? "Refresh the device list before starting another check."
            : "Resolve the issue, then choose Check again.";

        _review.Children.Add(new StackPanel
        {
            Spacing = 5,
            Margin = new Thickness(0, _map.IsVisible ? 0 : 10, 0, 0),
            Children = { new TextBlock { Text = $"{count} selected · No changes applied", FontWeight = FontWeight.SemiBold }, Caption(note) }
        });
    }

    private void SelectPreviousGpu()
    {
        if (_monitors.SelectedIndex < 0)
        {
            return;
        }

        var index = _previousGpu[_selected[_monitors.SelectedIndex]];
        if (index >= 0)
        {
            _cards.SelectedIndex = index;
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
            _refreshNeeded = true;
            throw new InvalidOperationException("The monitoring service changed during the check.");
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
            _refreshNeeded = true;
            if (latest.Inventory.MachineId != _overview.Inventory.MachineId)
            {
                throw new InvalidOperationException("The monitored machine changed.");
            }

            _missingGpu = _gpus.FirstOrDefault(gpu => !latest.Inventory.Devices.Any(device =>
                device.HardwareId == gpu.HardwareId || device.DeviceId == gpu.DeviceId));

            if (_missingGpu is not null)
            {
                var index = Array.IndexOf(_gpus, _missingGpu);
                throw new InvalidOperationException($"{HardwareAssociationsView.GpuLabel(_missingGpu, index)} is no longer detected.");
            }

            throw new InvalidOperationException(latest.Settings.Revision != _overview.Settings.Revision
                ? "Saved connections changed during verification." : "The list of connected devices changed.");
        }

        return;

        static IEnumerable<(string, string, string?)> Keys(HardwareInventory inventory) =>
            inventory.Devices.Select(device => (device.PluginId, device.DeviceId, device.HardwareId)).Order();
    }

    private string? CurrentAssignment(MonitorSource source)
    {
        if (!_links.TryGetValue(source, out var link))
        {
            return _gpus.Length == 1 && _shell.AutomaticSources.Contains(source) ? "Automatic match to GPU 1 retained" : null;
        }

        var index = Array.FindIndex(_gpus, gpu => gpu.HardwareId == link.GpuId);
        return link.GpuId is not null && index >= 0 ? $"Still assigned to GPU {index + 1}" : null;
    }

    private async Task<bool> MeasureAsync(ConnectionMatcher matcher, int index, DateTimeOffset origin, CancellationToken token)
    {
        CheckSession(token);

        var gpu = _gpus[index];
        var offset = index * ConnectionMatcher.StageCount;
        var load = new IdentificationLoad(gpu.DeviceId);

        _cards.SelectedIndex = index;
        _stage.Text = "Preparing GPU…";
        _timing.Text = _gpus.Length > 1 ? $"GPU {index + 1} of {_gpus.Length}" : "";
        _duty.IsVisible = false;

#if TELEMETRY_DEBUG

        if (_api is Debugging.Api.DebugMonitoringApi simulation)
        {
            var second = matcher.ElapsedSeconds;
            for (var t = 0; !load.Complete; t++, second++)
            {
                CheckSession(token);

                var now = origin.AddSeconds(second);
                var snapshot = simulation.ProbeSnapshot(_overview.Inventory, gpu.DeviceId, second, load.TargetWatts == 0 ? 30 : load.TargetWatts, now);

                Record(snapshot, now, TimeSpan.FromSeconds(t));

                if (t % 4 == 0)
                {
                    await Task.Delay(30, token);
                }
            }

            return matcher.Responded(gpu.HardwareId!);
        }

#endif

        if (_shell.IsSimulation)
        {
            throw new InvalidOperationException("Physical GPU identification is unavailable in simulation.");
        }

        load.CheckPower(CheckReadings(), DateTimeOffset.UtcNow);

        using var probe = new IdentificationProbe(gpu.DeviceId);
        await probe.ReadyAsync(token);

        var watch = Stopwatch.StartNew();
        TimeSpan? finished = null;

        while (true)
        {
            CheckSession(token);
            if (!await PollAsync(token))
            {
                throw new InvalidOperationException("A GPU changed or stopped reporting. Check monitoring and retry.");
            }

            var snapshot = CheckReadings();
            var now = DateTimeOffset.UtcNow;
            var elapsed = watch.Elapsed;

            if (elapsed.TotalSeconds < 2)
            {
                load.CheckPower(snapshot, now);

                await probe.PulseAsync(0, token);
                continue;
            }

            var dutyPercent = Record(snapshot, now, elapsed);
            if (load.Complete)
            {
                finished ??= elapsed;
                if ((elapsed - finished.Value).TotalSeconds >= ConnectionMatcher.MaximumDelay)
                {
                    return matcher.Responded(gpu.HardwareId!);
                }

                _stage.Text = "Waiting for final connector readings";

                await probe.PulseAsync(0, token);
                continue;
            }

            await probe.PulseAsync(dutyPercent, token);
        }

        int Record(SensorSnapshot snapshot, DateTimeOffset now, TimeSpan elapsed)
        {
            var stage = load.Stage;
            var duty = load.Update(snapshot, now, elapsed);

            matcher.Add(snapshot, origin);

            if (stage != load.Stage)
            {
                matcher.RecordStage(gpu.HardwareId!, (int)(load.LastSample - origin).TotalSeconds);
            }

            var fraction = load.Complete ? 0 : Math.Min(1, load.HeldSeconds / ConnectionMatcher.StageSeconds(load.Stage));
            _progress.Value = offset + load.Stage + fraction;

            UpdateReadings(index);

            _duty.IsVisible = !_shell.IsSimulation;
            _duty.Text = $"Board power · {load.BoardWatts:0.#} W      Probe duty · {duty}%";

            if (!load.Complete)
            {
                _stage.Text = load.Stage switch
                {
                    0 => "Idle baseline",
                    4 => "Recovery",
                    _ when load.MeasuredTarget != load.TargetWatts => $"{load.MeasuredTarget} W measured · {load.TargetWatts} W target",
                    _ => $"{load.TargetWatts} W target"
                };

                var duration = ConnectionMatcher.StageSeconds(load.Stage);
                var time = load.Holding ? $"{Math.Min(duration, load.HeldSeconds):0.0} of {duration} s" : "Adjusting";

                _timing.Text = $"Step {load.Stage + 1} of {ConnectionMatcher.StageCount} · {time}";
            }
            else
            {
                _timing.Text = "";
            }

            return duty;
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

    private ConnectionOutcome Result(ConnectionMatch match)
    {
        if (match.GpuId is null)
        {
            return ConnectionOutcome.Unverified;
        }

        if (_links.TryGetValue(match.Source, out var saved))
        {
            return saved.GpuId == match.GpuId ? ConnectionOutcome.Verified : ConnectionOutcome.Conflict;
        }

        return _gpus.Length == 1 && _shell.AutomaticSources.Contains(match.Source)
            ? ConnectionOutcome.Verified : ConnectionOutcome.Suggested;
    }

    private void ShowOutcome(ConnectionOutcome outcome, string title, string description)
    {
        _header.IsVisible = false;
        _outcome.Child = ConnectionMap.Banner(outcome, title, description);
        _outcome.IsVisible = true;
    }

    private void Inspect(MonitorSource source)
    {
        if (_outcomes[source] == ConnectionOutcome.Unverified && _links.GetValueOrDefault(source)?.GpuId is { } id)
        {
            var assigned = Array.FindIndex(_gpus, gpu => gpu.HardwareId == id);
            if (assigned >= 0)
            {
                _cards.SelectedIndex = assigned;
            }
        }

        _monitors.SelectedIndex = Array.IndexOf(_selected, source);
    }

    private void Review(string method)
    {
        var multiple = _matches.Length > 1;
        var verified = 0;
        var unresolved = 0;

        foreach (var match in _matches)
        {
            var (source, gpuId, reason) = match;

            var name = _labels[source];
            var outcome = Result(match);
            _outcomes.Add(source, outcome);

            var saved = _links.GetValueOrDefault(source);
            var index = Array.FindIndex(_gpus, gpu => gpu.HardwareId == gpuId);
            var pair = $"{name} → GPU {index + 1}";

            string? detail = null;

            switch (outcome)
            {
                case ConnectionOutcome.Verified:
                    verified++;

                    if (!multiple)
                    {
                        ShowOutcome(outcome, "Connection verified", $"{name} matches GPU {index + 1}. Assignment unchanged.");
                    }
                    break;
                case ConnectionOutcome.Unverified:
                    unresolved++;

                    var assignment = CurrentAssignment(source);
                    detail = assignment is null ? reason : $"{reason} · {assignment}";

                    if (!multiple)
                    {
                        var retry = _matcher?.Current(source) is { Count: > 0 }
                            ? "Retry with a varying workload."
                            : "Check sensor readings and retry.";

                        ShowOutcome(outcome, "Connection not verified", $"{detail}. {retry}");
                    }
                    break;
                case ConnectionOutcome.Conflict:
                    unresolved++;

                    var previous = Array.FindIndex(_gpus, gpu => gpu.HardwareId == saved?.GpuId);
                    var prior = saved?.GpuId is null ? "Unused" : previous < 0 ? "Offline GPU" : $"GPU {previous + 1}";

                    detail = $"Currently assigned to {prior}. Readings match GPU {index + 1}.";

                    if (!multiple)
                    {
                        ShowOutcome(outcome, "Assignment mismatch", detail);
                    }
                    break;
                default:
                    if (!multiple)
                    {
                        ShowOutcome(outcome, "Suggested connection", "Select the match to review it before saving.");
                    }
                    break;
            }

            var optional = outcome == ConnectionOutcome.Verified && saved is null;
            Control label = DialogText(gpuId is null ? name : pair);

            if (optional || outcome is ConnectionOutcome.Suggested or ConnectionOutcome.Conflict)
            {
                var check = new CheckBox { Content = optional ? $"Keep {name} assigned to GPU 1" : pair, IsChecked = false };

                _results.Add((check, new(source, gpuId, method, default)));

                check.IsCheckedChanged += (_, _) =>
                {
                    _accept.IsEnabled = _results.Any(item => item.Check.IsChecked == true);
                    Inspect(source);
                };

                label = check;
            }

            if (multiple)
            {
                var inspect = ConnectionMap.ResultButton(outcome, () => Inspect(source));

                AutomationProperties.SetName(inspect, $"Show readings for {name}");
                ToolTip.SetTip(inspect, $"Show readings for {name}");

                _inspect.Add(inspect);

                label.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(inspect, 1);

                _review.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Children = { label, inspect }
                });

                if (detail is not null)
                {
                    _review.Children.Add(Caption(detail));
                }
            }
            else if (label is CheckBox)
            {
                _review.Children.Add(label);
            }
        }

        var attention = _selected.FirstOrDefault(source => _outcomes[source] is ConnectionOutcome.Conflict or ConnectionOutcome.Unverified);
        if (attention is not null)
        {
            Inspect(attention);
        }

        _review.IsVisible = _review.Children.Count > 0;
        _accept.IsVisible = _results.Count > 0;
        _accept.IsEnabled = false;

        if (multiple)
        {
            var total = _matches.Length;
            var suggested = total - verified - unresolved;

            if (verified == total)
            {
                ShowOutcome(ConnectionOutcome.Verified, $"All {total} connections verified", "All assignments match the readings. No changes needed.");
            }
            else if (unresolved > 0)
            {
                var title = unresolved == total ? "Connections not verified" : $"{unresolved} of {total} connections not verified";
                var counts = suggested > 0 ? $"{verified} verified · {suggested} suggested" : $"{verified} verified";

                ShowOutcome(ConnectionOutcome.Unverified, title, $"{counts} · Existing assignments are unchanged.");
            }
            else
            {
                var title = verified == 0 ? $"{total} suggested connections" : $"{verified} verified · {suggested} suggested";
                ShowOutcome(ConnectionOutcome.Suggested, title, "Select matches to review. Save on the previous page to apply them.");
            }
        }
    }
}
