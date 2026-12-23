using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

/// <summary>
/// Lo que el PUT de la consola no puede cambiar en un producto que administra otra plataforma
/// (spec 2026-11-17 §5.5, plan D7): nombre, opciones, alta y baja de variantes (incluido
/// desactivar una), código, código de barras y precios de lista. Lo pisaría el siguiente webhook de
/// Shopify, así que se rechaza al guardar en vez de perderse en silencio después. La tasa, las
/// escalas, los empaques, los costos, la descripción, la categoría, la galería y la visibilidad en
/// la tienda se siguen editando en QEP.
///
/// Va en el handler y no en el validador de FluentValidation porque necesita el producto guardado.
/// Sale como <see cref="CatalogDomainException"/> con el mapa de campos: 422 con <c>code</c> y
/// <c>errors</c>, el único 422 que el formulario sabe leer para marcar el input.
/// </summary>
internal static class ExternallyManagedProducts
{
    public const string Code = "catalog.product.managed_externally";

    private const string Message = "Este dato lo administra Shopify.";

    public static void EnsureAllowed(Product product, UpdateProductCommand command)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(command);

        if (product.ExternalSource is null)
        {
            return;
        }

        var body = command.Variants ?? [];
        var requested = body
            .Select(row => new RequestedVariant(
                row.Id,
                row.Code,
                row.Barcode,
                row.IsActive,
                // Pricing null hereda los precios guardados; las escalas y los empaques sí se editan.
                row.Pricing is null ? null : row.Pricing.Prices ?? EmptyPrices))
            .ToArray();

        // El null del PUT en las opciones cuenta como «sin opciones»; el PUT no trae el estado del producto (va por activate y
        // deactivate), así que no se compara.
        var changes = ProtectedChanges(
            product, command.Name, command.Kind, command.OptionIds ?? [], command.DeletedVariantIds is { Count: > 0 }, null, requested);

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            var prefix = $"{nameof(UpdateProductCommand.Variants)}[{change.Index}]";
            var key = change.Field switch
            {
                ManagedField.Name => nameof(UpdateProductCommand.Name),
                ManagedField.Kind => nameof(UpdateProductCommand.Kind),
                ManagedField.Options => nameof(UpdateProductCommand.OptionIds),
                ManagedField.DeletedVariants => nameof(UpdateProductCommand.DeletedVariantIds),
                ManagedField.VariantSet => nameof(UpdateProductCommand.Variants),
                ManagedField.Code => $"{prefix}.{nameof(ProductVariantRequest.Code)}",
                ManagedField.Barcode => $"{prefix}.{nameof(ProductVariantRequest.Barcode)}",
                ManagedField.VariantStatus => $"{prefix}.{nameof(ProductVariantRequest.IsActive)}",
                ManagedField.Prices => $"{prefix}.{nameof(ProductVariantRequest.Pricing)}.{nameof(ProductPricingRequest.Prices)}",
                _ => null,
            };

