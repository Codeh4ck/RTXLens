using RTXLens.Tests.Core;
using RTXLens.Tests.Infrastructure;
using RTXLens.Tests.Service;

var runner = new TestRunner();
if (args is ["--verify-warning-history"])
{
    await MobileAccessTests.PairedPhoneReadsPersistedWarningHistoryAsync();
    return 0;
}
if (args is ["--verify-mobile-warning-actions"])
{
    await MobileAccessTests.PairedPhoneCanRunAuthorizedWarningActionsAsync();
    return 0;
}
if (args.Contains("--verify-msi-hardware"))
{
    await MsiHardwareVerification.RunAsync();
    return 0;
}

if (args.Contains("--verify-msi-curve-hardware"))
{
    await MsiCurveHardwareVerification.RunAsync();
    return 0;
}

using var profileServices = TestHardwareCatalog.Services;
runner.Run(FleetTests.BoundsAndClearsFleetArchive);
runner.Run(FleetTests.ProjectsAuthorizedFleetTelemetry);
runner.Run(FleetTests.ResolvesFleetPolicies);
await runner.RunAsync(WarningPowerTests.ChangesOnlyReviewedGpuAsync);
await runner.RunAsync(FleetTests.EnforcesAgentActionsAsync);
await runner.RunAsync(FleetTests.PairsOverLanAndByAddressAsync);
await runner.RunAsync(FleetTests.DeploysAndRestoresPoliciesAsync);
await runner.RunAsync(FleetTests.ReconcilesFleetStorageAsync);
await runner.RunAsync(FleetTests.EnrollsAndRevokesWorkstationsAsync);
await runner.RunAsync(FleetTests.ManagesWorkstationsWhileEnrolledAsync);
if (args is ["--verify-fleet"])
{
    runner.PrintSummary();
    return runner.FailedCount == 0 ? 0 : 1;
}
GenericNvidiaTests.Run(runner);
runner.Run(ForegroundFrameRateTests.DisplaysTheDominantSwapChainsFrameRate);
runner.Run(ForegroundFrameRateTests.CapturesTimestampedFramesFromTheWinningSwapChain);
await runner.RunAsync(ForegroundFrameRateTests.FramePacingIsLocalAndExcludesDesktopRefreshAsync);
runner.Run(ForegroundFrameRateTests.IncludesRendererAndRejectsOtherApplicationsWithTheSameExecutable);
runner.Run(ForegroundFrameRateTests.DisplaysOnlyFreshRefreshRateFromTheRequestedSession);
await runner.RunAsync(ForegroundFrameRateTests.SendsDisplayRefreshRateWhenTheDesktopRequestsItAsync);
runner.Run(ForegroundFrameRateTests.WidgetChoosesTheActiveDesktopWithoutADesktopApp);
await runner.RunAsync(ForegroundFrameRateTests.WidgetCanReadFpsFromItsLocalOriginAsync);
runner.Run(PowerLimitReadbackTests.KeepsRestoreTargetWhenOnlyEnforcedLimitChanges);
await runner.RunAsync(WarningPowerTests.ProtectsOnlyAssociatedCardsAsync);
ConnectorProfileTests.Run(runner);
SettingsProfileTests.Run(runner);
await DeviceWarningProfileTests.RunAsync(runner);
HardwareDiscoveryTests.Run(runner);
await HardwareInventoryTests.RunAsync(runner);
WarningEngineTests.Run(runner);
WarningRegistryTests.Run(runner);
SourceSelectionTests.Run(runner);
SensorStateStoreTests.Run(runner);
SensorAlertTests.Run(runner);
MonitoringOptionsTests.Run(runner);
SensorIdentityTests.Run(runner);
SensorStreamHubTests.Run(runner);
WireViewConfigParserTests.Run(runner);
WireViewPollingTests.Run(runner);
AsusAlertTests.Run(runner);
await AsusPluginTests.RunAsync(runner);
await MsiPluginTests.RunAsync(runner);
MsiFanCurveTests.Run(runner);
await MsiEndpointTests.RunAsync(runner);

SafeguardEmailTests.Run(runner);
if (OperatingSystem.IsWindows())
{
    await SafeguardHistoryPollingTests.RunAsync(runner);
}
await SettingsProfileTests.RunEndpointsAsync(runner);
await WarningConfigurationTests.RunAsync(runner);
await HealthEndpointTests.RunAsync(runner);
await ServiceLogTests.RunAsync(runner);
await TestHostConfigurationTests.RunAsync(runner);
await SensorEndpointTests.RunAsync(runner);
await PluginIsolationTests.RunAsync(runner);
await MobileAccessTests.RunAsync(runner);
await RuntimeConfigurationTests.RunAsync(runner);
await WireViewEndpointTests.RunAsync(runner);
await AsusEndpointTests.RunAsync(runner);
await DesktopClientTests.RunAsync(runner);

runner.PrintSummary();
return runner.FailedCount == 0 ? 0 : 1;
