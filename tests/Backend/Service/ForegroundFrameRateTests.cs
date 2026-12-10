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

    internal static void CapturesTimestampedFramesFromTheWinningSwapChain()
    {
        var clock = new SampleClock();
        var samples = new PresentMonFrameSamples(clock, 42);
        samples.Accept("Application,ProcessID,SwapChainAddress,MsUntilDisplayed,msBetweenDisplayChange,QPCTime");
        clock.Timestamp = TimeSpan.TicksPerMillisecond * 100;
        samples.Accept("Other.exe,99,0x1,2,100,150000", capturePacing: true);
        samples.Accept("Game.exe,42,0x1,2,100,500000", capturePacing: true);
        samples.Accept("Game.exe,42,0x2,2,150,500000", capturePacing: true);

        clock.Timestamp = TimeSpan.TicksPerSecond;
        var fps = samples.Accept("Game.exe,42,0x1,3,200,600000", capturePacing: true);
        TestAssert.True(fps is > 6.66 and < 6.67, "FPS should still come from the dominant swap chain.");
        var batch = samples.Pacing!;
        TestAssert.Equal(2, batch.Frames.Length);
        TestAssert.Equal(DateTimeOffset.UnixEpoch.AddMilliseconds(52), batch.Frames[0].DisplayedAt);
        TestAssert.Equal(200d, batch.Frames[1].Milliseconds);
        TestAssert.Equal(DateTimeOffset.UnixEpoch.AddMilliseconds(63), batch.Frames[1].DisplayedAt);

        clock.Timestamp += TimeSpan.TicksPerMillisecond * 75;
        samples.Accept("Game.exe,42,0x2,2,150,10500000", capturePacing: true);
        samples.Accept("Game.exe,42,0x1,2,16,10500000", capturePacing: true);
        var tail = samples.FlushPacing()!;
        TestAssert.Equal(batch.Stream, tail.Stream);
        TestAssert.Equal(16d, tail.Frames.Single().Milliseconds);
        TestAssert.Equal<FramePacingBatch?>(null, samples.FlushPacing());

        clock.Timestamp = TimeSpan.TicksPerSecond * 2;
        samples.Accept("Game.exe,42,0x1,2,100,15000000");
        TestAssert.Equal<FramePacingBatch?>(null, samples.Pacing);
    }

    internal static async Task FramePacingIsLocalAndExcludesDesktopRefreshAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        using var report = await host.Client.PostAsync("/foreground-fps/2/0?displayHz=240", null);
        const string endpoint = "/frame-pacing/2?capture=67388279-6a66-4a2f-afe2-6ccc20abfcac";
        using var response = await host.Client.GetAsync(endpoint);
        TestAssert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        TestAssert.Equal(0, page.RootElement.GetProperty("batches").GetArrayLength());

        using var browser = new HttpRequestMessage(HttpMethod.Get, endpoint);
        browser.Headers.TryAddWithoutValidation("Origin", "https://example.org");
        using var denied = await host.Client.SendAsync(browser);
        TestAssert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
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
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(Timestamp);
    }
}
