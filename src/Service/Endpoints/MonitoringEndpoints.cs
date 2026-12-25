using RTXLens.Contracts.Monitoring;
using RTXLens.Hardware.Nvidia;
using RTXLens.Core.Streaming;
using RTXLens.Service.Services;
using System.Globalization;
using System.Net;
namespace RTXLens.Service.Endpoints;

internal static class MonitoringEndpoints
{
    public static void MapMonitoringEndpoints(this WebApplication app)
    {
        app.MapHealthEndpoint().WithDescription("Returns the health status of the service and its uptime");
        app.MapSensorsEndpoint().WithDescription("Streams sensor data to the client via WebSocket");

        app.MapGet("/" + ServiceRoutes.WarningStream, async (HttpContext context, [FromKeyedServices(ServiceRoutes.WarningStream)] SensorStreamHub hub, IHostApplicationLifetime lifetime) =>
        {
            if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
                || !WarningProfileEndpoints.IsLocalClient(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await SensorWebSocket.StreamAsync(context, hub, lifetime);
        });

        app.MapGet("/" + ServiceRoutes.ForegroundFrameRate + "/{session:int:min(1)}",
            (int session, bool? includeDisplay, HttpContext context, ForegroundFrameRate frameRate) =>
            {
                if (!IsLocalDesktop(context))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                if (frameRate.Read(session, includeDisplay == true) is not { } reading)
                {
                    return Results.NoContent();
                }

                if (reading.IsDisplayRefreshRate)
                {
                    context.Response.Headers[ServiceRoutes.ForegroundFrameRateUnitHeader] = "Hz";
                }

                return Results.Text(reading.Value.ToString("R", CultureInfo.InvariantCulture));
            });

        app.MapGet("/" + ServiceRoutes.FramePacing + "/{session:int:min(1)}",
            (int session, Guid capture, Guid? instance, long? after, bool? flush, HttpContext context, ForegroundFrameRate frameRate) =>
            {
                if (!IsLocalDesktop(context))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                if (capture == Guid.Empty || after is < 0)
                {
                    return Results.BadRequest();
                }

                return Results.Json(frameRate.ReadPacing(session, capture, instance, after ?? 0, flush == true), AppJsonContext.Default.FramePacingPage);
            });

        app.MapPost("/" + ServiceRoutes.ForegroundFrameRate + "/{session:int:min(1)}/{pid:int:min(0)}",
            (int session, int pid, int? displayHz, HttpContext context, ForegroundFrameRate frameRate) =>
            {
                if (!IsLocalDesktop(context))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                frameRate.Report(session, pid, displayHz);
                return Results.NoContent();
            });

        app.MapGet("/" + ServiceRoutes.WidgetFrameRate, (HttpContext context, ForegroundFrameRate frameRate) =>
        {
            if (!IsLocalWidget(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return frameRate.ReadForWidget() is { } reading
                ? Results.Json(reading, AppJsonContext.Default.Reading)
                : Results.Text("null", "application/json");
        });

        app.MapGet("/" + ServiceRoutes.HardwareInventory, (HttpContext context, HardwareInventoryService inventory, CancellationToken token) =>
        {
            if (!IsLocalDesktop(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(inventory.Discover(token), AppJsonContext.Default.HardwareInventory);
        }).WithMetadata(new Microsoft.AspNetCore.Cors.DisableCorsAttribute());

        app.MapGet("/" + ServiceRoutes.GpuTelemetry, (HttpContext context) =>
        {
            if (!IsLocalDesktop(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            context.Response.Headers.CacheControl = "no-store";

            var reader = context.RequestServices.GetService<NvidiaTelemetryReader>();
            return Results.Json(reader?.GetTelemetry() ?? [], AppJsonContext.Default.GpuTelemetryArray);
        }).WithMetadata(new Microsoft.AspNetCore.Cors.DisableCorsAttribute());

        var desktop = app.LocalDesktopEndpoints();

        desktop.MapAssociationEndpoints();
        desktop.MapFleetEndpoints();

        app.MapVersionEndpoint();
        app.MapConfigurationEndpoints();
        app.MapWarningProfileEndpoints();
        app.MapPluginEndpoints();
        app.MapServiceLogEndpoints();

        app.MapPost("/" + ServiceRoutes.Restart, (IServiceRestart restart) =>
        {
            restart.RequestRestart();
            return Results.Ok();
        });
    }

    internal static bool IsLocalDesktop(HttpContext context) => IsLoopbackConnection(context) && WarningProfileEndpoints.IsLocalClient(context.Request);

    private static bool IsLocalWidget(HttpContext context)
    {
        if (!IsLoopbackConnection(context) || !Uri.TryCreate($"http://{context.Request.Host}", UriKind.Absolute, out var host) || !host.IsLoopback)
        {
            return false;
        }

        // iCUE can serialize its built-in browser origin as file://
        return !context.Request.Headers.TryGetValue("Origin", out var origin) || origin == "null" || origin == "file://"
            || (Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var uri) && uri is { IsLoopback: true, Scheme: "http" or "https" });
    }

    private static bool IsLoopbackConnection(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address &&
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}
