using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Las rutas de los ajustes del WMS (spec T4 §5.7 y §6) y la política de cada una. Armar los endpoints no necesita base.</summary>
public sealed class SettingsRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms/settings";

    [Fact]
    public void EverySettingsRouteAsksForItsPermission()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith(Base, StringComparison.Ordinal))
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Single().Policy!))
            .OrderBy(route => route.Route, StringComparer.Ordinal)
            .ToList();

        (string Method, string Route, string Policy)[] expected =
        [
            ("GET", "", WmsPermissions.DocumentRead),
            ("PUT", "/assignment", WmsPermissions.TaskManage),
            // Spec T7 §5.9 (O-4): el despacho parcial.
            ("PUT", "/dispatch", WmsPermissions.WarehouseManage),
            ("PUT", "/receiving", WmsPermissions.WarehouseManage),
            // Spec 2026-12-01 §7.2 (D-6): tolerancia y duración máxima del turno.
            ("PUT", "/shifts", WmsPermissions.TaskManage),
            ("PUT", "/task-push", WmsPermissions.TaskManage),
        ];
        Assert.Equal(expected, routes);
    }
}
