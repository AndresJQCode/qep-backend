using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record PreviewRfidCountQuery(Guid TenantId, Guid WarehouseId, Guid LocationId, IReadOnlyList<string>? Epcs)
    : IQuery<RfidCountPreviewDto>
{
    public static PreviewRfidCountQuery From(Guid tenantId, Guid warehouseId, PreviewRfidCountRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // La lista ausente se conserva nula: no es lo mismo que «no se leyó nada» y la atrapa el validador.
        return new(tenantId, warehouseId, request.LocationId, request.Epcs);
    }
}

public sealed class PreviewRfidCountValidator : AbstractValidator<PreviewRfidCountQuery>
{
    public PreviewRfidCountValidator()
    {
        RuleFor(query => query.Epcs).EpcCount(0, RfidEpcRules.MaxPerCount);

        // Con la cantidad mal no se revisa cada EPC: 2.001 mal formados serían 2.001 errores.
        RuleForEach(query => query.Epcs!)
            .EpcFormat()
            .When(query => RfidEpcRules.HasValidCount(query.Epcs, 0, RfidEpcRules.MaxPerCount));
    }
}

/// <summary>Compara lo leído en una estantería con sus existencias antes de enviar el conteo. No escribe: sin transacción, candado ni
/// recibo, y no crea perfiles. Responde sólo si cada producto cuadra.</summary>
public sealed class PreviewRfidCountHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IValidator<PreviewRfidCountQuery> validator,
    IWarehouseRepository warehouses,
    RfidCountReader reader)
    : IQueryHandler<PreviewRfidCountQuery, RfidCountPreviewDto>
{
    public async Task<RfidCountPreviewDto> HandleAsync(PreviewRfidCountQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.CountPerform, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var rack = await RfidCountRack.ResolveAsync(
            warehouses, query.TenantId, query.WarehouseId, query.LocationId, cancellationToken);
        var reading = await reader.ReadAsync(
            query.TenantId, rack.LocationIds, query.Epcs!, [], [], new RfidCountVariants(), cancellationToken);
        return RfidCountDtoMapper.ToPreview(reading);
    }
}
