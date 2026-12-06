using System.Net;
using System.Text.Json;
using RTXLens.Contracts.Monitoring;
using Microsoft.Extensions.Logging.Abstractions;
using RTXLens.Service.Services;
using RTXLens.Tests.Infrastructure;
using RTXLens.Tests.TestDoubles;

namespace RTXLens.Tests.Service;

internal static class ForegroundFrameRateTests
{
    internal static void DisplaysTheDominantSwapChainsFrameRate()
    {
        var clock = new SampleClock();
        var samples = new PresentMonFrameSamples(clock, 42);
        samples.Accept("Application,ProcessID,SwapChainAddress,msBetweenDisplayChange,msFlipDelay");

        for (var frame = 0; frame < 60; frame++)
        {
            samples.Accept("Game, Edition.exe,42,0x1,16.666667,0");
            if (frame % 2 == 0)
            {
                samples.Accept("Game, Edition.exe,42,0x2,33.333333,0");
            }
        }

        clock.Timestamp = TimeSpan.TicksPerSecond;
        TestAssert.Equal<double?>(null, samples.Accept("Game.exe,42,0x1,NA,0"));
        TestAssert.Equal<double?>(null, samples.Accept("Game.exe,42,0x1,0,0"));
        var result = samples.Accept("Game.exe,42,0x1,16.666667,0");
        TestAssert.True(result is > 59.9 and < 60.1, "The main swap chain should report about 60 displayed FPS.");
    }

    internal static void IncludesRendererAndRejectsOtherApplicationsWithTheSameExecutable()
    {
        var family = ForegroundProcessFamily.FindMembers(
        [
            new(42, 1, "firefox.exe"),
            new(43, 42, "firefox.exe"),
            new(44, 42, "helper.exe"),
            new(45, 44, "Firefox.exe"),
            new(99, 1, "firefox.exe")
        ], 42, "firefox.exe");

        TestAssert.True(family.SetEquals([42, 43, 45]), "Only the window owner and its same-executable descendants belong to the capture.");

        var clock = new SampleClock();
        var samples = new PresentMonFrameSamples(clock, 42, family.Contains);
        samples.Accept("Application,ProcessID,SwapChainAddress,msBetweenDisplayChange,msFlipDelay");

        for (var frame = 0; frame < 60; frame++)
        {
            samples.Accept("firefox.exe,43,0x1,16.666667,0");
            samples.Accept("firefox.exe,99,0x1,4,0");
            samples.Accept("firefox.exe,99,0x1,4,0");
        }

        clock.Timestamp = TimeSpan.TicksPerSecond;
        TestAssert.Equal<double?>(null, samples.Accept("firefox.exe,99,0x1,4,0"));
        var result = samples.Accept("firefox.exe,43,0x1,16.666667,0");
        TestAssert.True(result is > 59.9 and < 60.1, "The FPS should come from the foreground window's renderer.");
    }

    internal static void DisplaysOnlyFreshRefreshRateFromTheRequestedSession()
    {
        var clock = new TestTimeProvider();
        using var frameRate = new ForegroundFrameRate("test", clock, NullLogger<ForegroundFrameRate>.Instance);

        frameRate.Report(2, 0, displayHz: 240);
        TestAssert.Equal<ForegroundFrameRate.Reading?>(null, frameRate.Read(2));
        TestAssert.Equal<ForegroundFrameRate.Reading?>(null, frameRate.Read(3, includeDisplay: true));
        TestAssert.Equal<ForegroundFrameRate.Reading?>(new ForegroundFrameRate.Reading(240, IsDisplayRefreshRate: true),
            frameRate.Read(2, includeDisplay: true));

        clock.Advance(TimeSpan.FromSeconds(13));
        TestAssert.Equal<ForegroundFrameRate.Reading?>(null, frameRate.Read(2, includeDisplay: true));
    }

    internal static async Task SendsDisplayRefreshRateWhenTheDesktopRequestsItAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        const string endpoint = "/foreground-fps/2";
        using var report = await host.Client.PostAsync(endpoint + "/0?displayHz=240", null);
        TestAssert.Equal(HttpStatusCode.NoContent, report.StatusCode);

        using var original = await host.Client.GetAsync(endpoint);
        TestAssert.Equal(HttpStatusCode.NoContent, original.StatusCode);

        using var current = await host.Client.GetAsync(endpoint + "?includeDisplay=true");
        TestAssert.Equal(HttpStatusCode.OK, current.StatusCode);
        TestAssert.Equal("240", await current.Content.ReadAsStringAsync());
        TestAssert.Equal("Hz", current.Headers.GetValues(ServiceRoutes.ForegroundFrameRateUnitHeader).Single());
    }

    internal static void WidgetChoosesTheActiveDesktopWithoutADesktopApp()
    {
        var clock = new TestTimeProvider();
        using var frameRate = new ForegroundFrameRate("test", clock, NullLogger<ForegroundFrameRate>.Instance);

        frameRate.Report(2, 0, displayHz: 144);
        TestAssert.Equal<ForegroundFrameRate.Reading?>(new ForegroundFrameRate.Reading(144, true), frameRate.ReadForWidget(1));

        frameRate.Report(3, 0, displayHz: 240);
        TestAssert.Equal<ForegroundFrameRate.Reading?>(null, frameRate.ReadForWidget(1));
        TestAssert.Equal<ForegroundFrameRate.Reading?>(new ForegroundFrameRate.Reading(240, true), frameRate.ReadForWidget(3));

        frameRate.Read(2);
        TestAssert.Equal<ForegroundFrameRate.Reading?>(new ForegroundFrameRate.Reading(144, true), frameRate.ReadForWidget(3));
        clock.Advance(TimeSpan.FromSeconds(5));
        TestAssert.Equal<ForegroundFrameRate.Reading?>(new ForegroundFrameRate.Reading(240, true), frameRate.ReadForWidget(3));
    }

    internal static async Task WidgetCanReadFpsFromItsLocalOriginAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        const string endpoint = "/foreground-fps/widget";
        using var report = await host.Client.PostAsync("/foreground-fps/2/0?displayHz=144", null);
        TestAssert.Equal(HttpStatusCode.NoContent, report.StatusCode);

        foreach (var origin in new[] { "null", "file://" })
        {
            using var widget = new HttpRequestMessage(HttpMethod.Get, endpoint);
            widget.Headers.TryAddWithoutValidation("Origin", origin);
            using var response = await host.Client.SendAsync(widget);
            TestAssert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            TestAssert.Equal(144, payload.RootElement.GetProperty("value").GetInt32());
            TestAssert.True(payload.RootElement.GetProperty("isDisplayRefreshRate").GetBoolean(), "The widget should know when the reading is display refresh.");
        }

        using var browser = new HttpRequestMessage(HttpMethod.Get, endpoint);
        browser.Headers.TryAddWithoutValidation("Origin", "https://example.org");
        using var denied = await host.Client.SendAsync(browser);
        TestAssert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private sealed class SampleClock : TimeProvider
    {
        public long Timestamp { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Timestamp;
    }
}
