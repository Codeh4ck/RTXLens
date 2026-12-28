using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    internal sealed partial class RemoteActionsWindow : LensWindow
    {
        private readonly FleetWorkstation _pc;
        private readonly string? _gpuId;
        private readonly string? _wireViewId;
        private readonly Func<Guid, WorkstationCommand, CancellationToken, Task<WorkstationResult>> _send;
        private readonly CancellationTokenSource _closed = new();
        private readonly StackPanel _content = new() { Spacing = 10, Margin = new Thickness(18) };
        private readonly ScrollViewer _scroll;
        private readonly WorkstationAction? _requested;

        private WorkstationOptions _options = new();
        private bool _busy;

        public RemoteActionsWindow(FleetWorkstation pc, string? gpuId, FleetSource? source,
            Func<Guid, WorkstationCommand, CancellationToken, Task<WorkstationResult>> send, WorkstationAction? requested = null)
        {
            _pc = pc;
            _gpuId = gpuId;
            _wireViewId = source is { PluginId: "wireview-pro2" } ? source.DeviceId : null;
            _send = send;
            _requested = requested;

            Title = "Remote actions · " + pc.Name;
            Width = 650;
            Height = 636;
            CanResize = CanMaximize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            Body = _scroll = Scroll(_content);

            Opened += async (_, _) => await LoadAsync();

            Closed += (_, _) =>
            {
                _closed.Cancel();
                _closed.Dispose();
            };
        }

        private void Page(string heading, params Control[] children)
        {
            _scroll.Offset = default;

            _content.Children.Clear();
            _content.Children.Add(Pair(Stack(Label(heading, 21), Caption($"{_pc.Name}   ·   {_pc.Host}")), Message("Remote PC", "info", true)));
            _content.Children.AddRange(children);

            FitPage();
        }

        private void FitPage() => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                _content.Measure(new Size(Width - 8, double.PositiveInfinity));
                Height = Math.Clamp(Math.Ceiling(_content.DesiredSize.Height) + 48, 265, 670);
            }
        }, DispatcherPriority.Loaded);

        private static Grid Footer(Control left, Control right)
        {
            left.HorizontalAlignment = HorizontalAlignment.Left;
            return Pair(left, right);
        }

        private async Task LoadAsync()
        {
            var result = await ExchangeAsync(new(Guid.NewGuid(), WorkstationAction.ReadOptions));

            if (result is { Outcome: CommandOutcome.Completed, Options: { } options })
            {
                if (_requested is { } requested)
                {
                    _options = options with
                    {
                        Gpus = [.. options.Gpus.Where(g => g.HardwareId == _gpuId || g.DeviceId == _gpuId)],
                        WireViews = [.. options.WireViews.Where(w => w.DeviceId == _wireViewId)]
                    };

                    OpenRequested(requested);
                }
                else
                {
                    _options = options;
                    Menu();
                }
            }
            else if (result is not null)
            {
                Outcome(result);
            }
        }

        private async Task<WorkstationResult?> ExchangeAsync(WorkstationCommand command)
        {
            if (_busy || _closed.IsCancellationRequested)
            {
                return null;
            }

            _busy = true;

            var loading = command.Action == WorkstationAction.ReadOptions;
            Page(loading ? "Checking available actions…" : "Waiting for the Agent…", new ProgressBar { IsIndeterminate = true });

            try
            {
                var response = await _send(_pc.LinkId, command, _closed.Token);
                return _closed.IsCancellationRequested ? null : response;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException
                                              or Client.Http.MonitoringApiException or System.Text.Json.JsonException or ObjectDisposedException)
            {
                return _closed.IsCancellationRequested
                    ? null
                    : new(command.Id, CommandOutcome.Unconfirmed, loading
                        ? "Could not load actions. Check the workstation connection."
                        : "No confirmation received. Check the workstation before retrying.");
            }
            finally
            {
                _busy = false;
            }
        }

        private void OpenRequested(WorkstationAction action)
        {
            if (_pc.Permissions.HasFlag(WorkstationCommand.Required(action)))
            {
                switch (action)
                {
                    case WorkstationAction.LimitPower when _options.Gpus is [var gpu] && gpu.Current > gpu.Minimum && gpu.Original is null:
                        Power(_options.Gpus, false);
                        return;
                    case WorkstationAction.RestorePower when _options.Gpus is [{ Original: not null }]:
                        Power(_options.Gpus, true);
                        return;
                    case WorkstationAction.ClearFaults when _options.WireViews.Length == 1:
                        Faults();
                        return;
                    case WorkstationAction.RunSafeguard when _options.Actions.Length > 0:
                        Safeguard();
                        return;
                    case WorkstationAction.SaveProfile when _options.Sources.Length > 0:
                        Profiles();
                        return;
                    case WorkstationAction.Shutdown:
                        ReviewShutdown();
                        return;
                }
            }

            Page("Action unavailable", Message("The Agent has no eligible target for this action. Check its permissions and device state."),
                Choice("Close", false, Close));
        }

        private void ReviewShutdown() =>
            Review(new(Guid.NewGuid(), WorkstationAction.Shutdown), "Shut down PC", _pc.Name,
                "Request immediate Windows shutdown. Unsaved work may be lost.", Menu);

        private void Menu()
        {
            if (_requested.HasValue)
            {
                Close();
                return;
            }

            var lower = _options.Gpus.Where(g => g.Current > g.Minimum && g.Original is null).ToArray();
            var restore = _options.Gpus.Where(g => g.Original.HasValue).ToArray();

            Page("Remote actions",
                Row(WorkstationAction.SaveProfile, "Warning profiles", "Create, edit or pause a profile", "Manage",
                    Profiles, _options.Sources.Length == 0 ? "No reporting pin sources" : null),
                Row(WorkstationAction.LimitPower, "Limit GPU power", "Set a lower driver limit", "Set limit",
                    () => Power(lower, false), lower.Length == 0 ? "No eligible GPU available" : null),
                Row(WorkstationAction.RestorePower, "Restore GPU power", "Return to the saved limit", "Restore",
                    () => Power(restore, true), restore.Length == 0 ? "No saved limit to restore" : null),
                Row(WorkstationAction.ClearFaults, "WireView faults", "Clear status and fault log on one device", "Clear faults",
                    Faults, _options.WireViews.Length == 0 ? "No identified WireView available" : null),
                Row(WorkstationAction.RunSafeguard, "Safeguard+", "Run an action approved on this PC", "Select action",
                    Safeguard, _options.Actions.Length == 0 ? "No actions approved by the Agent" : null),
                Row(WorkstationAction.Shutdown, "Shut down PC", "Windows shutdown · Unsaved work may be lost", "Shut down",
                    ReviewShutdown),
                Footer(ActionButton("Refresh actions", "refresh", LoadAsync), Choice("Close", false, Close)));
        }

        private Control Row(WorkstationAction action, string title, string detail, string text, Action open, string? reason = null)
        {
            if (!_pc.Permissions.HasFlag(WorkstationCommand.Required(action)))
            {
                reason = "Permission disabled on the Agent";
            }

            var button = Choice(text, false, open);
            button.IsEnabled = reason is null;
            button.MinWidth = 128;

            var labels = Stack(Label(title, 15), Caption(reason ?? detail));
            labels.Spacing = 4;

            return Surface(Pair(labels, button));
        }

        private static ComboBox Select(string[] items, int index = 0) => new()
        {
            ItemsSource = items, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = Math.Max(0, index)
        };

        private void Power(RemoteGpuLimit[] devices, bool restore)
        {
            var index = Array.FindIndex(devices, gpu => gpu.HardwareId == _gpuId || gpu.DeviceId == _gpuId);
            var selector = Select([.. devices.Select(gpu => $"{gpu.Name} · {gpu.DeviceId}")], index);

            if (index < 0 && (_gpuId is not null || devices.Length > 1))
            {
                selector.SelectedIndex = -1;
                selector.PlaceholderText = "Choose a GPU";
            }

            var edit = new ContentControl();
            var title = restore ? "Restore GPU power" : "Limit GPU power";
            var field = Setting("Graphics card", selector);

            selector.SelectionChanged += (_, _) =>
            {
                Update();
                FitPage();
            };

            Update();
            Page(title, field, edit);
            return;

            void Update()
            {
                if (selector.SelectedIndex < 0)
                {
                    edit.Content = Stack(Caption("Select an eligible GPU to review its limit."), Choice("Back", false, Menu));
                    return;
                }

                var gpu = devices[selector.SelectedIndex];
                var limit = Number(gpu.Minimum / 1000m, gpu.Current / 1000m, 1);

                limit.FormatString = "0.###";
                limit.Value = gpu.Minimum / 1000m;

                var error = Alert();

                edit.Content = Stack(Surface(Pair(Label("Current limit"), Label(Watts(gpu.Current), 18, "PrimaryBrush"))),
                    restore ? Surface(Pair(Label("Saved limit"), Label(Watts(gpu.Original!.Value), 18))) : Setting("New limit (W)", limit),
                    Caption(restore ? "Active local protection can block restoration." : "RTX Lens saves the original limit for manual restoration."),
                    error, Footer(Choice("Back", false, Menu), Choice("Review change", true, () =>
                    {
                        var mw = restore ? gpu.Original : limit.Value * 1000;
                        if (mw is not { } target || target != decimal.Truncate(target) || (!restore && (target < gpu.Minimum || target >= gpu.Current)))
                        {
                            SetAlert(error, "Enter a supported limit below the current value.", "error");
                            FitPage();
                            return;
                        }

                        var action = restore ? WorkstationAction.RestorePower : WorkstationAction.LimitPower;
                        Review(new(Guid.NewGuid(), action) { Target = gpu.HardwareId, Milliwatts = (uint)target, ExpectedLimit = gpu.Current },
                            title, $"{gpu.Name} · {gpu.DeviceId}", $"{Watts(gpu.Current)}  →  {Watts((uint)target)}",
                            () => Page(title, field, edit));
                    })));
            }

            static string Watts(uint mw) => $"{mw / 1000m:0.###} W";
        }

        private void Faults()
        {
            var devices = _options.WireViews;
            var index = Array.FindIndex(devices, d => d.DeviceId == _wireViewId);
            var select = Select([.. devices.Select(Description)], index);

            if (index < 0 && (_wireViewId is not null || devices.Length > 1))
            {
                select.SelectedIndex = -1;
                select.PlaceholderText = "Choose a WireView";
            }

            var review = Choice("Review change", true, () =>
            {
                var device = devices[select.SelectedIndex];
                Review(new(Guid.NewGuid(), WorkstationAction.ClearFaults) { Target = device.HardwareId },
                    "Clear faults", Description(device), "Erase fault status and log on this device.", Faults);
            });

            review.IsEnabled = select.SelectedIndex >= 0;
            select.SelectionChanged += (_, _) => review.IsEnabled = select.SelectedIndex >= 0;

            Page("Clear WireView faults", Setting("Device", select),
                Message("Clears the fault status and stored log. Inspect the connector before clearing."),
                Footer(Choice("Back", false, Menu), review));
            return;

            static string Description(RemoteWireView device) =>
                $"WireView Pro II · {device.DeviceId} · {device.HardwareId[^Math.Min(device.HardwareId.Length, 8)..]}";
        }

        private void Safeguard()
        {
            var back = Choice("Back", false, Menu);
            back.HorizontalAlignment = HorizontalAlignment.Left;

            Page("Safeguard+", back);

            foreach (var action in _options.Actions)
            {
                var target = $"Connector {action.Connector} · {action.DelayMs} ms · {action.Id.ToString("N")[..8]}";
                var reason = action.Simulation || _pc.Permissions.HasFlag(FleetPermissions.Shutdown | FleetPermissions.LimitPower)
                    ? null
                    : "Requires shutdown and power limit permissions";
                _content.Children.Add(Row(WorkstationAction.RunSafeguard, action.Name, target, "Review",
                    () => Review(new(Guid.NewGuid(), WorkstationAction.RunSafeguard) { Target = action.Id.ToString("N") },
                        action.Name, target,
                        action.Simulation
                            ? "Run the saved simulation."
                            : "Run the saved low power action and force shutdown. Unsaved work will be lost.", Safeguard), reason));
            }

            FitPage();
        }

        private void Review(WorkstationCommand command, string title, string target, string change, Action back) =>
            Page("Review remote action", Surface(Stack(Caption("Workstation"), Label(_pc.Name, 18, "PrimaryBrush"),
                    Caption("Action"), Label(title, 16), Caption("Target"), Label(target), Caption("Change"), DialogText(change))),
                Message("This will affect " + _pc.Name + "."),
                Footer(Choice("Back", false, back), CommitButton("Confirm action", async () =>
                {
                    if (await ExchangeAsync(command) is { } result)
                    {
                        Outcome(result);
                    }
                })));

        private void Outcome(WorkstationResult result)
        {
            var (heading, tone) = result.Outcome switch
            {
                CommandOutcome.Completed => ("Action completed", "success"),
                CommandOutcome.Requested => ("Request sent", "info"),
                CommandOutcome.Rejected => ("Action rejected", "error"),
                _ => ("Result unconfirmed", "warning")
            };

            Page(heading, Message(result.Message, tone), Footer(ActionButton("Refresh actions", "refresh", LoadAsync),
                Choice("Close", true, Close)));
        }
    }
}