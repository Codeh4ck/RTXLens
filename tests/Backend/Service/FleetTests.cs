using System.Net;
using System.Net.Sockets;
using RTXLens.Client.Http;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Service.Fleet;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.Tests.Service;

internal static class FleetTests
{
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

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public static async Task EnrollsAndRevokesWorkstationsAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var main = await MonitoringTestHost.StartWithoutPluginsAsync();
        await using var remote = await MonitoringTestHost.StartWithoutPluginsAsync();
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
        TestAssert.False(new FleetSessionMessage(SessionMessageKind.OpenSession, Guid.NewGuid(), "new", Guid.NewGuid()) { Minimum = 2, Maximum = 3 }.Compatible,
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
        TestAssert.Equal(result.Fingerprint, peer.Fingerprint);
        TestAssert.Equal(running.Fingerprint, result.Manager?.Fingerprint);
        await manager.ApproveWorkstationAsync(peer.LinkId, token);
        await WaitForAsync(FleetConnection.Connected);
        var rights = FleetPermissions.History | FleetPermissions.Monitor;
        await agent.SetManagerPermissionsAsync(peer.LinkId, rights, token);
        while ((await manager.GetFleetStatusAsync(token)).Agents.Single().Permissions != rights)
        {
            await Task.Delay(100, token);
        }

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

        await manager.RevokeWorkstationAsync(peer.LinkId, token);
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
