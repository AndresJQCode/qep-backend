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

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        // Recortado, como lo guarda el agregado: «Camiseta » no es un cambio.
        if (!string.Equals(command.Name?.Trim(), product.Name, StringComparison.Ordinal))
        {
            errors[nameof(UpdateProductCommand.Name)] = [Message];
        }

        // El tipo lo define la tienda (spec 2026-11-18 §3.1); null conserva el guardado, no es un cambio.
        if (command.Kind is { } kind && kind != product.Kind)
        {
            errors[nameof(UpdateProductCommand.Kind)] = [Message];
        }

        if (!(command.OptionIds ?? []).SequenceEqual(product.OptionIds))
        {
            errors[nameof(UpdateProductCommand.OptionIds)] = [Message];
        }

        if (command.DeletedVariantIds is { Count: > 0 })
        {
            errors[nameof(UpdateProductCommand.DeletedVariantIds)] = [Message];
        }

        var saved = product.Variants.ToDictionary(variant => variant.Id.Value);
        var body = command.Variants ?? [];
        var requested = body.Where(row => row.Id is not null).Select(row => row.Id!.Value).ToHashSet();

        // Una fila sin id es una variante nueva; una guardada que no viene es una baja.
        if (body.Any(row => row.Id is null) || saved.Keys.Any(id => !requested.Contains(id)))
        {
            errors[nameof(UpdateProductCommand.Variants)] = [Message];
        }

        for (var index = 0; index < body.Count; index++)
        {
            var row = body[index];
            if (row.Id is not { } id || !saved.TryGetValue(id, out var variant))
            {
                continue;
            }

            var prefix = $"{nameof(UpdateProductCommand.Variants)}[{index}]";
            if (!string.Equals(Trimmed(row.Code), variant.Code, StringComparison.Ordinal))
            {
                errors[$"{prefix}.{nameof(ProductVariantRequest.Code)}"] = [Message];
            }

            if (!string.Equals(Trimmed(row.Barcode), variant.Barcode, StringComparison.Ordinal))
            {
                errors[$"{prefix}.{nameof(ProductVariantRequest.Barcode)}"] = [Message];
            }

            // null hereda el estado guardado (ProductVariantChanges): no es un cambio.
            if (row.IsActive is { } isActive && isActive != variant.IsActive)
            {
                errors[$"{prefix}.{nameof(ProductVariantRequest.IsActive)}"] = [Message];
            }

            // Pricing null hereda los precios guardados; las escalas y los empaques sí se editan.
            if (row.Pricing is { } pricing && !SamePrices(pricing.Prices, variant))
            {
                errors[$"{prefix}.{nameof(ProductVariantRequest.Pricing)}.{nameof(ProductPricingRequest.Prices)}"] = [Message];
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
    /// Lo que cambia un plan de importación y administra la tienda, con la misma lista que <see cref="EnsureAllowed"/> (nombre, código de
    /// barras, estado y precios base) restringida a lo que una importación puede tocar: no cambia el tipo, las opciones ni el código, y
    /// nunca da de alta ni de baja variantes. La descripción, la tasa, «Maneja inventario» y los descuentos de las escalas que ya existen
    /// se siguen editando en QEP. Vacío si el producto es propio de QEP.
    /// </summary>
    /// <param name="variants">Una por cada variante guardada, ya resueltas (<c>ProductVariantChanges</c>) y con lo que dice el archivo.</param>
    public static IReadOnlyList<ImportChange> ChangesFromImport(
        Product product, string name, bool isActive, IReadOnlyList<ProductVariantInput> variants)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(variants);

        var changes = new List<ImportChange>();
        if (product.ExternalSource is null)
        {
            return changes;
        }

        if (!string.Equals(name.Trim(), product.Name, StringComparison.Ordinal))
        {
            changes.Add(new ImportChange(null, "Name"));
        }

        if (isActive != product.IsActive)
        {
            changes.Add(new ImportChange(null, "Status"));
        }

        var saved = product.Variants.ToDictionary(variant => variant.Id.Value);
        foreach (var input in variants)
        {
            if (input.Id is not { } id || !saved.TryGetValue(id, out var variant))
            {
                continue;
            }

            if (!string.Equals(Trimmed(input.Barcode), variant.Barcode, StringComparison.Ordinal))
            {
                changes.Add(new ImportChange(id, "Barcode"));
            }

            if (input.IsActive != variant.IsActive)
            {
                changes.Add(new ImportChange(id, "Status"));
            }

            changes.AddRange(ChangedCurrencies(input.Pricing.Prices, variant).Select(currency => new ImportChange(id, $"Prices.{currency}")));
        }

        return changes;
    }

    // Las monedas cuyo precio base cambia, aparece o desaparece (la misma comparación de SamePrices, moneda por moneda).
    private static IEnumerable<string> ChangedCurrencies(IReadOnlyDictionary<string, decimal> requested, ProductVariant variant)
    {
        var normalized = requested.ToDictionary(entry => Currencies.Normalize(entry.Key), entry => entry.Value, StringComparer.Ordinal);
        return normalized.Keys
            .Union(variant.Prices.Select(price => price.Currency), StringComparer.Ordinal)
            .Where(currency => variant.PriceIn(currency) != (normalized.TryGetValue(currency, out var amount) ? amount : (decimal?)null))
            .Order(StringComparer.Ordinal);
    }

    // La misma normalización que el agregado aplica a código y barras (ProductVariant.NormalizeCode y
    // NormalizeBarcode, internas del dominio): recortar, y vacío es ausente.
    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool SamePrices(IReadOnlyDictionary<string, decimal>? requested, ProductVariant variant)
    {
        // El validador ya corrió, así que las monedas son del catálogo; Normalize sólo las lleva a la
        // forma guardada.
        var prices = (requested ?? new Dictionary<string, decimal>())
            .ToDictionary(entry => Currencies.Normalize(entry.Key), entry => entry.Value, StringComparer.Ordinal);
        return prices.Count == variant.Prices.Count
            && variant.Prices.All(price => prices.TryGetValue(price.Currency, out var amount) && amount == price.Amount);
    }
}
