using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Productivity;

/// <summary>Spec 2026-12-02 de productividad del supervisor §6: las dos rutas piden <c>wms.productivity.read</c> y ningún otro permiso.</summary>
public sealed class TeamProductivityRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    [Fact]
    public void TheSummaryAndTheDetailNeedProductivityRead()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("{warehouseId:guid}/productivity", StringComparison.Ordinal))
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Single().Policy!))
            .OrderBy(route => route.Route.Length)
            .ToList();

        Assert.Equal(
            [
                ("GET", "/warehouses/{warehouseId:guid}/productivity", WmsPermissions.ProductivityRead),
                ("GET", "/warehouses/{warehouseId:guid}/productivity/{memberId:guid}", WmsPermissions.ProductivityRead),
            ],
            routes);
    }
}
