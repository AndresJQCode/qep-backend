using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Persistence;
using Modules.Pos.Application.Restaurant;

namespace Bootstrapper;

/// <summary>
/// Catalog → Pos (puerto <see cref="IRestaurantMenuReader"/>), spec 980. Una proyección con EF tipado, sin agregados ni fotos: el menú
/// puede tener miles de variantes y la IA sólo necesita reconocerlas. El precio base en la moneda basta para saber si se vende: una lista
/// de precios sólo lo reemplaza. El nombre es el visible de la variante, el de la cuadrícula y el tiquete.
/// </summary>
internal sealed partial class RestaurantMenuReader(
    CatalogDbContext catalog,
    IOptionDefinitionRepository options,
    ILogger<RestaurantMenuReader> logger) : IRestaurantMenuReader
{
    public async Task<IReadOnlyList<RestaurantMenuProduct>> ListAsync(
        Guid tenantId, string currency, int limit, CancellationToken cancellationToken)
    {
        var rows = await (
                from variant in catalog.ProductVariants.AsNoTracking()
                join product in catalog.Products.AsNoTracking() on variant.ProductId equals product.Id
                where variant.TenantId == tenantId && product.TenantId == tenantId
                    && variant.IsActive && product.IsActive
                    && variant.Prices.Any(price => price.Currency == currency)
                orderby product.Name, variant.Position, variant.Id
                select new
                {
                    variant.Id,
                    ProductName = product.Name,
                    product.CategoryId,
                    // Por la colección owned `_optionValues` (la propiedad pública es calculada y EF no la traduce).
                    ValueIds = EF.Property<IEnumerable<ProductVariantOptionValue>>(variant, "_optionValues")
                        .OrderBy(value => value.Position)
                        .Select(value => value.OptionValueId)
                        .ToList(),
                })
            // Uno de más: así se sabe si el menú se cortó o si cabía justo.
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        if (rows.Count > limit)
        {
            LogMenuTruncated(tenantId, limit);
            rows.RemoveAt(limit);
        }

        var valueNames = rows.Any(row => row.ValueIds.Count > 0)
            ? await CatalogVariantReads.LoadValueNamesAsync(options, tenantId, cancellationToken)
            : new Dictionary<Guid, string>();
        var categoryNames = await catalog.ProductCategories
            .AsNoTracking()
            .Where(category => category.TenantId == tenantId)
            .Select(category => new { category.Id, category.Name })
            .ToDictionaryAsync(category => category.Id, category => category.Name, cancellationToken);

        return rows
            .Select(row => new RestaurantMenuProduct(
                row.Id.Value,
                CatalogVariantReads.DisplayNameOf(row.ProductName, row.ValueIds, valueNames),
                row.CategoryId is { } categoryId ? categoryNames.GetValueOrDefault(categoryId) : null))
            .ToList();
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The restaurant menu of tenant {TenantId} reached the read limit of {Limit} products.")]
    private partial void LogMenuTruncated(Guid tenantId, int limit);
}
