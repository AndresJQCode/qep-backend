using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Projects.Application;

namespace Bootstrapper;

/// <summary>
/// Adapta el catálogo al puerto que <c>projects</c> declara (spec 2026-12-15): de una variante, su nombre visible, su código, si se vende
/// (variante <b>y</b> producto activos), si es un servicio y la tasa de IVA de su producto con su tipo. No decide nada: el resolutor de
/// Projects dice si la variante vale para un tipo de servicio. Una consulta por lote, como <see cref="QuotationProductPricingLookup"/>.
/// </summary>
internal sealed class ProjectsCatalogLookup(
    IProductRepository repository,
    IOptionDefinitionRepository optionRepository,
    ITaxRateRepository taxRateRepository)
    : IProjectsCatalogLookup
{
    public async Task<IReadOnlyDictionary<Guid, ProjectsVariantFacts>> FindVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return new Dictionary<Guid, ProjectsVariantFacts>();
        }

        var wanted = variantIds.ToHashSet();
        var products = await repository.FindVariantsByIdsAsync(
            tenantId, wanted.Select(id => new VariantId(id)).ToArray(), cancellationToken);
        var selected = CatalogVariantReads.Select(products, wanted);
        var valueNames = await CatalogVariantReads.LoadValueNamesAsync(optionRepository, tenantId, products, cancellationToken);
        var percentages = await CatalogVariantReads.LoadTaxPercentagesAsync(taxRateRepository, tenantId, products, cancellationToken);
        // El tipo de la tasa («IVA») sale del mismo listado; una tasa que ya no existe no aparece y deja los dos en null.
        var kinds = percentages.Count == 0
            ? new Dictionary<TaxRateId, string>()
            : (await taxRateRepository.ListAsync(tenantId, cancellationToken)).ToDictionary(rate => rate.Id, rate => rate.Type);

        return selected.ToDictionary(
            pair => pair.Variant.Id.Value,
            pair =>
            {
                var rateId = pair.Product.TaxRateId;
                var known = rateId is { } id && percentages.ContainsKey(id);
                return new ProjectsVariantFacts(
                    pair.Variant.Id.Value,
                    pair.Product.Id.Value,
                    CatalogVariantReads.DisplayNameOf(pair.Product, pair.Variant, valueNames),
                    pair.Variant.Code,
                    CatalogVariantReads.IsSellable(pair.Product, pair.Variant),
                    pair.Product.Kind == ProductKind.Service,
                    known ? percentages[rateId!.Value] : null,
                    known ? kinds.GetValueOrDefault(rateId!.Value) : null);
            });
    }
}
