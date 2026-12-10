using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.1 y §7.3 (D-2): las rutas de la disponibilidad y la política de cada una. Sin permisos nuevos.</summary>
public sealed class AvailabilityRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    private static List<(string Method, string Route, string Policy)> Routes(Func<string, bool> filter)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                // Aprobar una reubicación exige dos políticas, y aquí se proyectan todas las rutas antes de filtrar.
                Policy: string.Join("+", endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy))))
            .Where(route => filter(route.Route))
            .OrderBy(route => route.Route, StringComparer.Ordinal)
            .ThenBy(route => route.Method, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void MyAvailabilityIsReadAndWrittenWithDocumentRead()
    {
        (string Method, string Route, string Policy)[] expected =
        [
            ("GET", "/me/availability", WmsPermissions.DocumentRead),
            ("PUT", "/me/availability", WmsPermissions.DocumentRead),
        ];

        Assert.Equal(expected, Routes(route => route.StartsWith("/me/availability", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheOperatorsBoardNeedsTaskManage() =>
        Assert.Equal(
            [("GET", "/warehouses/{warehouseId:guid}/operators", WmsPermissions.TaskManage)],
            Routes(route => route.EndsWith("/operators", StringComparison.Ordinal)));
}
