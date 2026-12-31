using BuildingBlocks.Application;
using FluentValidation;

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
