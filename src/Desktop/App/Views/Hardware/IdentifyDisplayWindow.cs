using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RTXLens.App.ViewModels.Shell;
using RTXLens.App.Views.Shell;
using RTXLens.Client.Http;
using RTXLens.Contracts.Discovery;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Plugins.WireView.Contracts.Common;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Hardware;

internal sealed class IdentifyDisplayWindow : LensWindow
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StackPanel _rows = new() { Spacing = 12 };
    private readonly List<(DisplayIdentification Status, TextBlock Countdown)> _started = [];
    private readonly ContentControl _status = Alert();
    private readonly ScrollViewer _scroll;
    private readonly Button _stop;
    private readonly IMonitoringApi _api;

    private bool _working = true;
    private bool _stopping;

    private IdentifyDisplayWindow(IMonitoringApi api)
    {
        _api = api;

        Title = "Identify WireView";
        Width = 530;
        Height = 186;
        CanMaximize = false;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _stop = ActionButton("Restore now", "refresh", RestoreAsync);
        _stop.HorizontalAlignment = HorizontalAlignment.Right;
        _stop.Margin = new Thickness(0, 14, 0, 0);

        DockPanel.SetDock(_stop, Dock.Bottom);

        _scroll = Scroll(new StackPanel
        {
            Spacing = 14,
            Children = { Caption("Match each display to the device below. Original settings return automatically."), _rows, _status }
        });

        Body = new DockPanel { Margin = new Thickness(20), Children = { _stop, _scroll } };

        Closing += (sender, args) =>
        {
            if (_started.Count > 0 || _working)
            {
                args.Cancel = true;
                _ = RestoreAsync();
            }
        };

        _timer.Tick += async (_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var (status, countdown) in _started)
            {
                countdown.Text = $"{Math.Max(0, Math.Ceiling((status.ExpiresAt - now).TotalSeconds))} s";
            }

            if (!_working && _started.Count > 0 && _started.All(item => item.Status.ExpiresAt <= now))
            {
                await RestoreAsync();
            }
        };

        Closed += (_, _) => _timer.Stop();
    }

    public static async Task OpenAsync(Window owner, ShellViewModel shell, HardwareDevice[] devices)
    {
        var api = shell.Api;
        var rotate = new CheckBox { Content = "Rotate by 180° instead of changing colors", IsVisible = devices.Length == 1 };

        var message = shell.IsSimulation
            ? "Preview these displays in the local simulation."
            : "Change the selected displays for 15 seconds without saving to device memory. Keep the devices connected while the service restores their original appearance.";

        if (!await ConfirmAsync(owner, "Identify WireView", new StackPanel { Spacing = 12, Children = { DialogText(message), rotate } }, "Identify") || !ReferenceEquals(api, shell.Api))
        {
            return;
        }

        var window = new IdentifyDisplayWindow(api);

        window.Opened += async (_, _) =>
        {
            window._timer.Start();

            try
            {
                foreach (var device in devices)
                {
                    if (window._stopping || !ReferenceEquals(api, shell.Api))
                    {
                        break;
                    }

                    var request = new DisplayRequest(device.HardwareId!, window._started.Count, rotate.IsChecked == true);
                    var statuses = await api.IdentifyDisplayAsync(request, false, shell.StopToken);
                    var status = statuses.Single(item => item.HardwareId == request.HardwareId);
                    var countdown = Caption("15 s");

                    window._started.Add((status, countdown));

                    var deviceName = DialogText(device.DeviceId.ToUpperInvariant());
                    deviceName.VerticalAlignment = countdown.VerticalAlignment = VerticalAlignment.Center;

                    var row = Columns(deviceName, CueIndicator(status.Cue), countdown);
                    row.ColumnDefinitions[0].Width = new GridLength(2, GridUnitType.Star);
                    row.ColumnDefinitions[2].Width = GridLength.Auto;

                    window._rows.Children.Add(row);
                }
            }
            catch (Exception error)
            {
                SetAlert(window._status, error.Message + " Check Hardware associations for pending restorations.", "error");
            }
            finally
            {
                window._working = false;
                window.FitHeightAfterLayout(window._scroll);

                if (window._stopping)
                {
                    await window.RestoreAsync();
                }
            }
        };

        await window.ShowDialog(owner);

        if (ReferenceEquals(api, shell.Api) && !shell.StopToken.IsCancellationRequested)
        {
            await shell.RefreshAssociationStatusAsync(api);
        }
    }

    private static Control CueIndicator(string cue)
    {
        if (DisplayCue.GetColor(cue) is not { } color)
        {
            return DialogText(cue);
        }

        var swatch = new Border
        {
            Width = 84,
            Height = 24,
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(0x55FFFFFF),
            BorderThickness = new Thickness(1)
        };

        AutomationProperties.SetName(swatch, cue);
        ToolTip.SetTip(swatch, cue);

        return swatch;
    }

    private async Task RestoreAsync()
    {
        _stopping = true;

        if (_working)
        {
            return;
        }

        _working = true;

        _timer.Stop();
        _stop.IsEnabled = false;

        var failed = false;
        foreach (var (status, _) in _started)
        {
            try
            {
                await _api.IdentifyDisplayAsync(new(status.HardwareId, 0), true, CancellationToken.None);
            }
            catch (Exception error)
            {
                failed = true;

                SetAlert(_status, $"Restoration pending. {error.Message} Retry from Hardware associations.", "error");
                FitHeightAfterLayout(_scroll);
            }
        }

        _started.Clear();
        _working = false;

        if (!failed)
        {
            Close();
        }
    }
}
