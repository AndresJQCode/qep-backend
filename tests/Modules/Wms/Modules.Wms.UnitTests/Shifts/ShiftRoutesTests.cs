using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Api;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §7.1–§7.3 (D-6): las rutas del horario y del turno vigente y la política de cada una. Sin permisos nuevos.</summary>
public sealed class ShiftRoutesTests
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
    public void TheScheduleNeedsTaskManageAndTheCurrentShiftDocumentRead()
    {
        (string Method, string Route, string Policy)[] expected =
        [
            ("GET", "/warehouses/{warehouseId:guid}/shifts", WmsPermissions.TaskManage),
            ("PUT", "/warehouses/{warehouseId:guid}/shifts", WmsPermissions.TaskManage),
            ("GET", "/warehouses/{warehouseId:guid}/shifts/current", WmsPermissions.DocumentRead),
        ];

        Assert.Equal(
            expected,
            Routes(route => route.StartsWith("/warehouses/", StringComparison.Ordinal) && route.Contains("/shifts", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheDayListNeedsTaskManage() =>
        Assert.Equal(
            [("GET", "/warehouses/{warehouseId:guid}/operator-shifts", WmsPermissions.TaskManage)],
            Routes(route => route.EndsWith("/operator-shifts", StringComparison.Ordinal)));

    // Spec §7.4 (S3): el operario extiende su turno con wms.document.read (el handler exige además un permiso de tipo).
    [Fact]
    public void ExtendingMyShiftNeedsDocumentRead() =>
        Assert.Equal(
            [("POST", "/me/shift/extensions", WmsPermissions.DocumentRead)],
            Routes(route => route.StartsWith("/me/shift", StringComparison.Ordinal)));

    [Fact]
    public void TheShiftSettingsNeedTaskManage() =>
        Assert.Equal(
            [("PUT", "/settings/shifts", WmsPermissions.TaskManage)],
            Routes(route => route == "/settings/shifts"));
}
