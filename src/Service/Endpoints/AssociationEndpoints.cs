using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Monitoring;
using RTXLens.Hardware.Nvidia;
using RTXLens.Service.Services;

namespace RTXLens.Service.Endpoints;

internal static class AssociationEndpoints
{
    public static void MapAssociationEndpoints(this RouteGroupBuilder local)
    {
        local.MapPut("/" + ServiceRoutes.WidgetDevices, (WidgetDevices devices, HardwareAssociationService service) =>
        {
            if (!devices.IsValid())
            {
                return Results.BadRequest();
            }

            service.WidgetSelection = devices == new WidgetDevices(null, null, null, null, null) ? null : devices;
            return Results.NoContent();
        });

        local.MapGet("/" + ServiceRoutes.Associations,
            (HardwareAssociationService service, WireViewIdentificationService display, CancellationToken token) =>
                Results.Json(service.Read(token) with { Displays = display.Status }, AppJsonContext.Default.AssociationOverview));

        local.MapPut("/" + ServiceRoutes.Associations, (HardwareAssociations changes, HardwareAssociationService service,
                WireViewIdentificationService display, CancellationToken token) =>
            Results.Json(service.Read(token, changes) with { Displays = display.Status }, AppJsonContext.Default.AssociationOverview));

        local.MapPost("/" + ServiceRoutes.IdentificationSession, (HttpContext context, IdentificationRequest request) =>
        {
            var reader = context.RequestServices.GetService<NvidiaTelemetryReader>()
                         ?? throw new ArgumentException("Enable NVIDIA monitoring to check connections.");

            return Results.Json(reader.Identification(request), AppJsonContext.Default.IdentificationFrame);
        });

        local.MapPost("/" + ServiceRoutes.IdentifyDisplay,
            async (DisplayRequest request, WireViewIdentificationService display, CancellationToken token) =>
                Results.Json(await display.ChangeAsync(request, false, token), AppJsonContext.Default.DisplayIdentificationArray));

        local.MapPost("/" + ServiceRoutes.IdentifyDisplay + "/restore",
            async (DisplayRequest request, WireViewIdentificationService display, CancellationToken token) =>
                Results.Json(await display.ChangeAsync(request, true, token), AppJsonContext.Default.DisplayIdentificationArray));
    }
}
