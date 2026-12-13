using BuildingBlocks.Application;
using FluentValidation;
using Modules.Store.Domain;

namespace Modules.Store.Application;

public sealed record QuotePublicCartQuery(
    string Host, string? Currency, IReadOnlyList<PublicCartLineRequest> Lines, string? DeliveryMethod = null)
    : IQuery<PublicCartQuoteDto>;

/// <summary>La forma del carrito: de 1 a 100 líneas, cada una con una variante y una cantidad entera positiva y acotada.</summary>
public sealed class QuotePublicCartValidator : AbstractValidator<QuotePublicCartQuery>
{
    public const int MaxLines = 100;

    public const int MaxQuantity = 100_000;

    public QuotePublicCartValidator()
    {
        RuleFor(query => query.Lines)
            .NotNull()
            .Must(lines => lines is null || (lines.Count >= 1 && lines.Count <= MaxLines))
            .WithMessage($"El carrito lleva de 1 a {MaxLines} líneas.");
        RuleForEach(query => query.Lines)
            .Must(line => line is { VariantId: var id } && id != Guid.Empty)
            .WithMessage("Cada línea necesita su variante.")
            .Must(line => line is { Quantity: >= 1 and <= MaxQuantity })
            .WithMessage($"La cantidad va de 1 a {MaxQuantity}.");
        RuleFor(query => query.DeliveryMethod)
            .Must(value => value is null || StoreEnumNames.TryParse(value, out StoreDeliveryMethod _))
            .WithMessage("Ese método de envío no está disponible.");
    }
}

public sealed class QuotePublicCartHandler(
    StorefrontResolver resolver,
    PublicCartPricing pricing,
    IValidator<QuotePublicCartQuery> validator)
    : IQueryHandler<QuotePublicCartQuery, PublicCartQuoteDto>
{
    public async Task<PublicCartQuoteDto> HandleAsync(QuotePublicCartQuery query, CancellationToken cancellationToken)
    {
        var (store, _) = await resolver.ResolveAsync(query.Host, cancellationToken);
        var currency = StorefrontResolver.RequireCurrency(store, query.Currency);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        // La recogida no lleva flete (ausente = envío a domicilio). La tasa va en 0: el total no depende de ella porque el precio
        // lleva el IVA adentro y la cotización no muestra el IVA del flete; la tasa se resuelve al crear el pedido.
        var isPickup = StoreEnumNames.TryParse(query.DeliveryMethod, out StoreDeliveryMethod delivery)
            && delivery == StoreDeliveryMethod.StorePickup;
        var freight = isPickup
            ? null
            : new StoreOrderFreight(store.ShippingPriceFor(currency)!.Value, TaxPercentage: 0);
        var (quote, _) = await pricing.PriceAsync(
            store.TenantId, currency, store.PricingMode, query.Lines, cancellationToken, freight);
        return quote;
    }
}

/// <summary>
/// El precio de un carrito, compartido por la cotización y por el envío del pedido (que lo vuelve a correr al enviar). Un carrito
/// viejo no se rechaza entero: se precian las líneas que la tienda todavía vende en esa moneda y las otras se reportan como no
/// disponibles. Los totales salen siempre del motor de pedidos.
/// </summary>
public sealed class PublicCartPricing(IStoreCatalogReader catalog, IStoreOrders orders)
{
    public async Task<(PublicCartQuoteDto Quote, IReadOnlyList<Guid> Unavailable)> PriceAsync(
        Guid tenantId,
        string currency,
        StorePricingMode mode,
        IReadOnlyList<PublicCartLineRequest> lines,
        CancellationToken cancellationToken,
        StoreOrderFreight? freight = null)
    {
        var (quote, unavailable, _) = await PriceWithOriginsAsync(
            tenantId, currency, mode, lines, cancellationToken, freight: freight);
        return (quote, unavailable);
    }

    /// <summary>
    /// Lo mismo que <see cref="PriceAsync"/> más el origen del descuento de cada línea (por variante), que la cotización pública no
    /// expone pero el pedido congela. Con <paramref name="nameUnavailable"/> falso no se lee el nombre de las líneas que quedaron fuera
    /// (quedan en null): el envío rechaza el carrito si hay alguna, así que no lo usa.
    /// </summary>
    public async Task<(PublicCartQuoteDto Quote, IReadOnlyList<Guid> Unavailable, IReadOnlyDictionary<Guid, string> Origins)> PriceWithOriginsAsync(
        Guid tenantId,
        string currency,
        StorePricingMode mode,
        IReadOnlyList<PublicCartLineRequest> lines,
        CancellationToken cancellationToken,
        bool nameUnavailable = true,
        StoreOrderFreight? freight = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        // El motor rechaza una variante repetida: se juntan acá, en el orden en que aparecieron.
        var merged = lines
            .GroupBy(line => line.VariantId)
            .Select(group => (VariantId: group.Key, Quantity: checked(group.Sum(line => line.Quantity))))
            .ToList();

        var sellable = await catalog.SellableVariantsAsync(
            tenantId, currency, merged.Select(line => line.VariantId).ToList(), cancellationToken);
        var available = merged.Where(line => sellable.ContainsKey(line.VariantId)).ToList();
        var unavailable = merged
            .Where(line => !sellable.ContainsKey(line.VariantId))
            .Select(line => line.VariantId)
            .ToList();

        // Sólo el nombre de lo que quedó fuera: oculta, inactiva o sin precio en la moneda sigue teniendo nombre; borrada no.
        var names = unavailable.Count == 0 || !nameUnavailable
            ? new Dictionary<Guid, string>()
            : await catalog.VariantNamesAsync(tenantId, unavailable, cancellationToken);
        var unavailableLines = unavailable
            .Select(id => PublicUnavailableLineDto.Of(id, names.GetValueOrDefault(id)))
            .ToList();
        if (available.Count == 0)
        {
            // Sin líneas no se llama al motor: el total es sólo el envío.
            var shipping = freight?.Amount ?? 0m;
            return (
                new PublicCartQuoteDto(currency, [], unavailableLines, 0m, 0m, 0m, shipping, shipping),
                unavailable,
                new Dictionary<Guid, string>());
        }

        var quoted = await orders.QuoteAsync(tenantId, currency, mode, available, freight, cancellationToken);
        var quote = new PublicCartQuoteDto(
            quoted.Currency,
            quoted.Lines.Select(line => new PublicCartQuoteLineDto(
                line.VariantId,
                line.ProductId,
                sellable.TryGetValue(line.VariantId, out var variant) ? variant.Name : line.Name,
                variant?.ImageUrl,
                (int)line.Quantity,
                line.UnitPrice,
                line.DiscountPercentage,
                line.DiscountPercentage > 0,
                line.DiscountedUnitPrice,
                line.LineTotal)).ToList(),
            unavailableLines,
            quoted.Subtotal,
            quoted.DiscountAmount,
            quoted.TaxAmount,
            quoted.ShippingAmount,
            quoted.Total);
        return (quote, unavailable, quoted.Lines.ToDictionary(line => line.VariantId, line => line.DiscountOrigin));
    }
}
