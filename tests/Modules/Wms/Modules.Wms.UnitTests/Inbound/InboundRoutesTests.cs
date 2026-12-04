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
        // Spec 2026-12-04: abrir, iniciar, confirmar y descartar son del supervisor; el operario sólo cuenta.
        const string manage = WmsPermissions.ReceiptManage;
        (string Method, string Route, string Policy)[] expected =
        [
            ("GET", "/inbound-documents", read),
            ("POST", "/inbound-documents", manage),
            ("GET", "/inbound-documents/{id:guid}", read),
            ("POST", "/inbound-documents/{id:guid}/close", WmsPermissions.DiscrepancyResolve),
            ("POST", "/inbound-documents/{id:guid}/receipts", manage),
            ("GET", "/inbound/receivable-orders", perform),
            ("GET", "/receipts/{id:guid}", read),
            ("POST", "/receipts/{id:guid}/confirm", manage),
            ("POST", "/receipts/{id:guid}/counts", perform),
            ("POST", "/receipts/{id:guid}/discard", manage),
            // T3b §7: abrir una placa es del operario que recibe.
            ("POST", "/receipts/{id:guid}/handling-units", perform),
            // T3b D-8: reimprimir las etiquetas de las placas de la recepción.
            ("POST", "/receipts/{id:guid}/handling-units/labels", perform),
        ];
        Assert.Equal(expected, routes);
    }

}
