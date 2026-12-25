using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;

namespace RTXLens.Presentation.Performance;

public sealed partial class PerformanceRecorder
{
    private HashSet<(string Device, string Connector)> _activeMsiConnectors = [];

    private void UpdateMsiConnectors(SensorSnapshot snapshot, DateTimeOffset now)
    {
        var settings = _settings.GetValueOrDefault(MsiIdentity.Id);

        if (settings is not { Enabled: true } || !snapshot.Plugins.Any(plugin => plugin is { PluginId: MsiIdentity.Id, State: PluginState.Ready }))
        {
            _activeMsiConnectors.Clear();
            return;
        }

        var connectors = snapshot.Sensors.Where(reading => reading is
            {
                Identity: { PluginId: MsiIdentity.Id, ConnectorId: not null, Metric: SensorMetric.Current,
                    Component: SensorComponent.PsuPin or SensorComponent.PsuConnector },
                Quality: ReadingQuality.Valid, Value: { } value
            }
            && double.IsFinite(value) && value >= 0 && reading.ObservedAt <= now
            && now - reading.ObservedAt <= TimeSpan.FromMilliseconds(settings.StaleAfterMs))
            .GroupBy(reading => (Device: reading.Identity.DeviceId, Connector: reading.Identity.ConnectorId!))
            .ToArray();

        var active = new HashSet<(string Device, string Connector)>();

        foreach (var device in connectors.GroupBy(connector => connector.Key.Device))
        {
            var loaded = device.Where(connector => connector.Any(reading => reading.Value > 0)).ToArray();

            active.UnionWith(loaded.Length > 0
                ? loaded.Select(connector => connector.Key)
                : device.Select(connector => connector.Key).Where(_activeMsiConnectors.Contains));
        }

        _activeMsiConnectors = active;
    }

    private bool IsActiveConnector(PerformanceTrace trace) => IsActiveConnector(trace.Identity);

    private bool IsActiveConnector(SensorIdentity identity) => identity.PluginId != MsiIdentity.Id
        || identity.ConnectorId is null
        || _activeMsiConnectors.Contains((identity.DeviceId, identity.ConnectorId));

    public void SelectMany(IEnumerable<string> keys, bool selected)
    {
        var changed = false;
        using (_recordingLock.EnterScope())
        {
            changed = keys
                .Distinct(StringComparer.Ordinal)
                .Aggregate(changed, (current, key) => current | SetSelection(key, selected));
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private bool SetSelection(string key, bool selected)
    {
        if (!_traces.TryGetValue(key, out var state))
        {
            return false;
        }

        var changed = SetSelected(state);
        if (state.Trace.IsFrameRate)
        {
            var companion = state.Trace.IsDesktopFrameRate ? PerformanceTrace.ForegroundFrameRateIdentity : PerformanceTrace.DesktopFrameRateIdentity;
            if (_traces.TryGetValue(companion.Key, out var linked))
            {
                changed |= SetSelected(linked);
            }
        }

        return changed;

        bool SetSelected(TraceState trace)
        {
            if (trace.Selected == selected)
            {
                return false;
            }

            if (!selected)
            {
                AddGap(trace);
            }
            else if (_recording && trace.Trace.IsFrameTime)
            {
                _framePacingFrom = _clock.GetUtcNow();
            }

            trace.Selected = selected;
            return true;
        }
    }
}
