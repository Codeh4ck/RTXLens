using Avalonia.Controls;
using RTXLens.Contracts.Fleet;
using RTXLens.WarningUI;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private readonly HashSet<(Guid Link, string Episode)> _acknowledging = [];
    private readonly HashSet<Guid> _testing = [];

    private (Guid Link, string Text)? _noticeError;
    private WarningPopup? _testPopup;
    private bool _showIssues;

    private static IEnumerable<string> Issues(FleetWorkstation pc)
    {
        if (pc.Connection != FleetConnection.Connected)
        {
            yield return $"{pc.Connection} · Live readings unavailable";
            yield break;
        }

        if (!pc.Permissions.HasFlag(FleetPermissions.Monitor))
        {
            yield break;
        }

        if (pc.Telemetry is not { } sample)
        {
            yield return pc.LastReading is null ? "Waiting for telemetry" : "Stale telemetry · Waiting for fresh readings";
            yield break;
        }

        foreach (var lost in pc.MissingDevices)
        {
            yield return lost;
        }

        if (sample.Gpus.Length == 0 && pc.MissingDevices.Length == 0)
        {
            yield return "No GPUs reporting";
        }

        foreach (var gpu in sample.Gpus.Where(g => g.Watts is null && g.CoreCelsius is null))
        {
            yield return $"{GpuName(pc, gpu.Id)} · Power and temperature unavailable";
        }

        if (pc.State is { } state)
        {
            foreach (var plugin in state.UnavailablePlugins)
            {
                yield return $"Plugin unavailable · {plugin}";
            }

            if (state.WarningStateUnavailable)
            {
                yield return "Protection status unavailable";
                yield break;
            }

            if (state.Protection.Length > 0 && !state.Protection.Any(profile => profile.Enabled))
            {
                yield return "All warning profiles disabled";
            }

            if (!state.NotificationsEnabled && pc.Permissions.HasFlag(FleetPermissions.Notifications))
            {
                yield return "Warning notifications disabled on agent";
            }
        }
    }

    private void MonitoringNotices(FleetWorkstation[] pcs, StackPanel body)
    {
        foreach (var pc in pcs)
        {
            if (Monitoring(pc) && pc.State?.ShutdownAt is { } shutdown)
            {
                var countdown = Live(() =>
                {
                    var remaining = shutdown - DateTimeOffset.UtcNow;
                    return remaining <= TimeSpan.Zero ? "Awaiting confirmation" : $"{(int)remaining.TotalMinutes}:{remaining.Seconds:00}";
                }, 18, "ErrorBrush");

                var controls = Flow(countdown);
                if (SelectedLink is null)
                {
                    controls.Children.Add(IconChoice("View PC", "Next", false, () => Inspect(pc.LinkId, null)));
                }

                body.Children.Add(Band(Pair(IconTitle("Warning", pc.Name + " · Shutdown pending", "ErrorBrush"), controls), 9, "ErrorSurfaceBrush"));
            }
        }

        var issues = pcs
            .SelectMany(pc => Issues(pc).Select(issue => (pc, issue)))
            .ToArray();

        if (issues.Length > 0)
        {
            body.Children.Add(Band(Pair(IconTitle("Protection", $"Monitoring issues · {issues.Length}", "WarningBrush"),
                Choice(_showIssues ? "Hide details" : "Show details", false, () =>
                {
                    _showIssues = !_showIssues;
                    Render();
                })), 8));

            if (_showIssues)
            {
                foreach (var group in issues.GroupBy(entry => entry.pc))
                {
                    var info = Tight(Label(group.Key.Name), Caption(string.Join("   ·   ", group.Select(entry => entry.issue))));

                    body.Children.Add(Band(SelectedLink.HasValue ? info :
                        Pair(info, IconChoice("View PC", "Next", false, () => Inspect(group.Key.LinkId, null))), 8, "InsetBrush"));
                }
            }
        }

        foreach (var pc in pcs)
        {
            if (pc.UnconfirmedCommand is { Command: { } trace } item)
            {
                var name = item.GpuId is null ? pc.Name : $"{pc.Name} · {GpuName(pc, item.GpuId)}";

                body.Children.Add(Band(Pair(Tight(Label(name), Label($"{item.Description} · Unconfirmed", 13, "WarningBrush")),
                    IconChoice("Command details", "Next", false, () => ShowCommand(pc, trace))), 8, "InsetBrush"));
            }
        }

        if (_noticeError is { } error && pcs.Any(pc => pc.LinkId == error.Link))
        {
            body.Children.Add(Band(Message(error.Text, "error")));
        }
    }

    private async Task AcknowledgeAsync(FleetWorkstation pc, FleetWarning warning)
    {
        var key = (pc.LinkId, warning.EpisodeId);
        if (!_acknowledging.Add(key))
        {
            return;
        }

        _noticeError = null;
        RenderResults();

        try
        {
            await _api.AcknowledgeFleetWarningAsync(pc.LinkId, warning.EpisodeId, _stopToken);
        }
        catch (Exception error) when (IsFleetRequestError(error))
        {
            _noticeError = (pc.LinkId, $"Could not acknowledge {pc.Name} · {warning.Title}. Check the active warnings.");
        }
        finally
        {
            _acknowledging.Remove(key);

            if (_tab == SectionTab.Warnings)
            {
                RenderResults();
            }
        }
    }

    private Button TestNotification(FleetWorkstation pc)
    {
        var button = IconChoice("Send test", "Bell", false, () => _ = SendTestAsync(pc));

        ToolTip.SetTip(button, "Ask this workstation to send a test notification to this manager.");
        button.IsEnabled = pc is { Connection: FleetConnection.Connected, Telemetry: not null } && !_testing.Contains(pc.LinkId);

        return button;
    }

    private async Task SendTestAsync(FleetWorkstation pc)
    {
        if (!_testing.Add(pc.LinkId))
        {
            return;
        }

        _noticeError = null;
        Render();

        try
        {
            var response = await _send(pc.LinkId, new(Guid.NewGuid(), WorkstationAction.SendTest), _stopToken);

            if (response.Outcome != CommandOutcome.Completed)
            {
                _noticeError = (pc.LinkId, $"{pc.Name} · {response.Message}");
            }
            else if (TopLevel.GetTopLevel(this) is Window owner && !_stopToken.IsCancellationRequested)
            {
                _testPopup?.Close();

                _testPopup = new WarningPopup();
                _testPopup.ShowTestNotification("Fleet · " + pc.Name);

                _testPopup.Closed += (_, _) => _testPopup = null;

                _testPopup.Show(owner);
            }
        }
        catch (Exception error) when (IsFleetRequestError(error))
        {
            _noticeError = (pc.LinkId, $"No confirmation from {pc.Name}. Check Activity before trying again.");
        }
        finally
        {
            _testing.Remove(pc.LinkId);
            Render();
        }
    }
}
