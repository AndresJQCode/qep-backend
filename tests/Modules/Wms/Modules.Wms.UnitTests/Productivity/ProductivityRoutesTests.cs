using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Productivity;

/// <summary>Spec 2026-12-02 §6.1: «Mi día» es una ruta del operario con <c>wms.document.read</c>, sin permiso nuevo.</summary>
public sealed class ProductivityRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    [Fact]
    public void MyProductivityNeedsDocumentRead()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.EndsWith("/me/productivity", StringComparison.Ordinal))
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Single().Policy!))
            .ToList();

        Assert.Equal([("GET", "/warehouses/{warehouseId:guid}/me/productivity", WmsPermissions.DocumentRead)], routes);
    }
}
