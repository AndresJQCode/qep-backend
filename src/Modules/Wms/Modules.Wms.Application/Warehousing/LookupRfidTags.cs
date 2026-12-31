using BuildingBlocks.Application;
using FluentValidation;

namespace Modules.Wms.Application;

public sealed record LookupRfidTagsQuery(Guid TenantId, IReadOnlyList<string> Epcs) : IQuery<RfidTagLookupDto>
{
    public static LookupRfidTagsQuery From(Guid tenantId, LookupRfidTagsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Una lista ausente llega null aunque el record la declare no nula: se vuelve vacía para que la atrape el validador.
        return new(tenantId, request.Epcs ?? []);
    }
}

public sealed class LookupRfidTagsValidator : AbstractValidator<LookupRfidTagsQuery>
{
    public LookupRfidTagsValidator()
    {
        RuleFor(query => query.Epcs).EpcCount();

        // Con la cantidad mal no se revisa cada EPC: 501 mal formados serían 501 errores.
        RuleForEach(query => query.Epcs).EpcFormat().When(query => RfidEpcRules.HasValidCount(query.Epcs));
    }
}