            // Una sola clave por campo aunque cambien dos monedas.
            if (key is not null)
            {
                errors[key] = [Message];
            }
        }

        if (errors.Count > 0)
        {
            throw new CatalogDomainException(
                Code,
                "The product is managed by an external platform; these fields cannot be changed in QEP.",
                errors);
        }
    }

    /// <summary>
    /// Un campo protegido que la importación de productos desde Excel (tarjeta 549) cambiaría. <paramref name="VariantId"/> es la variante
    /// que lo cambia, o <c>null</c> si es del producto (el nombre, el estado del producto). <paramref name="Field"/> es el nombre que la
    /// fila del Excel le da al campo (<c>Name</c>, <c>Status</c>, <c>Barcode</c>, <c>Prices.COP</c>).
    /// </summary>
    public readonly record struct ImportChange(Guid? VariantId, string Field);

    /// <summary>
    /// Lo que cambia un plan de importación y administra la tienda, con la misma lista que <see cref="EnsureAllowed"/> (la de
    /// <c>ProtectedChanges</c>: nombre, estado, código de barras y precios base) restringida a lo que una importación puede tocar: no
    /// cambia el tipo, las opciones ni el código, y nunca da de alta ni de baja variantes. La descripción, la tasa, «Maneja inventario» y
    /// los descuentos de las escalas que ya existen se siguen editando en QEP. Vacío si el producto es propio de QEP.
    /// </summary>
    /// <param name="variants">Una por cada variante guardada, ya resueltas (<c>ProductVariantChanges</c>) y con lo que dice el archivo.</param>
    public static IReadOnlyList<ImportChange> ChangesFromImport(
        Product product, string name, bool isActive, IReadOnlyList<ProductVariantInput> variants)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(variants);

        if (product.ExternalSource is null)
        {
            return [];
        }

        var requested = variants
            .Select(input => new RequestedVariant(input.Id, input.Code, input.Barcode, input.IsActive, input.Pricing.Prices))
            .ToArray();

        // El tipo y las opciones no los toca una importación, y no da de baja variantes: no se comparan.
        var changes = ProtectedChanges(product, name, kind: null, optionIds: null, deletesVariants: false, isActive, requested);

        var result = new List<ImportChange>();
        foreach (var change in changes)
        {
            switch (change.Field)
            {
                case ManagedField.Name:
                    result.Add(new ImportChange(null, "Name"));
                    break;
                case ManagedField.ProductStatus:
                    result.Add(new ImportChange(null, "Status"));
                    break;
                case ManagedField.Barcode:
                    result.Add(new ImportChange(change.VariantId, "Barcode"));
                    break;
                case ManagedField.VariantStatus:
                    result.Add(new ImportChange(change.VariantId, "Status"));
                    break;
                case ManagedField.Prices:
                    result.Add(new ImportChange(change.VariantId, $"Prices.{change.Currency}"));
                    break;

                // Code y VariantSet: el análisis manda cada variante guardada con su código guardado, así que no salen. Una variante
                // no mencionada no es un cambio.
            }
        }

        return result;
    }

    // La lista de campos que administra la tienda, una sola vez (spec 2026-11-17 §5.5, plan D7; spec 2026-12-18 CA-11). El PUT y la
    // importación sólo traducen estos cambios a su forma de reportarlos.
    private enum ManagedField
    {
        Name,
        Kind,
        Options,
        DeletedVariants,
        VariantSet,
        ProductStatus,
        Code,
        Barcode,
        VariantStatus,
        Prices,
    }

    // Un cambio a un campo protegido. Index es la posición en lo pedido (la clave Variants[i].… del PUT); VariantId, la variante
    // guardada; Currency, sólo para Prices.
    private readonly record struct ManagedChange(ManagedField Field, int? Index, Guid? VariantId, string? Currency);

    // Lo pedido para una variante. Code y Barcode se comparan tal cual (null es «sin dato»); IsActive y Prices en null no lo dicen y
    // heredan lo guardado (ProductVariantChanges): no son un cambio.
    private readonly record struct RequestedVariant(
        Guid? Id, string? Code, string? Barcode, bool? IsActive, IReadOnlyDictionary<string, decimal>? Prices);

    private static readonly IReadOnlyDictionary<string, decimal> EmptyPrices = new Dictionary<string, decimal>();

    // null en kind, optionIds o isActive = «no se compara»: la importación no cambia el tipo ni las opciones; el PUT no trae el estado
    // del producto. Una fila de lo pedido sin id es una variante nueva; una guardada que no viene es una baja.
    private static List<ManagedChange> ProtectedChanges(
        Product product,
        string? name,
        ProductKind? kind,
        IReadOnlyList<Guid>? optionIds,
        bool deletesVariants,
        bool? isActive,
        IReadOnlyList<RequestedVariant> variants)
    {
        var changes = new List<ManagedChange>();

        // Recortado, como lo guarda el agregado: «Camiseta » no es un cambio.
        if (!string.Equals(name?.Trim(), product.Name, StringComparison.Ordinal))
        {
            changes.Add(new ManagedChange(ManagedField.Name, null, null, null));
        }

        // El tipo lo define la tienda (spec 2026-11-18 §3.1); null conserva el guardado, no es un cambio.
        if (kind is { } wantedKind && wantedKind != product.Kind)
        {
            changes.Add(new ManagedChange(ManagedField.Kind, null, null, null));
        }

        if (optionIds is not null && !optionIds.SequenceEqual(product.OptionIds))
        {
            changes.Add(new ManagedChange(ManagedField.Options, null, null, null));
        }

        if (deletesVariants)
        {
            changes.Add(new ManagedChange(ManagedField.DeletedVariants, null, null, null));
        }

        var saved = product.Variants.ToDictionary(variant => variant.Id.Value);
        var requestedIds = variants.Where(row => row.Id is not null).Select(row => row.Id!.Value).ToHashSet();
        if (variants.Any(row => row.Id is null) || saved.Keys.Any(id => !requestedIds.Contains(id)))
        {
            changes.Add(new ManagedChange(ManagedField.VariantSet, null, null, null));
        }

        if (isActive is { } active && active != product.IsActive)
        {
            changes.Add(new ManagedChange(ManagedField.ProductStatus, null, null, null));
        }

        for (var index = 0; index < variants.Count; index++)
        {
            var row = variants[index];
            if (row.Id is not { } id || !saved.TryGetValue(id, out var variant))
            {
                continue;
            }

            if (!string.Equals(Trimmed(row.Code), variant.Code, StringComparison.Ordinal))
            {
                changes.Add(new ManagedChange(ManagedField.Code, index, id, null));
            }

            if (!string.Equals(Trimmed(row.Barcode), variant.Barcode, StringComparison.Ordinal))
            {
                changes.Add(new ManagedChange(ManagedField.Barcode, index, id, null));
            }

            if (row.IsActive is { } rowActive && rowActive != variant.IsActive)
            {
                changes.Add(new ManagedChange(ManagedField.VariantStatus, index, id, null));
            }

            if (row.Prices is { } prices)
            {
                changes.AddRange(ChangedCurrencies(prices, variant).Select(currency => new ManagedChange(ManagedField.Prices, index, id, currency)));
            }
        }

        return changes;
    }

    // Las monedas cuyo precio base cambia, aparece o desaparece, moneda por moneda: la única comparación de precios por moneda del
    // catálogo (SamePrices y la importación la reusan). El validador ya corrió, así que las monedas son del catálogo; Normalize sólo
    // las lleva a la forma guardada.
    private static IEnumerable<string> ChangedCurrencies(IReadOnlyDictionary<string, decimal> requested, ProductVariant variant)
    {
        var normalized = requested.ToDictionary(entry => Currencies.Normalize(entry.Key), entry => entry.Value, StringComparer.Ordinal);
        return normalized.Keys
            .Union(variant.Prices.Select(price => price.Currency), StringComparer.Ordinal)
            .Where(currency => variant.PriceIn(currency) != (normalized.TryGetValue(currency, out var amount) ? amount : (decimal?)null))
            .Order(StringComparer.Ordinal);
    }

    /// <summary>
    /// Los precios base pedidos son los guardados de la variante, moneda por moneda (<c>null</c> es «ninguno»). Antes la reusaban la
    /// comparación del PUT y la del análisis de la importación por su cuenta; ahora es la misma.
    /// </summary>
    public static bool SamePrices(IReadOnlyDictionary<string, decimal>? requested, ProductVariant variant) =>
        !ChangedCurrencies(requested ?? EmptyPrices, variant).Any();

    // La misma normalización que el agregado aplica a código y barras (ProductVariant.NormalizeCode y
    // NormalizeBarcode, internas del dominio): recortar, y vacío es ausente.
    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
