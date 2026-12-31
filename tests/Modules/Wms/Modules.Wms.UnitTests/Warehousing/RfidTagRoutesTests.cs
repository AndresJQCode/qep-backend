using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing;

/// <summary>Las rutas de las etiquetas RFID y la política de cada una. Armar los endpoints no necesita base.</summary>
public sealed class RfidTagRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    private static List<RouteEndpoint> RfidTagEndpoints()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith(Base + "/rfid-tags", StringComparison.Ordinal))
            .ToList();
    }

    [Fact]
    public void EachRouteAsksForItsPermission()
    {
        var routes = RfidTagEndpoints()
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Single().Policy!))
            .OrderBy(route => route.Route, StringComparer.Ordinal)
            .ToList();

        (string Method, string Route, string Policy)[] expected =
        [
            ("POST", "/rfid-tags", WmsPermissions.ReceiptPerform),
            ("POST", "/rfid-tags/lookup", WmsPermissions.DocumentRead),
        ];
        Assert.Equal(expected, routes);
    }

    // El lote válido más grande pesa unos 64 KB: un cuerpo mayor se corta antes de leerlo entero.
    [Fact]
    public void EachRouteCapsItsBody() =>
        Assert.Equal(
            [131_072L, 131_072L],
            RfidTagEndpoints().Select(endpoint => endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize));
}
