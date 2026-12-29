using System.Text.Json;
using BuildingBlocks.Domain.Taxes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;

namespace Modules.Catalog.Infrastructure.Persistence;

// Spec 903 §3.1: decide, mirando lo que está por guardarse, qué líneas de borrador pueden haber quedado con precio o impuesto
// viejos. La condición es el cambio de valor y no el estado de EF: un PUT recrea las escalas aunque no cambien.
internal static class CatalogPricingChanges
{
    public const int MaxVariantsPerMessage = 500;

    /// <summary>Los mensajes de un guardado; vacío si nada que fije el precio o el impuesto de una línea cambió.</summary>
    public static IReadOnlyList<CatalogOutboxMessage> Collect(ChangeTracker changeTracker, DateTimeOffset occurredAt)
    {
        var entries = changeTracker.Entries().ToList();

        // Lo que sea de un producto o variante que nace o muere en este guardado no cuenta: ningún borrador lo tiene todavía,
        // o el borrado ya lo quita de los borradores en la misma transacción.
        var products = entries
            .Where(entry => entry.Entity is Product)
            .ToDictionary(entry => ((Product)entry.Entity).Id);
        var trackedVariants = entries
            .Where(entry => entry.Entity is ProductVariant)
            .ToDictionary(entry => ((ProductVariant)entry.Entity).Id);
        var savedVariants = trackedVariants
            .Where(pair => IsSaved(pair.Value)
                && (!products.TryGetValue(((ProductVariant)pair.Value.Entity).ProductId, out var product) || IsSaved(product)))
            .ToDictionary(pair => pair.Key, pair => (ProductVariant)pair.Value.Entity);

        var variants = new HashSet<(Guid TenantId, Guid VariantId)>();
        var tenants = new HashSet<Guid>();

        void Add(ProductVariant variant) => variants.Add((variant.TenantId, variant.Id.Value));

        foreach (var variant in savedVariants.Values)
        {
            var entry = trackedVariants[variant.Id];
            var packaging = entry.Property(nameof(ProductVariant.PackagingUnits));
            var productChanged = products.TryGetValue(variant.ProductId, out var product)
                && (Differs(product, nameof(Product.TaxRateId)) || Reactivated(product, nameof(Product.IsActive)));

            if (productChanged
                || Reactivated(entry, nameof(ProductVariant.IsActive))
                || !((IEnumerable<int>)packaging.OriginalValue!).SequenceEqual((IEnumerable<int>)packaging.CurrentValue!))
            {
                Add(variant);
            }
        }

        foreach (var entry in entries)
        {
            switch (entry.Entity)
            {
                case ProductPrice:
                    var shadow = entry.Property("VariantId");
                    var ownerId = (VariantId)(entry.State == EntityState.Deleted ? shadow.OriginalValue : shadow.CurrentValue)!;
                    if (savedVariants.TryGetValue(ownerId, out var owner) && AmountChanged(entry, nameof(ProductPrice.Amount)))
                    {
                        Add(owner);
                    }

                    break;

                // Los precios propios viven fuera del agregado: su variante normalmente no está rastreada.
                case PriceListOverride item
                    when (!trackedVariants.ContainsKey(item.VariantId) || savedVariants.ContainsKey(item.VariantId))
                        && AmountChanged(entry, nameof(PriceListOverride.Amount)):
                    variants.Add((item.TenantId, item.VariantId.Value));
                    break;

                // Sólo el IVA está en las líneas: las retenciones de un borrador siguen al cliente (spec 901).
                case TaxRate { Behavior: TaxBehavior.Adds } rate when Differs(entry, nameof(TaxRate.Percentage)):
                    tenants.Add(rate.TenantId);
                    break;

                case PriceList list when Differs(entry, nameof(PriceList.AdjustmentPercent)):
                    tenants.Add(list.TenantId);
                    break;

                // Un cambio en una lista se publica sin mirar si es la de Cotizaciones; la asignación sólo cuenta en ese canal.
                case ChannelPriceList { Channel: PriceChannel.Quotations } channel
                    when entry.State is EntityState.Added or EntityState.Deleted
                        || Differs(entry, nameof(ChannelPriceList.PriceListId)):
                    tenants.Add(channel.TenantId);
                    break;
            }
        }

        // Las escalas se comparan como conjunto de valores por variante.
        foreach (var scales in entries.Where(entry => entry.Entity is PriceScale).GroupBy(entry => ((PriceScale)entry.Entity).VariantId))
        {
            if (savedVariants.TryGetValue(scales.Key, out var variant) && ScalesDiffer(scales.ToList()))
            {
                Add(variant);
            }
        }

        return tenants
            .Select(tenantId => Message(tenantId, null, occurredAt))
            .Concat(variants
                .Where(variant => !tenants.Contains(variant.TenantId))
                .GroupBy(variant => variant.TenantId, variant => variant.VariantId)
                .SelectMany(group => group
                    .Order()
                    .Chunk(MaxVariantsPerMessage)
                    .Select(chunk => Message(group.Key, chunk, occurredAt))))
            .ToList();
    }

    private static CatalogOutboxMessage Message(Guid tenantId, IReadOnlyList<Guid>? variantIds, DateTimeOffset occurredAt) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            EventName = CatalogIntegrationEvents.PricingChanged,
            PayloadJson = JsonSerializer.Serialize(new PricingChangedPayload(tenantId, variantIds)),
            CorrelationId = tenantId.ToString(),
            OccurredAt = occurredAt,
        };

    private static bool IsSaved(EntityEntry entry) => entry.State is not (EntityState.Added or EntityState.Deleted);

    private static bool Differs(EntityEntry entry, string property)
    {
        var value = entry.Property(property);
        return IsSaved(entry) && !Equals(value.OriginalValue, value.CurrentValue);
    }

    private static bool Reactivated(EntityEntry entry, string property)
    {
        var value = entry.Property(property);
        return value.OriginalValue is false && value.CurrentValue is true;
    }

    // Agregar o quitar un precio cuenta igual que cambiar su valor.
    private static bool AmountChanged(EntityEntry entry, string property) =>
        entry.State is EntityState.Added or EntityState.Deleted || Differs(entry, property);

    private static bool ScalesDiffer(IReadOnlyList<EntityEntry> scales)
    {
        var original = scales
            .Where(entry => entry.State != EntityState.Added)
            .Select(entry => ScaleValues(name => entry.Property(name).OriginalValue))
            .Order();
        var current = scales
            .Where(entry => entry.State != EntityState.Deleted)
            .Select(entry => ScaleValues(name => entry.Property(name).CurrentValue))
            .Order();

        return !original.SequenceEqual(current);
    }

    private static (int, int, decimal, PriceScaleRestriction?, int?, bool) ScaleValues(Func<string, object?> value) =>
        ((int)value(nameof(PriceScale.FromUnit))!,
            (int)value(nameof(PriceScale.ToUnit))!,
            (decimal)value(nameof(PriceScale.Discount))!,
            (PriceScaleRestriction?)value(nameof(PriceScale.Restriction)),
            (int?)value(nameof(PriceScale.Multiple)),
            (bool)value(nameof(PriceScale.AllowGrouping))!);

    // Nombres en minúscula como el resto de los payloads del outbox: el consumidor los lee por nombre.
    private sealed record PricingChangedPayload(Guid tenantId, IReadOnlyList<Guid>? variantIds);
}
