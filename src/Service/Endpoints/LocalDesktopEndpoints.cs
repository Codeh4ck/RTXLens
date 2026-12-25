using Microsoft.AspNetCore.Cors;
using RTXLens.Core.Http;

namespace RTXLens.Service.Endpoints;

internal static class LocalDesktopRoutes
{
    public static RouteGroupBuilder LocalDesktopEndpoints(this WebApplication app)
    {
        var local = app.MapGroup("").WithMetadata(new DisableCorsAttribute());

        local.AddEndpointFilter(async (context, next) =>
        {
            if (!MonitoringEndpoints.IsLocalDesktop(context.HttpContext))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        local.AddEndpointFilter<ApiExceptionFilter>();
        return local;
    }
}
