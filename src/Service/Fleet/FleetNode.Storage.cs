using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    private FleetArchive? _archive;
    private FleetArchive Archive => _archive ?? throw new InvalidOperationException("Enable fleet manager storage first.");
    private DateTimeOffset _nextPrune;

    private DateTimeOffset Cutoff
    {
        get
        {
            var expiry = DateTimeOffset.UtcNow.AddDays(-_options.RetentionDays);
            return _archive is { } archive && archive.ClearedAt > expiry ? archive.ClearedAt : expiry;
        }
    }

    private void InitializeArchive(string path)
    {
        try
        {
            _archive = new FleetArchive(path, _ => _issue = "Fleet storage could not be updated. Check disk space and permissions.");

            PruneStorage();

            foreach (var peer in State.Agents.Where(p => p.Connection != FleetConnection.Pending))
            {
                var link = peer.LinkId;
                _archive.Forget(link, peer.Permissions);

                var report = new WorkstationReport
                {
                    Unconfirmed = _archive.RecoverInterrupted(link),
                    State = _archive.State(link),
                    LastReading = _archive.Reading(link),
                    History = _archive.Recent(link),
                    LastIncident = _archive.LatestStamp(link, "incident"),
                    LastReaction = _archive.LatestStamp(link, "reaction")
                };

                if (report.State is not null)
                {
                    report.StateReportedAt = _archive.LatestStamp(link, "state");
                }

                _reports[link] = report;

                if (report.LastReading is { } reading)
                {
                    _lastSeen[link] = reading.ObservedAt;
                }
            }

            _activity.AddRange(_archive.Activity().Where(item => _reports.ContainsKey(item.LinkId)));
        }
        catch
        {
            _receipts.Dispose();
            _archive?.Dispose();
            _identity.Dispose();

            throw;
        }
    }

    public void PruneStorage(int? retentionDays = null)
    {
        using (_fleetStateLock.EnterScope())
        {
            var now = DateTimeOffset.UtcNow;
            if (retentionDays is null && now < _nextPrune)
            {
                return;
            }

            _options = _options with { RetentionDays = retentionDays ?? _options.RetentionDays };

            var cutoff = Cutoff;
            _receipts.Prune(cutoff);

            if (_archive is null)
            {
                _nextPrune = now.AddHours(1);
                return;
            }

            _archive.Prune(cutoff);
            _activity.RemoveAll(item => item.Timestamp < cutoff);

            foreach (var (link, report) in _reports)
            {
                if (report.Unconfirmed?.Timestamp < cutoff)
                {
                    report.Unconfirmed = null;
                }

                foreach (var episode in report.Acknowledged.Keys)
                {
                    if (report.Acknowledged[episode])
                    {
                        report.Acknowledged[episode] = _archive.Acknowledged(link, episode);
                    }
                }

                report.History = [.. report.History.Where(i => (i.EndedAt ?? i.StartedAt) >= cutoff)];

                if (_lastSeen.TryGetValue(link, out var seen) && seen < cutoff)
                {
                    _lastSeen.Remove(link);
                }

                if (report.LastReading?.ObservedAt < cutoff)
                {
                    report.LastReading = null;
                }

                if (!_sessions.ContainsKey(link) && _archive.LatestStamp(link, "state") < cutoff)
                {
                    report.State = null;
                    report.StateReportedAt = null;
                }
            }

            _nextPrune = now.AddHours(1);
        }
    }

    public void ClearStorage()
    {
        using (_fleetStateLock.EnterScope())
        {
            var now = DateTimeOffset.UtcNow;

            Archive.Clear(now);

            _receipts.Prune(now);
            _activity.Clear();
            _lastSeen.Clear();

            foreach (var (link, report) in _reports)
            {
                report.History = [];
                report.Unconfirmed = report.Checking = null;
                report.Cursor = 0;
                report.CheckMore = false;
                report.Acknowledged.Clear();
                report.Missing.Clear();
                report.LastIncident = default;
                report.LastReaction = default;
                report.LastReading = null;
                report.LastSaved = now;

                report.Trend.Clear();

                if (!_sessions.ContainsKey(link))
                {
                    report.State = null;
                    report.StateReportedAt = null;
                }
            }
        }
    }

    public FleetPolicy SavePolicy(FleetPolicy policy)
    {
        using (_fleetStateLock.EnterScope())
        {
            if (policy.LinkId is { } link && Workstation(link).Connection == FleetConnection.Pending)
            {
                throw new ArgumentException("Choose an enrolled workstation.");
            }

            return Archive.SavePolicy(policy);
        }
    }

    public void DeletePolicy(Guid id)
    {
        using (_fleetStateLock.EnterScope())
        {
            Archive.DeletePolicy(id);
        }
    }

    public FleetGroup SaveGroup(FleetGroup group)
    {
        using (_fleetStateLock.EnterScope())
        {
            if (string.IsNullOrWhiteSpace(group.Name) || group.Members.IsDefault || group.Members.Any(id => Workstation(id).Connection == FleetConnection.Pending))
            {
                throw new ArgumentException("Choose a name and paired workstations.");
            }

            return Archive.SaveGroup(group);
        }
    }

    public void DeleteGroup(Guid id)
    {
        using (_fleetStateLock.EnterScope())
        {
            Archive.DeleteGroup(id);
        }
    }

    public FleetArchivePage Browse(FleetArchiveQuery query, CancellationToken token)
    {
        if (query.Links.IsDefault || query.GpuNumber is <= 0 or > 128 || query.From >= query.Until || query is { Newer: true, Anchor: null })
        {
            throw new ArgumentException("Invalid archive selection.");
        }

        FleetWorkstation[] stations;
        DateTimeOffset cutoff;

        using (_fleetStateLock.EnterScope())
        {
            var requested = query.Links.ToHashSet();

            stations = [.. Dashboard(null, null, liveOnly: true).Workstations.Where(pc => requested.Contains(pc.LinkId))];
            cutoff = Cutoff;
        }

        return Archive.Browse(query, stations, cutoff, token);
    }

    public FleetActivityPage ReadActivity(Guid link, long? before)
    {
        using (_fleetStateLock.EnterScope())
        {
            return Workstation(link).Connection == FleetConnection.Pending
                ? throw new ArgumentException("Finish pairing before requesting activity.")
                : Archive.Activities(link, before);
        }
    }

    public FleetHistoryPage ReadHistory(Guid link, long? before)
    {
        using (_fleetStateLock.EnterScope())
        {
            var peer = Workstation(link);

            if (!peer.Permissions.HasFlag(FleetPermissions.History) || peer.Connection == FleetConnection.Pending)
            {
                throw new ArgumentException("This workstation does not share history.");
            }

            return Archive.History(link, before);
        }
    }

    private void SaveCheckpoint(Guid link, WorkstationReport report, DateTimeOffset now)
    {
        if (report.LastReading is { } latest && latest.ObservedAt > report.LastSaved)
        {
            Archive.SaveReading(link, latest);
        }

        if (report.State is { } state && report.ReceivedAt > Cutoff)
        {
            Archive.SaveState(link, now, state);
        }

        report.LastSaved = now;
    }

    private void AcceptChanges(FleetPeer peer, WorkstationReport report, FleetSessionMessage message, DateTimeOffset now)
    {
        var link = peer.LinkId;
        var cutoff = Cutoff;

        if (message.Station is { } state)
        {
            if (!peer.Permissions.HasFlag(FleetPermissions.Monitor)
                || state is not
                {
                    Plugins.Length: <= 256, Devices.Length: <= 512, UnavailablePlugins.Length: <= 128, Protection.Length: <= 48,
                    HeldLimits.Length: <= 128
                }
                || (state.AppliedPolicy is { } applied
                    && (applied.Id == Guid.Empty || applied.Checksum is not { Length: 64 }
                                                 || applied.Settings is not { Length: <= 512 }
                                                 || applied.Settings.Any(s =>
                                                     s is not { Field: { Target: not null, Policy.Length: > 0 and <= 512, Name.Length: <= 512 } }
                                                     || !Enum.IsDefined(s.Field.Key)
                                                     || !Enum.IsDefined(s.Field.Mode)
                                                     || !PolicyField.For(s.Field.Key).Valid(s.Field.Value)
                                                     || !PolicyField.For(s.Field.Key).Valid(s.LocalValue ?? s.Field.Value))))
                || state.PolicyTargets is not { Length: <= 512 }
                || state.PolicyTargets.Any(t => t is not { Name.Length: > 0 and <= 512 } || t.Values.IsDefault ||
                                                t.Owner is { Length: > 512 } || t.ApprovedAction is { Length: > 512 } ||
                                                t.Values.Length > PolicyField.Fields.Length ||
                                                t.Values.DistinctBy(v => v.Key).Count() != t.Values.Length ||
                                                t.Values.Any(v =>
                                                    !Enum.IsDefined(v.Key) || !double.IsFinite(v.Value) ||
                                                    !FleetPolicyPreview.Supports(t, PolicyField.For(v.Key))))
                || state.Protection.Any(p => p is not { Profile.Length: > 0 })
                || state.Devices.Any(d => d is not { Name.Length: > 0, Plugin.Length: > 0, Id.Length: > 0, Connectors.Length: <= 128 }))
            {
                throw new InvalidDataException("Invalid fleet inventory.");
            }

            report.StateReportedAt = now;

            if (report.State is null || !FleetTelemetrySource.SameState(report.State, state))
            {
                report.State = state;
                Archive.SaveState(link, now, state);
            }
        }

        if (message.Reactions is { } reactions)
        {
            if (!peer.Permissions.HasFlag(FleetPermissions.Monitor)
                || reactions.Length > 24
                || reactions.Any(r => r is not { Description.Length: > 0 and <= 640 } || r.Timestamp > now.AddMinutes(5)))
            {
                throw new InvalidDataException("Invalid protection event.");
            }

            foreach (var reaction in reactions)
            {
                if (reaction.Timestamp <= cutoff || reaction.Timestamp < report.LastReaction)
                {
                    continue;
                }

                var item = new FleetActivity(link, reaction.Timestamp, reaction.Description) { Category = "Protection" };
                if (reaction.Timestamp == report.LastReaction && _activity.Contains(item))
                {
                    continue;
                }

                report.LastReaction = reaction.Timestamp;

                Archive.SaveReaction(item);
                AddActivity(item);
            }
        }

        if (message.History is not { Length: > 0 } page)
        {
            return;
        }

        var recent = report.History.ToDictionary(i => i.Id);
        foreach (var item in page)
        {
            var stamp = item.EndedAt ?? item.StartedAt;
            if (item.Id == Guid.Empty || stamp < item.StartedAt || stamp > now.AddMinutes(5))
            {
                throw new InvalidDataException("Invalid fleet incident.");
            }

            if (stamp <= cutoff || (recent.TryGetValue(item.Id, out var saved) && (saved == item || (saved.EndedAt is not null && item.EndedAt is null))))
            {
                continue;
            }

            recent[item.Id] = item;
            Archive.SaveIncident(link, item);

            if (stamp > report.LastIncident)
            {
                report.LastIncident = stamp;
            }
        }

        report.History = [.. recent.Values.OrderByDescending(i => i.EndedAt ?? i.StartedAt).Take(100)];
    }
}
