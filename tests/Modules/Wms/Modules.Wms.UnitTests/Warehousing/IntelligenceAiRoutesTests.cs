using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §4: las cinco rutas y la política de cada una. Sin permisos nuevos.</summary>
public sealed class IntelligenceAiRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/wms";

    [Fact]
    public void OnlyTheRecommendationNeedsIntelligenceManage()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapWmsEndpoints();
        string[] suffixes = ["/ai-status", "/recommendation", "/explanation", "/questions", "/ai-log"];

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => suffixes.Any(suffix => endpoint.RoutePattern.RawText!.EndsWith(suffix, StringComparison.Ordinal)))
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Policy: string.Join("+", endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy))))
            .OrderBy(route => route.Route, StringComparer.Ordinal)
            .ToList();

        (string Method, string Route, string Policy)[] expected =
        [
            ("GET", "/warehouses/{warehouseId:guid}/intelligence/ai-log", WmsPermissions.IntelligenceRead),
            ("GET", "/warehouses/{warehouseId:guid}/intelligence/ai-status", WmsPermissions.IntelligenceRead),
            ("POST", "/warehouses/{warehouseId:guid}/intelligence/questions", WmsPermissions.IntelligenceRead),
            ("POST", "/warehouses/{warehouseId:guid}/relocation-proposals/recommendation", WmsPermissions.IntelligenceManage),
            ("POST", "/warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}/explanation", WmsPermissions.IntelligenceRead),
        ];
        Assert.Equal(expected, routes);
    }
}
