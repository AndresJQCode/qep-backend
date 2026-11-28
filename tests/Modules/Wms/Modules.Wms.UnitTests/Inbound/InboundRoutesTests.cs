using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Inbound;

/// <summary>Las rutas de recepción (spec T3a §7) y la política de cada una. Armar los endpoints no necesita base: además comprueba que
/// cada parámetro se pueda enlazar, que si no sólo fallaría al arrancar la API.</summary>
public sealed class InboundRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    [Fact]
    public void EveryInboundRouteAsksForItsPermission()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith(Base + "/inbound", StringComparison.Ordinal)
                || endpoint.RoutePattern.RawText!.StartsWith(Base + "/receipts", StringComparison.Ordinal))
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Single().Policy!))
            .OrderBy(route => route.Route, StringComparer.Ordinal)
            .ThenBy(route => route.Method, StringComparer.Ordinal)
            .ToList();

        const string read = WmsPermissions.DocumentRead;
        const string perform = WmsPermissions.ReceiptPerform;
        (string Method, string Route, string Policy)[] expected =
        [
            ("GET", "/inbound-documents", read),
            ("POST", "/inbound-documents", perform),
            ("GET", "/inbound-documents/{id:guid}", read),
            ("POST", "/inbound-documents/{id:guid}/close", WmsPermissions.DiscrepancyResolve),
            ("POST", "/inbound-documents/{id:guid}/receipts", perform),
            ("GET", "/inbound/receivable-orders", perform),
            ("POST", "/receipts/{id:guid}/confirm", perform),
            ("POST", "/receipts/{id:guid}/counts", perform),
            ("POST", "/receipts/{id:guid}/discard", perform),
            ("GET", "/receipts/{id:guid}", read),
        ];
        Assert.Equal(expected.Where(item => !Pending.Contains(item.Route)), routes);
    }

    // Cada tarea de B agrega sus rutas aquí y las quita de la lista: así el RED/GREEN de B1 sólo exige las suyas.
    private static readonly HashSet<string> Pending =
    [
        "/inbound-documents/{id:guid}/close",
        "/inbound-documents/{id:guid}/receipts",
        "/receipts/{id:guid}/confirm",
        "/receipts/{id:guid}/counts",
        "/receipts/{id:guid}/discard",
        "/receipts/{id:guid}",
    ];
}
