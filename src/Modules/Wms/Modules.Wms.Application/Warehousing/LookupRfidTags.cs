using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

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

/// <summary>Consulta a qué producto corresponde cada EPC. No escribe y responde sólo las conocidas, en el orden pedido. Una etiqueta
/// cuya variante ya no está en Catalog no se conoce: no habría nombre ni código que mostrar.</summary>
public sealed class LookupRfidTagsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IRfidTagRepository tags,
    IWmsCatalogReader catalog,
    IValidator<LookupRfidTagsQuery> validator)
    : IQueryHandler<LookupRfidTagsQuery, RfidTagLookupDto>
{
    public async Task<RfidTagLookupDto> HandleAsync(LookupRfidTagsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var epcs = RfidEpc.Distinct(query.Epcs);
        var known = await tags.ListAsync(query.TenantId, epcs, cancellationToken);
        if (known.Count == 0)
        {
            return new RfidTagLookupDto([]);
        }

        var variants = (await catalog.GetVariantsAsync(
                query.TenantId, [.. known.Select(tag => tag.VariantId).Distinct()], cancellationToken))
            .ToDictionary(variant => variant.VariantId);
        var byEpc = known.ToDictionary(tag => tag.Epc, StringComparer.Ordinal);

        var items = new List<RfidTagDto>(known.Count);
        foreach (var epc in epcs)
        {
            if (byEpc.TryGetValue(epc, out var tag) && variants.TryGetValue(tag.VariantId, out var variant))
            {
                items.Add(RfidTagDtoMapper.ToDto(tag, variant));
            }
        }

        return new RfidTagLookupDto(items);
    }
}
