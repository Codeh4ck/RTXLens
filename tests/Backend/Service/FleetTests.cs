using System.Net;
using System.Text.Json;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using RTXLens.Core.Diagnostics;
using System.Net.Sockets;
using RTXLens.Client.Http;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Warnings;
using RTXLens.Service.Fleet;
using RTXLens.Service.Services;
using RTXLens.Tests.TestDoubles;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.Tests.Service;

internal static class FleetTests
{
    private static SensorSnapshot Sample(DateTimeOffset now)
    {
        return new(1, 1, now,
        [
            new(new("generic-nvidia", "card1", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 200, now),
            new(new("generic-nvidia", "card1", SensorComponent.GpuMemory, SensorMetric.Temperature), SensorUnit.Celsius, 94, now),
            new(new("generic-nvidia", "card1", SensorComponent.GpuCore, SensorMetric.Utilization), SensorUnit.Percent, 72, now),
            new(new("asus-astral", "card1", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 190, now),
            new(new("generic-nvidia", "card2", SensorComponent.GpuBoard, SensorMetric.Power), SensorUnit.Watts, 250, now),
            new(new("wireview-pro2", "wire", SensorComponent.GpuPin, SensorMetric.Current, 1), SensorUnit.Amperes, 9.4, now),
            new(new("wireview-pro2", "wire", SensorComponent.GpuPin, SensorMetric.Current, 2), SensorUnit.Amperes, 7, now.AddMinutes(-1))
        ], [], [])
        {
            Warnings = new("test", 1, true,
                [new("id", "wireview-pro2", "wire", "pin", "Pin current", "P1", WarningPhase.Active, "11111111111111111111111111111111", now, new(), 1, now)
                {
                    Thresholds = [new("Current", SensorUnit.Amperes, 9, 9.4, true) { Pin = 1 }]
                }]),
            AdditionalSensors = [new(new("msi-psu", "psu", SensorComponent.PsuPin, SensorMetric.Current, 1, "2"), SensorUnit.Amperes, 5, now)]
        };
    }

    public static void BoundsAndClearsFleetArchive()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        TestAssert.Throws<ArgumentException>(() => new FleetManagementOptions { RetentionDays = 0 }.ValidateNetwork());
        TestAssert.Throws<ArgumentException>(() => new FleetManagementOptions { RetentionDays = 366 }.ValidateNetwork());
        var file = Path.Combine(Path.GetTempPath(), $"rtxlens-{Guid.NewGuid():N}.sqlite");
        var link = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var state = new FleetStationState([new("gpu", "one", "Astral", [])], [], 42, true, [], [], null);
        try
        {
            using (var archive = new FleetArchive(file, error => throw error))
            {
                archive.SaveState(link, now, state);
                archive.SaveReading(link, new(now, [new("one", "Astral", 50, 37)]));
                archive.SaveActivity(new(link, now, "Connected"));
                archive.SaveActivity(new(link, now.AddDays(-31), "Old"));
                var active = new FleetIncident(Guid.NewGuid(), "Hot", "GPU", now.AddMinutes(-2), null, "Active");
                archive.SaveIncident(link, active);
                archive.SaveIncident(link, active with { EndedAt = now, Status = "Cleared" });
                for (var i = 0; i < 204; i++)
                {
                    archive.SaveIncident(link, active with { Id = Guid.NewGuid(), StartedAt = now.AddSeconds(-i) });
                }
            }

            using (var archive = new FleetArchive(file, error => throw error))
            {
                archive.Prune(now.AddDays(-30));
                TestAssert.Equal("Connected", archive.Activity().Single().Description);
                TestAssert.True(FleetTelemetrySource.SameState(state, archive.State(link)!), "Lost inventory after restart.");
                TestAssert.Equal(50d, archive.Reading(link)!.Gpus.Single().Watts!.Value);
                var first = archive.History(link);
                var second = archive.History(link, first.Next);
                var third = archive.History(link, second.Next);
                var items = first.Items.Concat(second.Items).Concat(third.Items).ToArray();
                TestAssert.Equal(205, items.Select(i => i.Id).Distinct().Count());
                TestAssert.Equal(1, items.Count(i => i.Status == "Cleared"));
                TestAssert.True(third.Next is null, "Unexpected extra page.");
                TestAssert.Equal(100, archive.Recent(link).Length);
                var other = Guid.NewGuid();
                var group = archive.SaveGroup(new(Guid.Empty, " Studio ", [link, other, link]));
                TestAssert.Equal(2, group.Members.Length);
                TestAssert.Throws<ArgumentException>(() => archive.SaveGroup(new(Guid.Empty, "STUDIO", [])));
                archive.SaveGroup(new(Guid.Empty, "Shared", [link]));
                var shared = new FleetWorkstation(link, Guid.NewGuid(), "PC", "host", FleetConnection.Offline,
                    FleetPermissions.All, now, null, [], []) { LastReading = archive.Reading(link) };
                var secondPc = shared with { LinkId = other, LastReading = new(now, [new("gpu", "Card", 99, 65) { DeviceId = "slot" }]) };
                var query = new FleetArchiveQuery(false, [link, other]);
                FleetArchivePage Browse(FleetArchiveQuery selection) => archive.Browse(selection, [shared, secondPc], now.AddDays(-30), default);
                var incident = new FleetIncident(Guid.NewGuid(), "Hot", "GPU", now.AddMinutes(-11), now, "Cleared")
                {
                    GpuDeviceId = "slot", Evidence = new(SensorUnit.Celsius, 80, 85, false, 0, false)
                };
                archive.SaveIncident(other, incident);
                var all = Browse(query);
                TestAssert.Equal(206, all.Total);
                TestAssert.Equal(FleetArchiveQuery.PageSize, all.Items.Length);
                var results = all.Items.ToList();
                var older = Browse(query with { Anchor = all.Items[^1].Cursor });
                var newer = Browse(query with { Anchor = older.Items[0].Cursor, Newer = true });
                TestAssert.True(newer.Items.SequenceEqual(all.Items), "Paging backwards did not restore the initial page.");
                while (results.Count < all.Total)
                {
                    var next = Browse(query with { Anchor = results[^1].Cursor });
                    TestAssert.Equal(results.Count, next.Offset);
                    TestAssert.True(next.Items.Length > 0, "Missing archive rows.");
                    results.AddRange(next.Items);
                }
                TestAssert.Equal(206, results.Select(r => r.Incident!.Id).Distinct().Count());
                TestAssert.Equal(incident.Id, results[^1].Incident!.Id);
                TestAssert.Equal(incident.Id, Browse(query with { GpuNumber = 1, Category = "Temperature", Status = "Cleared" }).Items.Single().Incident!.Id);
                TestAssert.Equal(0, Browse(query with { GpuNumber = 2 }).Total);
                TestAssert.Equal(1, Browse(query with { Until = now.AddMinutes(-10) }).Total);
                TestAssert.Equal(2, Browse(query with { Activity = true, Category = "Incident", From = now.AddMinutes(-1) }).Total);
                TestAssert.Equal(0, archive.Browse(query, [shared with { Permissions = FleetPermissions.Monitor }], default, default).Total);
                for (var i = 0; i < 215; i++)
                {
                    archive.SaveActivity(new(other, now, $"Event {i}"));
                }
                var events = Browse(query with { Activity = true, Category = "Connection" });
                TestAssert.Equal(216, events.Total);
                TestAssert.Equal(1, Browse(query with { Activity = true, Status = "Connected" }).Total);
                TestAssert.Equal(1, Browse(query with { IncidentId = incident.Id }).Total);
                archive.SaveActivity(new FleetActivity(other, now, "Limit power · Completed") { Category = "Command", GpuId = "gpu" });
                TestAssert.Equal(1, Browse(query with { Activity = true, Status = "Completed", GpuNumber = 1 }).Total);
                archive.Forget(other);
                TestAssert.True(archive.Groups.All(g => g.Members.SequenceEqual([link])), "Unpaired PC remains in a group.");
                archive.Forget(link, FleetPermissions.Monitor);
                TestAssert.Equal(0, archive.History(link).Items.Length);
                archive.SaveActivity(new(link, now, "Pending"));
                archive.Clear(now);
            }

            using (var archive = new FleetArchive(file, error => throw error))
            {
                TestAssert.Equal(now, archive.ClearedAt);
                TestAssert.Equal(2, archive.Groups.Length);
                var group = archive.Groups.Single(g => g.Name == "Studio");
                archive.DeleteGroup(group.Id);
                TestAssert.Equal("Shared", archive.Groups.Single().Name);
                TestAssert.True(archive.State(link) is null && archive.Reading(link) is null && archive.Activity().Count == 0,
                    "Clearing must discard queued writes and survive a restart.");
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static void ResolvesFleetPolicies()
    {
        var permissionJson = RTXLens.Service.AppJsonContext.Default.FleetPermissions;
        var fullAccess = JsonSerializer.Deserialize("\"All\"", permissionJson);
        TestAssert.True(Enum.GetValues<FleetPermissions>().All(grant => fullAccess.HasFlag(grant)), "All must include policy permissions.");
        TestAssert.Equal(FleetPermissions.Monitor | FleetPermissions.Shutdown, JsonSerializer.Deserialize("\"Monitor, Shutdown\"", permissionJson));
        var link = Guid.NewGuid();
        var gpu = new PolicyTarget("generic-nvidia", "GPU-A", null, "GPU-A", "Card A", "NVIDIA GeForce RTX 5090", true,
            [new(PolicySetting.Core, 85)]);
        var wire = new PolicyTarget("wireview-pro2", "WW", null, "GPU-B", "WireView", "Gigabyte RTX 5090", false, []);
        var psu = new PolicyTarget("msi-psu", "PSU", "2", "GPU-A", "MSI", gpu.Model, true, []);
        var pc = new FleetWorkstation(link, Guid.NewGuid(), "Render", "host", FleetConnection.Connected,
            FleetPermissions.All, DateTimeOffset.UtcNow, new([], [], null), [], [])
        {
            State = new([], [], 1, true, [], [], null) { PolicyTargets = [gpu, wire, psu] }
        };
        FleetGroup a = new(Guid.NewGuid(), "A", [link]), b = new(Guid.NewGuid(), "B", [link]);
        var fleet = new FleetDashboard("Manager", [pc], []) { Groups = [a, b] };
        var baseline = new FleetPolicy { Name = "Fleet", Id = Guid.NewGuid(), Mode = PolicyMode.Enforced,
            Settings = [new(PolicySetting.Core, 84)] };
        var first = baseline with { Name = "A", Id = Guid.NewGuid(), GroupId = a.Id, Settings = [new(PolicySetting.Core, 80)] };
        var second = first with { Name = "B", Id = Guid.NewGuid(), GroupId = b.Id, Settings = [new(PolicySetting.Core, 75)] };
        var local = baseline with { Name = "GPU", Id = Guid.NewGuid(), LinkId = link, GpuId = "GPU-A",
            Mode = PolicyMode.Managed, Settings = [new(PolicySetting.Core, 72, true)] };
        FleetPolicyPreview Preview(params FleetPolicy[] policies) => FleetPolicyPreview.Evaluate(fleet with { Policies = policies });
        var mixed = fleet with
        {
            Workstations =
            [
                pc,
                pc with { LinkId = Guid.NewGuid(), Connection = FleetConnection.Offline, Telemetry = null },
                pc with { LinkId = Guid.NewGuid(), State = pc.State with { PolicyTargets = [gpu with { Model = "RTX 4080" }] } },
                pc with { LinkId = Guid.NewGuid(), Permissions = FleetPermissions.Monitor },
                pc with { LinkId = Guid.NewGuid(), Telemetry = new([new("GPU-A", "5090", 350, 88)], [], null) }
            ],
            Policies = [baseline with { Model = "RTX 5090" }]
        };
        var plans = DeploymentPreview.Review(mixed);
        TestAssert.True(plans.Length == 5 && plans[0].Blocker is null && plans[1] is { Offline: true, Blocker: null } &&
            plans[2].Blocker is not null && plans[3].Blocker is not null && plans[4].Risk is not null, "Incorrect deployment eligibility.");
        var frozen = plans[0].Changes;
        TestAssert.True(FleetNode.DeploymentChecksum(frozen) != FleetNode.DeploymentChecksum([frozen[0] with { Value = 80 }]),
            "Changing a deployed limit left the checksum unchanged.");
        var conflict = Preview(baseline, first, second);
        var row = conflict.Decisions.Single();
        TestAssert.True(DeploymentPreview.Review(fleet with { Policies = [first, second] }).Single().Blocker is not null,
            "An equal-priority conflict was eligible to deploy.");
        TestAssert.True(conflict.Blocked(link) && row.Conflict && row.Current?.Value == 85 && row.Proposed() is null,
            "Equal-priority settings must block the PC and preserve the current reading.");
        TestAssert.True(Preview(second, first, baseline).Decisions.Single().Conflict, "Order chose a winner.");
        TestAssert.False(Preview(second with { Settings = first.Settings }, first).Decisions.Single().Conflict, "Equal values conflicted.");
        TestAssert.Equal("Overridden", row.Status(row.Candidates.First()));
        var resolved = Preview(first, second, baseline, local).Decisions.Single();
        TestAssert.True(resolved.Proposed() == 72 && resolved.Proposed(70) == 70 && resolved.Proposed(200) == 72, "Local override handling failed.");
        TestAssert.True(Preview(first, baseline).Decisions.Single().Proposed(65) == 80, "Overrode enforced policy.");
        TestAssert.True(Preview(first with { Mode = PolicyMode.MonitorOnly }).Decisions.Single().Proposed() is null, "Monitor-only wrote a value.");
        var pins = baseline with { Hardware = PolicyHardware.PerPin, Model = "RTX 5090", Settings = [new(PolicySetting.Current, 9.4)] };
        TestAssert.Equal(2, Preview(pins).Decisions.Length);
        TestAssert.Equal(psu, Preview(pins with { Hardware = PolicyHardware.Astral }).Decisions.Single().Target);
        TestAssert.Equal(wire, Preview(pins with { Hardware = PolicyHardware.WireView }).Decisions.Single().Target);
        TestAssert.Equal(1, Preview(pins with { Hardware = PolicyHardware.Msi, Connector = "1" }).Unmatched.Length);
        TestAssert.Equal(0, Preview(pins with { Model = "509" }).Decisions.Length);
        TestAssert.Throws<ArgumentException>(() => (pins with { Settings = [new(PolicySetting.StreamInterval, 500)] }).Validate());
        TestAssert.Throws<ArgumentException>(() => (pins with { Settings = [new(PolicySetting.Current, double.NaN)] }).Validate());
        TestAssert.Throws<ArgumentException>(() => (pins with { Settings = [new(PolicySetting.ShutdownEnabled, 1)] }).Validate());
        foreach (var field in PolicyField.Fields)
        {
            TestAssert.Equal(field, PolicyField.For(field.Key));
            TestAssert.True(field.Valid(field.Default), "Invalid policy default.");
        }
        var reaction = pins with { Hardware = PolicyHardware.WireView, Model = null,
            Settings = [new(PolicySetting.ShutdownEnabled, 1), new(PolicySetting.ShutdownDelay, 30)] };
        reaction.Validate();
        var json = RTXLens.Service.AppJsonContext.Default.FleetPolicy;
        var template = JsonSerializer.Deserialize(JsonSerializer.Serialize(local.AsTemplate(), json), json)!;
        template.Validate();
        TestAssert.True(template.Id == Guid.Empty && template.LinkId is null && template.GpuId is null &&
            template.Mode == PolicyMode.Managed && template.Settings.SequenceEqual(local.Settings), "Template lost overrides or retained local IDs.");
        var safeguard = pins with { Hardware = PolicyHardware.Msi, Connector = "2", Settings = [new(PolicySetting.Safeguard, 1)] };
        TestAssert.True(Preview(safeguard).Blocked(link), "Unapproved Safeguard+ action allowed.");
        fleet = fleet with { Workstations = [pc with { State = pc.State with { PolicyTargets = [psu with { ApprovedAction = "Protect" }] } }] };
        TestAssert.False(Preview(safeguard).Blocked(link), "Approved Safeguard+ action did not match.");
        fleet = fleet with { Workstations = [pc with { Permissions = FleetPermissions.Monitor | FleetPermissions.Shutdown | FleetPermissions.EnforcePolicies }] };
        TestAssert.True(Preview(reaction).Blocked(link), "Immediate shutdown permission authorized a persistent reaction.");
        fleet = fleet with { Workstations = [pc with { Telemetry = null }] };
        TestAssert.True(Preview(local).Blocked(link), "Stale PC appeared live.");
        fleet = fleet with { Workstations = [pc with { State = pc.State with { PolicyTargets = [wire with { GpuId = null }] } }] };
        TestAssert.True(Preview(reaction).Blocked(link), "Unassociated source allowed a reaction.");
    }

    public static void ProjectsAuthorizedFleetTelemetry()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = Sample(now);
        var machine = Guid.NewGuid();
        var inventory = new HardwareInventory(machine, "pc", [
            new("generic-nvidia", "card1", "Astral", "A", []) { AdditionalPlugins = ["asus-astral"] }, new("generic-nvidia", "card2", "Astral", "B", []),
            new("wireview-pro2", "wire", "WireView", "W", []), new("msi-psu", "psu", "MSI", "P", []) { Connectors = ["1", "2"] }], []);
        var overview = new AssociationOverview(inventory, new(machine, 1, [
            new(new("wireview-pro2", "W", null), "B", "Manual", now),
            new(new("msi-psu", "P", "2"), "A", "Manual", now)], [new("B", "Render")]), []);
        var inputs = new FleetTelemetrySource.StationInputs(overview, null, false, [], [], 0, 1, true, new ServiceConfiguration());
        var action = new ApprovedSafeguard(Guid.NewGuid(), "Protect", 2, 0, false);
        inputs = inputs with
        {
            Profiles = [
                new() { Id = "automatic-msi", Name = "Default", PluginId = "msi-psu" },
                new() { Id = "output", Name = "Specific", PluginId = "msi-psu", ConnectorId = "2" },
                new() { Id = "astral", Name = "Card", PluginId = "asus-astral" }
            ],
            AstralDefaults = new Dictionary<string, ConnectorWarningLimits> { ["card1"] = ConnectorWarningLimits.From(SettingsProfile.Rtx5080) }
        };
        var targets = FleetTelemetrySource.PolicyTargets(inputs, [action]);
        TestAssert.True(targets.Single(t => t.Connector == "2") is { Owner: "Specific", Ambiguous: false } output &&
            output.Values.Single(v => v.Key == PolicySetting.Current).Value == 9.2 &&
            targets.Single(t => t.Connector == "1").Owner == "Default" &&
            targets.Single(t => t.Plugin == "asus-astral").Values.Single(v => v.Key == PolicySetting.Current).Value == 6,
            "Agent did not resolve inherited thresholds per output and model.");
        TestAssert.True(targets.Single(t => t.Plugin == "asus-astral").GpuId == "A" &&
            targets.Single(t => t.Plugin == "wireview-pro2").GpuId == "B" &&
            targets.Single(t => t.Connector == "2") is { GpuId: "A", ApprovedAction: "Protect" } &&
            targets.Single(t => t.Connector == "1") is { GpuId: null, ApprovedAction: null }, "Agent mixed GPU or PSU assignments.");
        TestAssert.True(FleetTelemetrySource.PolicyTargets(inputs, [action, action with { Id = Guid.NewGuid() }])
            .All(t => t.ApprovedAction is null), "Agent chose between multiple approved actions.");
        var gpu = targets.First(t => t.Device == "A" && t.Plugin == "generic-nvidia");
        var change = new DeploymentField(DeploymentTarget.From(gpu), "Card", PolicySetting.Memory, 95, 90,
            "Protection", PolicyMode.Enforced, false);
        var row = new WorkstationDeployment(Guid.NewGuid(), Guid.NewGuid(), "Render", "Protection", now, now,
            [change], FleetNode.DeploymentChecksum([change]), DeploymentStatus.Pending, "");
        var policy = new AgentPolicy(row.LinkId, "Office", row.Id, row.Checksum, now,
            [new(change, "card1", null, 95)], [], [change]);
        inputs.Settings!.Plugins["generic-nvidia"] = new();
        TestAssert.True(WorkstationActions.CheckReadings(row, policy, inputs, sample, now).Count == 1, "Hot GPU risk missing.");
        TestAssert.Throws<ArgumentException>(() => WorkstationActions.CheckReadings(row, policy, inputs, sample, now.AddSeconds(6)));
        var setting = new InstalledSetting(new(new("msi-psu", "P", "2", "A"), "Output", PolicySetting.Safeguard,
            0, 1, "Protection", PolicyMode.Enforced, false, "output", action.Id), "psu", "output", 0, Binding: action.Id);
        var protection = policy with { Settings = [setting] };
        var active = sample.Warnings!.States[0] with { PluginId = "msi-psu", DeviceId = "psu", ConnectorId = "2", ProfileId = "output" };
        TestAssert.Equal(1, FleetNode.ActiveBindings(protection, [active]).Count());
        TestAssert.False(FleetNode.ActiveBindings(protection, [active with { ConnectorId = "1" },
            active with { TypeId = "debug/simulation" }, active with { Phase = WarningPhase.Recovering }]).Any(),
            "Simulated, unrelated or recovering warnings must not launch a binding.");
        var data = FleetTelemetrySource.Project(sample, overview, FleetPermissions.All, true, now, "B")!;
        var first = FleetTelemetrySource.Project(sample, overview, FleetPermissions.Monitor, true, now, "A")!;
        TestAssert.True(first.Inspection is { GpuId: "A" } inspection &&
            inspection.GpuSensors.Any(s => s is { Component: SensorComponent.GpuMemory, Value: 94 }) &&
            first.Monitors is [{ GpuId: "A", Source.ConnectorId: "2", Sensors.Length: > 0 }], "Inspection mixed up cards or connectors.");
        var summary = FleetTelemetrySource.Project(sample, overview, FleetPermissions.Monitor, false, now)!;
        TestAssert.True(summary is { Monitors: null, Inspection: null } && summary.Gpus.Single(g => g.Id == "A") is
            { Usage: 72, VramCelsius: 94, DeviceId: "card1" }, "Fleet summary lacks VRAM or utilization.");
        TestAssert.True(summary.Gpus.Single(g => g.Id == "B").VramCelsius is null, "Missing VRAM was fabricated.");
        TestAssert.True(summary.Warnings.Single().Evidence is { Measured: 9.4, PinMask: 1 }, "Missing pin evidence.");
        TestAssert.Equal<double?>(450, data.BoardPower);
        TestAssert.Equal("Render", data.Gpus.Single(g => g.Id == "B").Name);
        TestAssert.True(data.Warnings is [{ GpuId: "B", Notify: true }], "Warning targeted the wrong GPU.");
        TestAssert.True(data.Monitors is [{ GpuId: "B", Amps: [9.4, null, ..], Sensors.Length: 1 }],
            "Incorrect pin, stale reading or connector mapping.");
        var disconnected = FleetTelemetrySource.Project(sample, null, FleetPermissions.Monitor, false, now)!;
        TestAssert.True(disconnected.HasUnassignedMonitors && disconnected.Inspection is null && disconnected.Monitors is null,
            "The summary must advertise unassigned devices without streaming them.");
        var unassigned = FleetTelemetrySource.Project(sample, null, FleetPermissions.Monitor, true, now)!;
        TestAssert.True(unassigned is { Inspection: { GpuId: null, GpuSensors.Length: 0 }, Monitors: [{ GpuId: null }, { GpuId: null }] },
            "Unassigned inspection must exclude GPU details.");
        TestAssert.True(InspectionPower(first) == 200 && InspectionPower(data) == 250, "Duplicate or unrelated board sensors in inspection.");

        static double InspectionPower(FleetTelemetry telemetry) => telemetry.Inspection!.GpuSensors.Single(s =>
            s.Component == SensorComponent.GpuBoard && s.Metric == SensorMetric.Power).Value;

        TestAssert.True(FleetTelemetrySource.Project(sample, overview, FleetPermissions.History, true, now) is null, "History exposed telemetry.");
        TestAssert.True(FleetTelemetrySource.Project(sample, overview, FleetPermissions.Notifications, true, now)
            is { Gpus.Length: 0, Monitors: null, Inspection: null, Warnings: [{ Notify: true, GpuId: null, Evidence: null, LastNotificationAt: null }] }, "Notification exposed live readings.");
        TestAssert.True(FleetTelemetrySource.Project(sample, overview, FleetPermissions.All, true, now.AddSeconds(6)) is null, "Stale sample survived.");
    }

    public static async Task PairsOverLanAndByAddressAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var main = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var remote = await MonitoringTestHost.StartWithoutPluginsAsync();
        var manager = new MonitoringApiClient(main.Client);
        var agent = new MonitoringApiClient(remote.Client);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        var options = new FleetManagementOptions(true, true, DiscoveryEnabled: true, Port: FreePort())
        {
            AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "battlestation.ddns.net", ExternalPort = 51544
        };
        await manager.ConfigureFleetRolesAsync(options, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        var first = await manager.CreateEnrollmentInvitationAsync(token);
        TestAssert.True(first.Code.StartsWith("RTXLENS.", StringComparison.Ordinal), "Unexpected invitation prefix.");
        var parsed = PairingInvitation.Parse(first.Code);
        TestAssert.Equal(options.AdvertisedHost, parsed.Host);
        TestAssert.Equal(51544, parsed.Port);
        var request = await SearchLanAsync();
        await manager.CancelEnrollmentInvitationAsync(token);
        await manager.CreateEnrollmentInvitationAsync(token);
        await RejectAsync(() => agent.RequestFleetEnrollmentAsync(request, token));
        request = await SearchLanAsync();
        await agent.RequestFleetEnrollmentAsync(request, token);
        var peer = (await manager.GetFleetStatusAsync(token)).Agents.Single();
        var upstream = (await agent.GetFleetStatusAsync(token)).Manager!;
        TestAssert.True(peer.ComparisonCode is { Length: 6 } && peer.ComparisonCode.All(char.IsAsciiDigit), "Missing comparison number.");
        TestAssert.Equal(peer.ComparisonCode, upstream.ComparisonCode);
        TestAssert.Equal(FleetConnection.Pending, upstream.Connection);
        TestAssert.True((await manager.GetFleetStatusAsync(token)).InvitationExpires is null, "Pairing window still open.");
        await RejectAsync(() => agent.SetManagerPermissionsAsync(peer.LinkId, FleetPermissions.All, token));
        await manager.ApproveWorkstationAsync(peer.LinkId, token);
        TestAssert.Equal(FleetConnection.Pending, (await agent.GetFleetStatusAsync(token)).Manager!.Connection);
        await agent.ConfirmManagerAsync(peer.LinkId, token);
        while ((await agent.GetFleetStatusAsync(token)).Manager?.Connection != FleetConnection.Connected)
        {
            await Task.Delay(100, token);
        }
        TestAssert.Equal(FleetPermissions.Monitor, (await manager.GetFleetStatusAsync(token)).Agents.Single().Permissions);
        await agent.LeaveFleetAsync(peer.LinkId, token);
        await RejectAsync(() => agent.RequestFleetEnrollmentAsync(request, token));
        await manager.ConfigureFleetRolesAsync(options with { AddressMode = ManagerAddressMode.Vpn,
            AdvertisedHost = "127.0.0.1", DiscoveryEnabled = false }, token);
        var invitation = await manager.CreateEnrollmentInvitationAsync(token);
        await agent.RequestFleetEnrollmentAsync(new(null, 0, invitation.Code), token);
        var connected = (await agent.GetFleetStatusAsync(token)).Manager!;
        TestAssert.Equal("127.0.0.1", connected.Host);
        TestAssert.Equal(options.Port, connected.Port);
        TestAssert.True(connected.ComparisonCode is null, "Private invitations should use the pinned key.");
        await agent.LeaveFleetAsync(connected.LinkId, token);

        async Task<EnrollmentRequest> SearchLanAsync()
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var query = $"rtxlens/{Guid.NewGuid():N}";
            await udp.SendAsync(System.Text.Encoding.ASCII.GetBytes(query), new IPEndPoint(IPAddress.Loopback, FleetDiscovery.Port), token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var answer = System.Text.Encoding.ASCII.GetString((await udp.ReceiveAsync(timeout.Token)).Buffer).Split('|');
            TestAssert.Equal(5, answer.Length);
            TestAssert.Equal(query, answer[0]);
            TestAssert.Equal((await manager.GetFleetStatusAsync(token)).Name, answer[1]);
            TestAssert.Equal(options.Port.ToString(), answer[2]);
            TestAssert.Equal(parsed.Fingerprint, answer[3]);
            TestAssert.False(answer.Contains(parsed.Secret), "LAN discovery disclosed a private invitation.");
            return new("127.0.0.1", options.Port, null) { LanFingerprint = answer[3], PairingWindow = Guid.Parse(answer[4]) };
        }

        static async Task RejectAsync(Func<Task> action)
        {
            try
            {
                await action();
                throw new InvalidOperationException("Unexpected access during pairing.");
            }
            catch (MonitoringApiException error)
            {
                TestAssert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            }
        }
    }

    public static async Task ManagesWorkstationsWhileEnrolledAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var headOffice = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var studio = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var workstation = await MonitoringTestHost.StartWithoutPluginsAsync();
        var office = new MonitoringApiClient(headOffice.Client);
        var both = new MonitoringApiClient(studio.Client);
        var agent = new MonitoringApiClient(workstation.Client);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        var managerOptions = new FleetManagementOptions(true, ManagerEnabled: true, Port: FreePort())
        {
            AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "127.0.0.1"
        };
        await office.ConfigureFleetRolesAsync(managerOptions, token);
        await both.ConfigureFleetRolesAsync(managerOptions with { AgentEnabled = true, Port = FreePort() }, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);

        await EnrollAsync(office, both);
        await EnrollAsync(both, agent);
        while (true)
        {
            var status = await both.GetFleetStatusAsync(token);
            if (status.Manager?.Connection == FleetConnection.Connected && status.Agents.Single().Connection == FleetConnection.Connected)
            {
                TestAssert.True(status.Listening && status.Manager.MachineId != status.Agents.Single().MachineId,
                    "Expected independent upstream and downstream sessions.");
                await both.LeaveFleetAsync(status.Manager.LinkId, token);
                var standalone = await both.GetFleetStatusAsync(token);
                TestAssert.True(standalone.Manager is null && standalone.Agents.Single().Connection == FleetConnection.Connected,
                    "Leaving the upstream manager disconnected the managed workstation.");
                return;
            }
            await Task.Delay(100, token);
        }

        async Task EnrollAsync(MonitoringApiClient manager, MonitoringApiClient child)
        {
            var invitation = await manager.CreateEnrollmentInvitationAsync(token);
            await child.RequestFleetEnrollmentAsync(new(null, 0, invitation.Code), token);
            var peer = (await manager.GetFleetStatusAsync(token)).Agents.Single();
            await manager.ApproveWorkstationAsync(peer.LinkId, token);
        }
    }

    private sealed class ShutdownRecorder : IWarningShutdown
    {
        public int Count { get; private set; }

        public ShutdownOutcome Request()
        {
            Count++;
            return ShutdownOutcome.Accepted;
        }
    }

    public static async Task EnforcesAgentActionsAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var device = new WireViewTestState { ReportHardware = true, LastLogMask = 1 };
        device.Sample = device.Sample with { FaultLog = 0, FaultStatus = 0 };
        var shutdown = new ShutdownRecorder();
        await using var main = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var remote = await MonitoringTestHost.StartActionsAgentAsync(device, shutdown);
        var manager = new MonitoringApiClient(main.Client);
        var agent = new MonitoringApiClient(remote.Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await manager.ConfigureFleetRolesAsync(new(true, ManagerEnabled: true, Port: FreePort())
            { AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "127.0.0.1" }, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        var invitation = await manager.CreateEnrollmentInvitationAsync(token);
        await agent.RequestFleetEnrollmentAsync(new(null, 0, invitation.Code), token);
        var link = (await manager.GetFleetStatusAsync(token)).Agents.Single().LinkId;
        await manager.ApproveWorkstationAsync(link, token);
        while ((await agent.GetFleetStatusAsync(token)).Manager?.Connection != FleetConnection.Connected)
        {
            await Task.Delay(100, token);
        }

        var peer = (await agent.GetFleetStatusAsync(token)).Manager!;
        var stop = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.Shutdown);
        TestAssert.Equal(CommandOutcome.Rejected, (await remote.AgentActions.ExecuteAsync(peer, stop, token)).Outcome);
        TestAssert.Equal(0, shutdown.Count);
        TestAssert.Equal(CommandOutcome.Rejected, (await manager.SendWorkstationCommandAsync(link,
            new(Guid.NewGuid(), WorkstationAction.SendTest), token)).Outcome);
        var permissions = FleetPermissions.Notifications | FleetPermissions.EditProfiles | FleetPermissions.ClearFaults | FleetPermissions.Shutdown | FleetPermissions.ApprovedActions;
        await agent.SetManagerPermissionsAsync(link, permissions, token);
        while ((await manager.GetFleetStatusAsync(token)).Agents.Single().Permissions != permissions)
        {
            await Task.Delay(100, token);
        }

        WorkstationResult options;
        do
        {
            await Task.Delay(150, token);
            options = await Send(new(Guid.NewGuid(), WorkstationAction.ReadOptions));
        } while (options.Options is not { Sources.Length: > 0 });
        TestAssert.Equal("test-meter", options.Options.WireViews.Single().HardwareId);
        await remote.StopSnapshotBroadcastAsync();
        var first = Sample(DateTimeOffset.UtcNow).Warnings!.States.Single();
        var second = first with { EpisodeId = "second", Title = "Voltage" };
        async Task PublishWarningsAsync()
        {
            remote.FleetTelemetry.Observe(Sample(DateTimeOffset.UtcNow) with { Warnings = new("test", 2, true, [first, second]) });
            while ((await manager.GetFleetDashboardAsync(null, token)).Workstations.Single().Telemetry?.Warnings.Length != 2)
            {
                await Task.Delay(100, token);
            }
        }

        await PublishWarningsAsync();
        var test = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.SendTest) { WarningEpisodeId = second.EpisodeId };
        TestAssert.Equal(CommandOutcome.Completed, (await Send(test)).Outcome);
        TestAssert.Equal(CommandOutcome.Rejected, (await Send(test)).Outcome);
        TestAssert.Equal(0, shutdown.Count);
        var profile = new RemoteWarningProfile(Guid.NewGuid().ToString("N"), "Fleet profile", "wireview-pro2", null, null, true, options.Options.Defaults);
        await PublishWarningsAsync();
        var save = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.SaveProfile) { Profile = profile, WarningEpisodeId = first.EpisodeId };
        TestAssert.Equal(CommandOutcome.Completed, (await Send(save)).Outcome);
        var handled = (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single();
        TestAssert.Equal(first.EpisodeId, handled.AcknowledgedEpisodes.Single());
        TestAssert.Equal(2, handled.Telemetry!.Warnings.Length);
        var edit = save with { Id = Guid.NewGuid(), Original = profile, Profile = profile with { Enabled = false } };
        TestAssert.Equal(CommandOutcome.Completed, (await Send(edit)).Outcome);
        await PublishWarningsAsync();
        TestAssert.Equal(CommandOutcome.Rejected, (await Send(edit with { Id = Guid.NewGuid(), WarningEpisodeId = second.EpisodeId })).Outcome);
        var rejected = await manager.GetFleetDashboardAsync(null, token);
        TestAssert.Equal(first.EpisodeId, rejected.Activity.Single(a => a.AcknowledgedEpisode is not null).AcknowledgedEpisode!);
        TestAssert.False((await agent.GetDeviceWarningProfilesAsync(token)).Profiles.Single(p => p.Id == profile.Id).Enabled, "Agent edit lost.");

        var clear = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.ClearFaults) { Target = "unknown" };
        TestAssert.Equal(CommandOutcome.Rejected, (await Send(clear)).Outcome);
        TestAssert.Equal((ushort)1, device.LastLogMask);
        TestAssert.Equal(CommandOutcome.Completed, (await Send(clear with { Id = Guid.NewGuid(), Target = "test-meter" })).Outcome);
        TestAssert.Equal((ushort)0, device.LastLogMask);
        TestAssert.Equal(CommandOutcome.Rejected, (await Send(new(Guid.NewGuid(), WorkstationAction.RunSafeguard)
            { Target = Guid.NewGuid().ToString("N") })).Outcome);
        await PublishWarningsAsync();
        stop = stop with { WarningEpisodeId = second.EpisodeId };
        TestAssert.Equal(CommandOutcome.Requested, (await Send(stop)).Outcome);
        var accepted = await manager.GetFleetDashboardAsync(null, token);
        TestAssert.True(accepted.Workstations.Single().AcknowledgedEpisodes.Contains(second.EpisodeId), "Windows accepted shutdown.");
        TestAssert.Equal(2, accepted.Activity.Count(a => a.AcknowledgedEpisode is not null));
        TestAssert.Equal(CommandOutcome.Rejected, (await remote.AgentActions.ExecuteAsync((await agent.GetFleetStatusAsync(token)).Manager!, stop, token)).Outcome);
        TestAssert.Equal(1, shutdown.Count);
        await agent.ConfigureFleetRolesAsync(new(), token);
        while ((await manager.GetFleetStatusAsync(token)).Agents.Single().Connection == FleetConnection.Connected)
        {
            await Task.Delay(100, token);
        }
        TestAssert.Equal(CommandOutcome.Rejected, (await Send(stop with { Id = Guid.NewGuid() })).Outcome);
        TestAssert.Equal(1, shutdown.Count);

        // Model a lost response by restoring the manager's unconfirmed row while the agent is down.
        var settings = (await manager.GetFleetStatusAsync(token)).Options;
        await manager.ConfigureFleetRolesAsync(new(), token);
        var db = Path.Combine(Path.GetDirectoryName(main.ConfigurationPath)!, "fleet.sqlite");
        using (var storage = new FleetDatabase(db))
        {
            storage.Execute("DELETE FROM records WHERE kind='activity' AND id IN (?,?)", "done:" + stop.Id.ToString("N"), "ack:" + second.EpisodeId);
        }
        // Queue earlier interrupted commands so the shutdown receipt marks the end of the reconciliation pass.
        var interrupted = new[]
        {
            (Id: Guid.NewGuid(), Action: WorkstationAction.LimitPower, Episode: "power-pending", Outcome: CommandOutcome.Unconfirmed),
            (Id: Guid.NewGuid(), Action: WorkstationAction.LimitPower, Episode: "power-applied", Outcome: CommandOutcome.Completed),
            (Id: Guid.NewGuid(), Action: WorkstationAction.RunSafeguard, Episode: "workflow-started", Outcome: CommandOutcome.Requested)
        };
        using (var archive = new FleetArchive(db, error => throw error))
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var item in interrupted)
            {
                TestAssert.True(archive.StartCommand(new(link, now, item.Action.ToString())
                {
                    Category = "Command", GpuId = "gpu2",
                    Command = new(item.Id, item.Action, now) { WarningEpisodeId = item.Episode }
                }), "Could not record interrupted action.");
            }
            TestAssert.True(archive.StartCommand(new(link, now, "Shut down PC")
            {
                Category = "Command",
                Command = new(stop.Id, stop.Action, now) { WarningEpisodeId = second.EpisodeId }
            }), "Missing command reservation.");
            TestAssert.False(archive.Acknowledged(link, second.EpisodeId), "A pending command must not acknowledge a warning.");
        }
        using (var receipts = new FleetReceipts(Path.Combine(Path.GetDirectoryName(remote.ConfigurationPath)!, "fleet.receipts.sqlite")))
        {
            foreach (var item in interrupted)
            {
                TestAssert.True(receipts.Reserve(link, item.Id), "Could not reserve a simulated receipt.");
                receipts.Complete(link, new(item.Id, item.Outcome, "Simulated result"));
            }
            TestAssert.False(receipts.Reserve(link, stop.Id), "Restart allowed a duplicate shutdown.");
            TestAssert.True(receipts.Find(Guid.NewGuid(), stop.Id) is null, "Receipt escaped its link.");
        }

        await manager.ConfigureFleetRolesAsync(settings, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        FleetActivity activity;
        do
        {
            await Task.Delay(100, token);
            activity = (await manager.GetFleetDashboardAsync(null, token)).Activity.Single(a => a.Command?.Id == stop.Id);
        } while (activity.Command?.ConfirmedAt is null);
        TestAssert.True(activity.Command is { Outcome: CommandOutcome.Requested, InterruptedAt: not null },
            "Reconciliation must preserve the agent's exact outcome.");
        using (var recovered = new FleetArchive(db, error => throw error))
        {
            TestAssert.True(recovered.Acknowledged(link, second.EpisodeId), "The recovered result must acknowledge the original warning.");
            TestAssert.True(recovered.Acknowledged(link, "power-applied"), "Confirmed GPU limit was not acknowledged.");
            TestAssert.False(recovered.Acknowledged(link, "power-pending"), "An unconfirmed GPU limit acknowledged a warning.");
            TestAssert.False(recovered.Acknowledged(link, "workflow-started"), "Launching a workflow was treated as completion.");
        }
        var byCommand = await manager.BrowseFleetArchiveAsync(new(true, [link]) { CommandId = stop.Id }, token);
        TestAssert.Equal(stop.Id, byCommand.Items.Single().Activity!.Command!.Id);
        TestAssert.Equal(CommandOutcome.Rejected, (await Send(stop)).Outcome);
        TestAssert.Equal(1, shutdown.Count);
        return;

        Task<WorkstationResult> Send(WorkstationCommand command) => manager.SendWorkstationCommandAsync(link, command, token);
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public static async Task DeploysAndRestoresPoliciesAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var main = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var remote = await MonitoringTestHost.StartFleetAgentAsync();
        await remote.StopSnapshotBroadcastAsync();
        var manager = new MonitoringApiClient(main.Client);
        var agent = new MonitoringApiClient(remote.Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = timeout.Token;
        var options = new FleetManagementOptions(true, true, Port: FreePort())
        {
            AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "127.0.0.1"
        };
        await manager.ConfigureFleetRolesAsync(options, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        var invitation = await manager.CreateEnrollmentInvitationAsync(token);
        await agent.RequestFleetEnrollmentAsync(new(null, 0, invitation.Code), token);
        var link = (await manager.GetFleetStatusAsync(token)).Agents.Single().LinkId;
        await manager.ApproveWorkstationAsync(link, token);
        while ((await agent.GetFleetStatusAsync(token)).Manager?.Connection != FleetConnection.Connected)
        {
            await Task.Delay(100, token);
        }

        await agent.SetManagerPermissionsAsync(link, FleetPermissions.Monitor | FleetPermissions.ManageRetention, token);
        var policy = await manager.SaveFleetPolicyAsync(new()
        {
            Name = "Archive", Mode = PolicyMode.Managed, Settings = [new(PolicySetting.LogDays, 21, true)]
        }, token);

        async Task<FleetDashboard> WaitFor(Func<FleetDashboard, bool> condition)
        {
            FleetDashboard dashboard;
            do
            {
                remote.FleetTelemetry.Observe(Sample(DateTimeOffset.UtcNow));
                await Task.Delay(150, token);
                dashboard = await manager.GetFleetDashboardAsync(null, token);
            } while (!condition(dashboard));
            return dashboard;
        }

        var ready = await WaitFor(d => DeploymentPreview.Review(d) is [{ Blocker: null, Changes.Length: 1 }]);
        var plan = DeploymentPreview.Review(ready).Single();
        var original = plan.Changes.Single().Before;
        var request = new DeploymentRequest(DeploymentAction.Publish, [new(link, plan.Changes)], policy.Id);
        async Task DeniedAsync(Func<Task> operation)
        {
            try
            {
                await operation();
                throw new InvalidOperationException("Accepted a change without authorization.");
            }
            catch (MonitoringApiException error)
            {
                TestAssert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            }
        }
        await DeniedAsync(() => manager.DeployFleetPoliciesAsync(request with
        {
            Selected = [new(link, [plan.Changes[0] with { Value = 30 }])]
        }, token));
        await manager.DeployFleetPoliciesAsync(request, token);
        var applied = await WaitFor(d => d.Deployments.Any(x => x.Status is not (DeploymentStatus.Pending or DeploymentStatus.Sending)));
        var row = (await manager.GetFleetDeploymentAsync(applied.Deployments.Single().Id, token)).Single();
        TestAssert.True(row.Status == DeploymentStatus.Applied && row.CanRollback, row.Detail);
        TestAssert.True(row.Checksum.Length == 64 && row.Id != Guid.Empty, "Missing snapshot identity.");
        var local = (await agent.GetFleetStatusAsync(token)).AppliedPolicy!;
        TestAssert.True(local.Id == row.Id && local.Checksum == row.Checksum, "Agent and manager identities differ.");
        await manager.DeployFleetPoliciesAsync(new(DeploymentAction.Rollback, [new(link, row.Changes)], DeploymentId: row.Id), token);
        var restored = await WaitFor(d => d.Deployments.Any(x => x.RollbackOf == row.Id && x.Status is not (DeploymentStatus.Pending or DeploymentStatus.Sending)));
        var undo = restored.Deployments.Single(x => x.RollbackOf == row.Id);
        TestAssert.True(undo.Status == DeploymentStatus.RolledBack, undo.Detail);
        await WaitFor(d => DeploymentPreview.Review(d).Single().Changes.Single().Before == original);
        await manager.DeployFleetPoliciesAsync(request, token);
        var repeat = await WaitFor(d => d.Deployments.Any(x => x.Id != row.Id && x.Status == DeploymentStatus.Applied));
        var current = repeat.Deployments.Single(x => x.CanRollback);
        await agent.EditLocalPolicyAsync(new(current.Id, plan.Changes[0].Target, PolicySetting.LogDays, 14), token);
        TestAssert.True((await agent.GetFleetStatusAsync(token)).AppliedPolicy?.Settings.Single().LocalValue == 14, "Override missing.");
        var stored = RTXLens.Service.Configuration.RuntimeJson.Deserialize(await File.ReadAllTextAsync(remote.ConfigurationPath, token));
        TestAssert.True(stored.InstalledPolicy?.Id == current.Id && stored.Monitoring.EventLogRetentionDays == 14,
            "Local changes did not survive serialization.");
        await WaitFor(d => d.Workstations.Single().State?.AppliedPolicy?.Settings.SingleOrDefault()?.LocalValue == 14);
        await agent.ConfigureFleetRolesAsync(new(), token);
        await WaitFor(d => d.Workstations.Single().Connection == FleetConnection.Offline);
        async Task PublishOffline(int days)
        {
            await manager.SaveFleetPolicyAsync(policy with { Settings = [new(PolicySetting.LogDays, days)] }, token);
            var pending = DeploymentPreview.Review(await manager.GetFleetDashboardAsync(null, token)).Single();
            await manager.DeployFleetPoliciesAsync(new(DeploymentAction.Publish,
                [new(link, pending.Changes, IncludeOffline: true)]), token);
        }
        await DeniedAsync(() => manager.DeployFleetPoliciesAsync(new(DeploymentAction.Publish,
            [new(link, DeploymentPreview.Review(ready).Single().Changes)]), token));
        await PublishOffline(24);
        await PublishOffline(28);
        var queued = (await manager.GetFleetDashboardAsync(null, token)).Deployments;
        TestAssert.True(queued.Count(d => d.Status == DeploymentStatus.Superseded) == 1 &&
            (await manager.GetFleetDeploymentAsync(queued.Single(d => d.Status == DeploymentStatus.Pending).Id, token)).Single().Changes.Single().Value == 28, "Stale offline settings survived.");
        await manager.ConfigureFleetRolesAsync(new(), token);
        await manager.ConfigureFleetRolesAsync(options, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        var pendingId = queued.Single(d => d.Status == DeploymentStatus.Pending).Id;
        var latest = await WaitFor(d => d.Deployments.Any(x => x.Status == DeploymentStatus.Applied && x.Id == pendingId));
        TestAssert.True(latest.Deployments.Count(d => d.CanRollback) == 1 &&
            remote.FleetTelemetry.Inputs().Settings!.Monitoring.EventLogRetentionDays == 28, "Agent missed reconnect.");
        await DeniedAsync(() => agent.EditLocalPolicyAsync(new(pendingId, plan.Changes[0].Target, PolicySetting.LogDays, 4), token));
        await agent.LeaveFleetAsync(link, token, restore: true);
        TestAssert.True(remote.FleetTelemetry.Inputs().Settings!.Monitoring.EventLogRetentionDays == original, "Leave did not restore original settings.");
    }

    public static async Task ReconcilesFleetStorageAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var main = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var remote = await MonitoringTestHost.StartFleetAgentAsync();
        await remote.StopSnapshotBroadcastAsync();
        var manager = new MonitoringApiClient(main.Client);
        var agent = new MonitoringApiClient(remote.Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var options = new FleetManagementOptions(true, true, Port: FreePort())
        {
            AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "127.0.0.1"
        };

        string Database(MonitoringTestHost host) => Path.Combine(Path.GetDirectoryName(host.ConfigurationPath)!, "fleet.sqlite");
        TestAssert.False(File.Exists(Database(main)), "Disabled fleet created an archive.");
        await manager.ConfigureFleetRolesAsync(options, token);
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        TestAssert.False(File.Exists(Database(remote)), "Agent-only installation created an archive.");
        var invitation = await manager.CreateEnrollmentInvitationAsync(token);
        await agent.RequestFleetEnrollmentAsync(new(null, 0, invitation.Code), token);
        var link = (await manager.GetFleetStatusAsync(token)).Agents.Single().LinkId;
        await manager.ApproveWorkstationAsync(link, token);
        while ((await agent.GetFleetStatusAsync(token)).Manager?.Connection != FleetConnection.Connected)
        {
            await Task.Delay(100, token);
        }

        await agent.SetManagerPermissionsAsync(link, FleetPermissions.Monitor | FleetPermissions.History, token);
        await manager.ConfigureFleetRolesAsync(new(), token);
        var now = DateTimeOffset.UtcNow;
        var frame = Sample(now);
        var states = Enumerable.Range(0, 125).Select(i => frame.Warnings!.States[0] with
        {
            EpisodeId = Guid.NewGuid().ToString("N"), Title = $"Warning {i}"
        }).ToArray();
        remote.WarningHistory.Observe(frame with { Warnings = new("test", 2, true, states) }, 7);
        remote.CreateLogger("Test protection").LogActivity(LogLevel.Warning, "power.reduced", "GPU protection", "Simulated limit");
        remote.FleetTelemetry.Observe(frame with { ConfigurationRevision = 42 }, limits: [new("card1", 500000, 300000)]);

        await manager.ConfigureFleetRolesAsync(options, token);
        var history = $"/fleet/workstations/{link}/history";
        FleetDashboard dashboard;
        do
        {
            await Task.Delay(100, token);
            dashboard = await manager.GetFleetDashboardAsync(link, token);
        } while (dashboard.Workstations.Single().History.Length < 100 ||
                 !dashboard.Activity.Any(item => item.Description.Contains("Simulated limit")));

        TestAssert.True(dashboard.Workstations.Single().State is { ConfigurationRevision: 42, HeldLimits.Length: 1 },
            "Reconnection lost the protection and configuration snapshot.");
        var activity = (await main.Client.GetFromJsonAsync<FleetActivityPage>($"/fleet/workstations/{link}/activity", token))!;
        TestAssert.True(activity.Items.Any(a => a.Description.Contains("Simulated limit")), "Protection event was not archived.");
        var page = (await main.Client.GetFromJsonAsync<FleetHistoryPage>(history, token))!;
        TestAssert.Equal(100, page.Items.Length);
        TestAssert.True(page.Items.Any(i => i.Evidence is not null), "The archived trigger lost its threshold.");
        TestAssert.Equal(25, (await main.Client.GetFromJsonAsync<FleetHistoryPage>($"{history}?before={page.Next}", token))!.Items.Length);

        var episode = dashboard.Workstations.Single().Telemetry!.Warnings.First().EpisodeId;
        await manager.AcknowledgeFleetWarningAsync(link, episode, token);
        await manager.AcknowledgeFleetWarningAsync(link, episode, token);
        var seen = await manager.GetFleetDashboardAsync(null, token);
        TestAssert.Equal(episode, seen.Workstations.Single().AcknowledgedEpisodes.Single());
        TestAssert.Equal(episode, seen.Activity.Single(a => a.AcknowledgedEpisode is not null).AcknowledgedEpisode!);
        TestAssert.True(seen.Workstations.Single().Telemetry!.Warnings.Any(w => w.EpisodeId == episode), "Acknowledging cleared the warning.");
        var group = await manager.SaveFleetGroupAsync(new(Guid.Empty, "Rendering", [link]), token);
        var renamed = await manager.SaveFleetGroupAsync(group with { Name = "Rendering Farm" }, token);
        TestAssert.Equal(group.Id, renamed.Id);
        var savedPolicy = await manager.SaveFleetPolicyAsync(new FleetPolicy
        {
            Name = "Managed reporting", GroupId = group.Id, Mode = PolicyMode.Managed,
            Settings = [new(PolicySetting.StreamInterval, 1000, true)]
        }, token);
        var revised = await manager.SaveFleetPolicyAsync(savedPolicy with { Name = "Reporting" }, token);
        TestAssert.Equal(savedPolicy.Id, revised.Id);
        var liveOnly = await manager.GetFleetDashboardAsync(null, token, liveOnly: true);
        TestAssert.Equal("Reporting", liveOnly.Policies.Single().Name);
        TestAssert.True(liveOnly.Workstations.Single() is { StateReportedAt: not null, State: { } state } && state.PolicyTargets.Any(t => t.Plugin is null),
            "The agent did not report workstation settings.");
        TestAssert.Equal(0, liveOnly.Activity.Length);
        TestAssert.Equal(0, liveOnly.Workstations.Single().History.Length);
        TestAssert.Equal(group.Id, liveOnly.Groups.Single().Id);
        var browse = new FleetArchiveQuery(false, [link, link]);
        var archivePage = await manager.BrowseFleetArchiveAsync(browse, token);
        TestAssert.Equal(125, archivePage.Total);
        TestAssert.Equal(0, (await manager.BrowseFleetArchiveAsync(browse with { Links = [] }, token)).Total);
        TestAssert.Equal(0, (await manager.BrowseFleetArchiveAsync(browse with { Links = [Guid.NewGuid()] }, token)).Total);
        var nextPage = await manager.BrowseFleetArchiveAsync(browse with { Anchor = archivePage.Items[^1].Cursor }, token);
        TestAssert.Equal(FleetArchiveQuery.PageSize, nextPage.Offset);
        TestAssert.False(nextPage.Items.Intersect(archivePage.Items).Any(), "Equal timestamps caused duplicate items.");
        await Task.Delay(600, token);
        var db = Database(main);
        TestAssert.True(File.Exists(db), "Manager storage was not created.");
        var written = File.GetLastWriteTimeUtc(db);
        for (var i = 0; i < 7; i++)
        {
            remote.FleetTelemetry.Observe(Sample(DateTimeOffset.UtcNow) with { ConfigurationRevision = 42 },
                limits: [new("card1", 500000, 300000)]);
            await Task.Delay(1000, token);
        }

        TestAssert.Equal(written, File.GetLastWriteTimeUtc(db));
        TestAssert.True((await manager.GetFleetDashboardAsync(link, token)).Workstations.Single().PowerTrend.Length >= 5,
            "Expected live updates while the database was idle.");
        var reduced = Sample(DateTimeOffset.UtcNow);
        remote.FleetTelemetry.Observe(reduced with { Sensors = [.. reduced.Sensors.Where(r => r.Identity.DeviceId != "card2")] });
        FleetWorkstation changed;
        do
        {
            await Task.Delay(100, token);
            changed = (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single();
        } while (changed.Telemetry?.Gpus.Length != 1);
        TestAssert.True(changed.MissingDevices.Any(d => d.Contains("card2")), "GPU loss went undetected.");
        remote.FleetTelemetry.Observe(Sample(DateTimeOffset.UtcNow));
        do
        {
            await Task.Delay(100, token);
            changed = (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single();
        } while (changed.Telemetry?.Gpus.Length != 2);
        TestAssert.Equal(0, changed.MissingDevices.Length);
        remote.FleetTelemetry.Observe(Sample(DateTimeOffset.UtcNow) with { Warnings = null });
        do
        {
            await Task.Delay(100, token);
            changed = (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single();
        } while (changed.State?.WarningStateUnavailable != true);
        TestAssert.True(changed.Telemetry is not null, "Unavailable warning state suppressed live GPU readings.");
        await manager.ClearFleetStorageAsync(token);
        await manager.ConfigureFleetRolesAsync(new(), token);
        await manager.ConfigureFleetRolesAsync(options, token);
        while ((await manager.GetFleetDashboardAsync(link, token)).Workstations.Single().State is null)
        {
            await Task.Delay(100, token);
        }

        TestAssert.Equal(0, (await main.Client.GetFromJsonAsync<FleetHistoryPage>(history, token))!.Items.Length);
        TestAssert.Equal("Rendering Farm", (await manager.GetFleetDashboardAsync(null, token)).Groups.Single().Name);
        var reloaded = (await manager.GetFleetDashboardAsync(null, token)).Policies.Single();
        TestAssert.True(reloaded.Id == savedPolicy.Id && reloaded.Settings.Single().AllowOverride,
            "Clearing history or restarting removed a policy.");
        await manager.DeleteFleetPolicyAsync(savedPolicy.Id, token);
        TestAssert.Equal(0, (await manager.GetFleetDashboardAsync(null, token)).Policies.Length);
        await manager.DeleteFleetGroupAsync(group.Id, token);
        TestAssert.Equal(0, (await manager.GetFleetDashboardAsync(null, token)).Groups.Length);
        TestAssert.False((await manager.GetFleetDashboardAsync(link, token)).Activity.Any(a => a.Description.Contains("Simulated limit")),
            "Cleared events reappeared after reconnect.");
    }

    public static async Task EnrollsAndRevokesWorkstationsAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var main = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var remote = await MonitoringTestHost.StartFleetAgentAsync();
        var manager = new MonitoringApiClient(main.Client);
        var agent = new MonitoringApiClient(remote.Client);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var initial = await manager.GetFleetStatusAsync(token);
        TestAssert.False(initial.Listening || initial.Options.Enabled || initial.Fingerprint is not null, "Fleet should start dormant.");
        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, "/fleet/invitation");
        crossOrigin.Headers.Add("Origin", "https://example.com");
        using var forbidden = await main.Client.SendAsync(crossOrigin, token);
        TestAssert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        TestAssert.False(new FleetSessionMessage(SessionMessageKind.OpenSession, Guid.NewGuid(), "new", Guid.NewGuid()) { Minimum = FleetProtocol.Version + 1, Maximum = FleetProtocol.Version + 2 }.Compatible,
            "Unsupported protocol version was accepted.");

        var port = FreePort();
        var enable = new FleetManagementOptions(true, true, true, DiscoveryEnabled: true, Port: port)
        {
            AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "127.0.0.1"
        };
        await manager.ConfigureFleetRolesAsync(enable, token);
        var running = await manager.GetFleetStatusAsync(token);
        TestAssert.True(running.Listening, running.Issue ?? "Listener missing.");
        await agent.ConfigureFleetRolesAsync(new(true, AgentEnabled: true), token);
        var canceled = await manager.CreateEnrollmentInvitationAsync(token);
        await manager.CancelEnrollmentInvitationAsync(token);
        await RejectAsync(new EnrollmentRequest(null, 0, canceled.Code));
        var invitation = await manager.CreateEnrollmentInvitationAsync(token);
        var code = invitation.Code;
        enable = enable with { RetentionDays = 14 };
        await manager.ConfigureFleetRolesAsync(enable, token);
        TestAssert.Equal(invitation.Expires, (await manager.GetFleetStatusAsync(token)).InvitationExpires);
        foreach (var enabled in new[] { false, true })
        {
            await manager.ConfigureFleetRolesAsync(enable with { AgentEnabled = enabled }, token);
            var unchanged = await manager.GetFleetStatusAsync(token);
            TestAssert.Equal(enabled, unchanged.Options.AgentEnabled);
            TestAssert.True(unchanged.Listening, "Agent toggle stopped the manager.");
            TestAssert.Equal<DateTimeOffset?>(invitation.Expires, unchanged.InvitationExpires);
        }

        try
        {
            await manager.RequestFleetEnrollmentAsync(new(null, 0, code), token);
            throw new InvalidOperationException("The manager enrolled itself.");
        }
        catch (MonitoringApiException error)
        {
            TestAssert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        }
        TestAssert.False((await main.Client.GetStringAsync("/fleet/status", token)).Contains(code), "Status leaked an invitation.");
        var join = new EnrollmentRequest(null, 0, code);
        await RejectAsync(join with { Invitation = code.Replace(PairingInvitation.Parse(code).Fingerprint, new string('0', 64), StringComparison.Ordinal) });
        await RejectAsync(join with { Invitation = code[..^1] + (code[^1] == '0' ? "1" : "0") });
        await agent.RequestFleetEnrollmentAsync(join, token);
        var result = await agent.GetFleetStatusAsync(token);
        var peer = (await manager.GetFleetStatusAsync(token)).Agents.Single();
        TestAssert.Equal(FleetConnection.Pending, peer.Connection);
        TestAssert.Equal(FleetPermissions.Monitor, peer.Permissions);
        TestAssert.Equal(0, (await manager.GetFleetDashboardAsync(null, token)).Workstations.Length);
        TestAssert.Equal(result.Fingerprint, peer.Fingerprint);
        TestAssert.Equal(running.Fingerprint, result.Manager?.Fingerprint);
        await manager.ApproveWorkstationAsync(peer.LinkId, token);
        await WaitForAsync(FleetConnection.Connected);
        await remote.StopSnapshotBroadcastAsync();
        var frame = Sample(DateTimeOffset.UtcNow);
        remote.WarningHistory.Observe(frame, 7);
        remote.FleetTelemetry.Observe(frame);
        while ((await manager.GetFleetDashboardAsync(peer.LinkId, token, "card1")).Workstations.Single().Telemetry?.Inspection
            is not { GpuId: "card1", GpuSensors.Length: > 0 })
        {
            await Task.Delay(80, token);
        }

        var changed = (await manager.GetFleetDashboardAsync(peer.LinkId, token, "card2")).Workstations.Single();
        TestAssert.True(changed.Telemetry?.Inspection is null or { GpuId: "card2" }, "A previous GPU inspection leaked across selections.");
        var summary = (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single();
        TestAssert.Equal<double?>(450, summary.Telemetry?.BoardPower);
        TestAssert.True(summary.Telemetry is { Monitors: null, Inspection: null, Warnings: [{ Notify: false }] }, "Unexpected details or unauthorized notification.");
        TestAssert.Equal(0, summary.History.Length);
        var read = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.ReadOptions);
        var options = await manager.SendWorkstationCommandAsync(peer.LinkId, read, token);
        TestAssert.True(options.Options is { Gpus.Length: 0, Profiles.Length: 0, Sources.Length: 0, Actions.Length: 0, WireViews.Length: 0 },
            "Monitor access exposed management options.");
        TestAssert.Equal(CommandOutcome.Rejected, (await manager.SendWorkstationCommandAsync(peer.LinkId, read, token)).Outcome);
        var limit = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.LimitPower);
        TestAssert.Equal(CommandOutcome.Rejected, (await manager.SendWorkstationCommandAsync(peer.LinkId, limit, token)).Outcome);
        var rights = FleetPermissions.History | FleetPermissions.EditProfiles;
        await agent.SetManagerPermissionsAsync(peer.LinkId, rights, token);
        while ((await manager.GetFleetStatusAsync(token)).Agents.Single().Permissions != rights)
        {
            await Task.Delay(100, token);
        }

        FleetWorkstation restricted;
        do
        {
            await Task.Delay(100, token);
            restricted = (await manager.GetFleetDashboardAsync(peer.LinkId, token)).Workstations.Single();
        } while (restricted.History.Length == 0);

        var editable = await manager.SendWorkstationCommandAsync(peer.LinkId, read with { Id = Guid.NewGuid() }, token);
        TestAssert.True(editable.Options?.Defaults is not null, "Agent did not return profile options.");
        var invalid = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.SaveProfile)
        {
            Profile = new(Guid.NewGuid().ToString("N"), "Test", "invalid", null, null, true, null)
        };
        TestAssert.Equal(CommandOutcome.Rejected, (await manager.SendWorkstationCommandAsync(peer.LinkId, invalid, token)).Outcome);
        TestAssert.True((await manager.GetFleetDashboardAsync(null, token)).Activity.Any(a => a.Description.Contains("Save warning profile")),
            "Missing workstation action audit.");
        TestAssert.Equal("Pin current", restricted.History.Single().Title);
        TestAssert.True(restricted is { Telemetry: null, PowerTrend.Length: 0 }, "Readings survived a permission change.");
        await manager.ConfigureFleetRolesAsync(new(), token);
        var disabled = await manager.GetFleetStatusAsync(token);
        TestAssert.False(disabled.Listening, "Manager still listening.");
        await manager.ConfigureFleetRolesAsync(enable, token);
        var restarted = await manager.GetFleetStatusAsync(token);
        TestAssert.Equal(running.Fingerprint, restarted.Fingerprint);
        await WaitForAsync(FleetConnection.Connected);
        while ((await manager.GetFleetStatusAsync(token)).Agents.Single().Connection != FleetConnection.Connected)
        {
            await Task.Delay(100, token);
        }

        while ((await manager.GetFleetDashboardAsync(null, token)).Workstations.Single().History.Length == 0)
        {
            await Task.Delay(100, token);
        }

        await manager.ClearFleetStorageAsync(token);
        TestAssert.Equal(0, (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single().History.Length);
        TestAssert.Equal(FleetConnection.Connected, (await manager.GetFleetStatusAsync(token)).Agents.Single().Connection);
        await agent.SetManagerPermissionsAsync(peer.LinkId, FleetPermissions.Notifications, token);
        remote.FleetTelemetry.Observe(Sample(DateTimeOffset.UtcNow));
        FleetWorkstation alerts;
        do
        {
            await Task.Delay(100, token);
            alerts = (await manager.GetFleetDashboardAsync(null, token)).Workstations.Single();
        } while (alerts.Telemetry is null);

        TestAssert.True(alerts is { History.Length: 0, Telemetry: { Warnings: [{ Notify: true }], Gpus.Length: 0 } },
            "Notifications-only access must remove prior history and suppress GPU readings.");
        var clear = Sample(DateTimeOffset.UtcNow) with { Warnings = new("test", 1, true, []) };
        remote.FleetTelemetry.Observe(clear);
        while ((await manager.GetFleetDashboardAsync(null, token)).Workstations.Single().Telemetry?.Warnings.Length != 0)
        {
            await Task.Delay(100, token);
        }

        await manager.RevokeWorkstationAsync(peer.LinkId, token);
        TestAssert.Equal(0, (await manager.GetFleetDashboardAsync(null, token)).Workstations.Length);
        await WaitForAsync(FleetConnection.Rejected);
        await agent.LeaveFleetAsync(peer.LinkId, token);
        await RejectAsync(join);
        var fresh = await manager.CreateEnrollmentInvitationAsync(token);
        await agent.RequestFleetEnrollmentAsync(join with { Invitation = fresh.Code }, token);
        var second = await agent.GetFleetStatusAsync(token);
        await agent.LeaveFleetAsync(second.Manager!.LinkId, token);
        TestAssert.Equal(0, (await manager.GetFleetStatusAsync(token)).Agents.Length);

        async Task WaitForAsync(FleetConnection expected)
        {
            while ((await agent.GetFleetStatusAsync(token)).Manager?.Connection != expected)
            {
                await Task.Delay(100, token);
            }
        }

        async Task RejectAsync(EnrollmentRequest request)
        {
            try
            {
                await agent.RequestFleetEnrollmentAsync(request, token);
                throw new InvalidOperationException("Unexpected enrollment.");
            }
            catch (MonitoringApiException error)
            {
                TestAssert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            }
        }
    }
}
