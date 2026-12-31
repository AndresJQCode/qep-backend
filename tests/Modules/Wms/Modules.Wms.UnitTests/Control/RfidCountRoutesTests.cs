using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Control;

/// <summary>Las rutas del conteo por RFID y la política de cada una. Armar los endpoints no necesita base.</summary>
public sealed class RfidCountRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    private static List<RouteEndpoint> RfidCountEndpoints()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("/rfid-counts", StringComparison.Ordinal))
            .ToList();
    }

    [Fact]
    public void BothRoutesAskForCountPerform()
    {
        var routes = RfidCountEndpoints()
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Single().Policy!))
            .OrderBy(route => route.Route, StringComparer.Ordinal)
            .ToList();

        (string Method, string Route, string Policy)[] expected =
        [
            ("POST", "/warehouses/{warehouseId:guid}/rfid-counts", WmsPermissions.CountPerform),
            ("POST", "/warehouses/{warehouseId:guid}/rfid-counts/preview", WmsPermissions.CountPerform),
        ];
        Assert.Equal(expected, routes);
    }

    // El envío válido más grande pesa unos 300 KB: un cuerpo mayor se corta antes de leerlo entero.
    [Fact]
    public void BothRoutesCapTheirBody() =>
        Assert.Equal(
            [524_288L, 524_288L],
            RfidCountEndpoints().Select(endpoint => endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize));
}
