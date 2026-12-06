using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Spec serie §7: <c>GET /serials</c>. <c>Serial</c> es igualdad exacta (recortada); <c>WarehouseId</c> acota pero no basta solo.</summary>
public sealed record ListSerialsQuery(
    Guid TenantId,
    Guid? WarehouseId,
    Guid? VariantId,
    Guid? LocationId,
    Guid? HandlingUnitId,
    string? Serial,
    int Page,
    int PageSize) : IQuery<SerialUnitPageDto>;

/// <summary>
/// Dónde está una serie. <c>LocationRole</c> viaja por nombre para que la consola diga «despachada» (<c>Customer</c>) o «dada de baja»
/// (<c>Adjustment</c>) sin conocer las ubicaciones virtuales de cada bodega; el producto y el código de la variante vienen pegados para que la
/// grilla no haga otra lectura a Catalog. La historia de la serie ya existe: <c>GET /stock/movements?serial=</c>.
/// </summary>
public sealed record SerialUnitDto(
    Guid Id,
    string Serial,
    Guid VariantId,
    string VariantCode,
    string ProductName,
    Guid OwnerId,
    Guid LocationId,
    string LocationCode,
    string LocationRole,
    string Status,
    Guid? HandlingUnitId,
    string? HandlingUnitCode);

/// <summary><c>TotalCount</c> lo cuenta el servidor: la pantalla no suma páginas.</summary>
public sealed record SerialUnitPageDto(IReadOnlyList<SerialUnitDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Spec serie §7: al menos uno de <c>variantId</c>, <c>locationId</c>, <c>handlingUnitId</c> o <c>serial</c>. Sin filtro sería
/// recorrer todas las series del tenant; la bodega sola no acota lo bastante.</summary>
public sealed class ListSerialsValidator : AbstractValidator<ListSerialsQuery>
{
    public ListSerialsValidator()
    {
        RuleFor(query => query)
            .Must(query => query.VariantId is not null
                || query.LocationId is not null
                || query.HandlingUnitId is not null
                || !string.IsNullOrWhiteSpace(query.Serial))
            .OverridePropertyName("filter")
            .WithMessage("Send at least one of variantId, locationId, handlingUnitId or serial.");
        RuleFor(query => query.Serial).MaximumLength(SerialUnit.MaxLength);
    }
}

public sealed class ListSerialsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    ISerialUnitRepository serialUnits,
    IWmsCatalogReader catalog,
    IValidator<ListSerialsQuery> validator)
    : IQueryHandler<ListSerialsQuery, SerialUnitPageDto>
{
    public async Task<SerialUnitPageDto> HandleAsync(ListSerialsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Doble capa: la ruta exige wms.stock.read y aquí se revalida tenant y permiso (403, nunca 404); una bodega de otro tenant es 403.
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.StockRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        var result = await serialUnits.SearchAsync(
            new SerialSearch(
                query.TenantId,
                query.WarehouseId,
                query.VariantId,
                query.LocationId,
                query.HandlingUnitId,
                string.IsNullOrWhiteSpace(query.Serial) ? null : query.Serial.Trim(),
                (long)(page - 1) * pageSize,
                pageSize),
            cancellationToken);

        var variantIds = result.Rows.Select(row => row.VariantId).Distinct().ToList();
        var variants = (await catalog.GetVariantsAsync(query.TenantId, variantIds, cancellationToken)).ToDictionary(snapshot => snapshot.VariantId);
        var items = result.Rows.Select(row =>
        {
            var variant = variants.GetValueOrDefault(row.VariantId);
            return new SerialUnitDto(
                row.Id,
                row.Serial,
                row.VariantId,
                variant?.Code ?? string.Empty,
                variant?.ProductName ?? string.Empty,
                row.OwnerId,
                row.LocationId,
                row.LocationCode,
                row.LocationRole,
                row.Status,
                row.HandlingUnitId,
                row.HandlingUnitCode);
        }).ToList();

        return new SerialUnitPageDto(items, page, pageSize, result.Total);
    }
}
