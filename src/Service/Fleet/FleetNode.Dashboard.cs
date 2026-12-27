using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    private readonly Dictionary<Guid, WorkstationReport> _reports = [];
    private readonly List<FleetActivity> _activity = [];

    private static readonly TimeSpan ReportLifetime = TimeSpan.FromSeconds(5);

    private sealed class WorkstationReport
    {
        public DateTimeOffset ReceivedAt { get; set; }
        public DateTimeOffset DetailsUntil { get; set; }
        public string? InspectionGpuId { get; set; }
        public FleetTelemetry? Latest { get; set; }
        public FleetStationState? State { get; set; }
        public FleetLastReading? LastReading { get; set; }
        public DateTimeOffset LastPulse { get; set; }
        public DateTimeOffset LastReaction { get; set; }
        public DateTimeOffset LastIncident { get; set; }
        public DateTimeOffset LastSaved { get; set; }
        public FleetIncident[] History { get; set; } = [];
        public Queue<double> Trend { get; } = new();
        public DateTimeOffset LastPoint { get; set; }
    }

    private void RecordActivity(Guid link, string description, string category = "Connection", string? gpuId = null)
    {
        var item = new FleetActivity(link, DateTimeOffset.UtcNow, description) { Category = category, GpuId = gpuId };

        _archive?.SaveActivity(item);
        AddActivity(item);
    }

    private void AddActivity(FleetActivity item)
    {
        var index = _activity.FindIndex(other => other.Timestamp <= item.Timestamp);
        _activity.Insert(index < 0 ? _activity.Count : index, item);

        if (_activity.Count > 200)
        {
            _activity.RemoveAt(200);
        }
    }

    private void BeginMonitoring(FleetPeer peer, FleetPermissions permissions)
    {
        var report = new WorkstationReport();
        if (peer.Permissions != permissions)
        {
            Archive.Forget(peer.LinkId, permissions);
            if (!permissions.HasFlag(FleetPermissions.Monitor))
            {
                _activity.Clear();
                _activity.AddRange(Archive.Activity().Where(item => _reports.ContainsKey(item.LinkId)));
            }
        }

        if (_reports.TryGetValue(peer.LinkId, out var previous))
        {
            if (permissions.HasFlag(FleetPermissions.History))
            {
                report.History = previous.History;
                report.LastIncident = previous.LastIncident;
            }

            if (permissions.HasFlag(FleetPermissions.Monitor))
            {
                report.State = previous.State;
                report.LastReading = previous.LastReading;
                report.LastReaction = previous.LastReaction;
            }
        }

        _reports[peer.LinkId] = report;
        RecordActivity(peer.LinkId, peer.Permissions == permissions ? "Connected" : "Connected · Permissions changed");
    }

    private void AcceptReport(FleetPeer peer, FleetSessionMessage message)
    {
        var permissions = peer.Permissions;
        var monitor = permissions.HasFlag(FleetPermissions.Monitor);
        var notifications = permissions.HasFlag(FleetPermissions.Notifications);
        var report = _reports[peer.LinkId];
        var now = DateTimeOffset.UtcNow;
        var sample = message.Telemetry;

        if (message.Permissions != permissions || (message.History is { } history &&
            (!permissions.HasFlag(FleetPermissions.History) || history.Length > 100 ||
             history.Any(i => i is not { Title.Length: > 0, Source.Length: > 0, Status.Length: > 0 }))))
        {
            throw new InvalidDataException("Invalid fleet history or permissions.");
        }

        if (sample is not null)
        {
            if (sample is not { Gpus.Length: <= 128, Warnings.Length: <= 256 }
                || sample.Gpus.Any(g => g is not { Id.Length: > 0, Name.Length: > 0 })
                || sample.Warnings.Any(w => w is not { Source.PluginId.Length: > 0, Source.DeviceId.Length: > 0, EpisodeId.Length: > 0, Title.Length: > 0 } || (w.Notify && !notifications))
                || sample.Inspection is { } inspection && inspection is not { GpuSensors.Length: <= 128 }
                || sample.Monitors is { Length: > 256 }
                || sample.Monitors?.Any(m => m is not { Source.PluginId.Length: > 0, Source.DeviceId.Length: > 0, Name.Length: > 0, Amps.Length: 6, Sensors.Length: <= 128 }) == true
                || (!monitor && (!notifications || sample.Inspection is not null || sample.HasUnassignedMonitors
                    || sample.Gpus.Length != 0 || sample.Monitors is not null || sample.Warnings.Any(w => !w.Notify))))
            {
                throw new InvalidDataException("Invalid fleet telemetry.");
            }
        }

        AcceptChanges(peer, report, message, now);
        if (message.Pulse)
        {
            report.LastPulse = now;
        }

        if (report.LastPulse != default && now - report.LastPulse >= FleetProtocol.Timeout)
        {
            throw new InvalidDataException("Fleet heartbeat expired.");
        }

        if (monitor && sample is { Gpus.Length: > 0 })
        {
            report.LastReading = new FleetLastReading(now, sample.Gpus);
            if (report.LastSaved == default || now - report.LastSaved >= FleetArchive.CheckpointInterval)
            {
                SaveCheckpoint(peer.LinkId, report, now);
            }
        }

        report.ReceivedAt = now;
        report.Latest = sample;

        if (sample?.BoardPower is not { } watts || !double.IsFinite(watts))
        {
            report.Trend.Clear();
        }
        else if (now - report.LastPoint >= TimeSpan.FromMilliseconds(950))
        {
            if (now - report.LastPoint > ReportLifetime)
            {
                report.Trend.Clear();
            }

            report.LastPoint = now;
            report.Trend.Enqueue(watts);

            if (report.Trend.Count > 60)
            {
                report.Trend.Dequeue();
            }
        }
    }

    public FleetDashboard Dashboard(Guid? details, string? gpuId, bool liveOnly)
    {
        using (_fleetStateLock.EnterScope())
        {
            var now = DateTimeOffset.UtcNow;
            var rows = new List<FleetWorkstation>();

            foreach (var peer in Status().Agents.Where(p => p.Connection != FleetConnection.Pending))
            {
                var report = _reports.GetValueOrDefault(peer.LinkId);
                var connected = peer.Connection == FleetConnection.Connected;
                var expanded = details == peer.LinkId && peer.Permissions.HasFlag(FleetPermissions.Monitor);

                if (expanded && connected && report is not null)
                {
                    report.DetailsUntil = now.AddSeconds(4);
                    report.InspectionGpuId = gpuId;
                }

                var sample = connected && report is not null && now - report.ReceivedAt < ReportLifetime ? report.Latest : null;
                if (sample is not null && (!expanded || sample.Inspection?.GpuId != gpuId)
                    && (sample.Monitors is not null || sample.Inspection is not null))
                {
                    sample = sample with { Monitors = null, Inspection = null };
                }

                rows.Add(new(peer.LinkId, peer.MachineId, peer.Name, peer.Host, peer.Connection,
                    peer.Permissions, peer.LastSeen, sample, sample is null || report is null ? [] : [.. report.Trend],
                    !liveOnly && peer.Permissions.HasFlag(FleetPermissions.History) ? report?.History ?? [] : [])
                {
                    State = report?.State,
                    LastReading = sample is null && peer.Permissions.HasFlag(FleetPermissions.Monitor) ? report?.LastReading : null
                });
            }

            return new(_name, [.. rows], liveOnly ? [] : [.. _activity])
            {
                Groups = Archive.Groups,
                RetentionDays = _options.RetentionDays,
                ArchiveChanges = Archive.Changes
            };
        }
    }
}
