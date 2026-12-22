using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Tarjeta 619: las consultas de la revisión de productos emparejados sólo por código, por el repositorio y la base reales. Se siembra
/// con el agregado y se corrige con SQL el estado que el código de hoy ya no produce (una línea con producto propio sin que la
/// persona lo haya vinculado: el emparejamiento por código que la tarjeta 613 quitó).
/// </summary>
public sealed class ProductReviewPersistenceTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private sealed record SeedLine(
        Guid SupplierVariantId,
        Guid? VariantId,
        bool Created = false,
        decimal Confirmed = 5m,
        decimal Cost = 100m,
        string Code = "001",
        string Name = "Guante nitrilo");

    // Una orden vinculada guardada por el agregado, con el estado y las líneas que pide la prueba.
    private async Task<Guid> SeedOrderAsync(
        Guid tenantId,
        Guid supplierId,
        DateTimeOffset createdAt,
        string status,
        string currency,
        params SeedLine[] lines)
    {
        var drafts = lines
            .Select(line => new PurchaseOrderLineDraft(
                null, line.Code, line.Name, 1m, line.Cost, 19m, new LinkedLinePrice(line.SupplierVariantId, line.Cost, 0m, line.Cost)))
            .ToList();
        var order = PurchaseOrder.Create(
            tenantId, $"OC-{Guid.NewGuid():N}"[..14], supplierId, Guid.CreateVersion7(), currency, null, drafts, Guid.CreateVersion7(), createdAt);
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>().Add(order);
            await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
        }

        var orderId = order.Id.Value;
        for (var ordinal = 0; ordinal < lines.Length; ordinal++)
        {
            var line = lines[ordinal];
            await ExecuteAsync(
                Factory,
                $"""
                UPDATE purchases.purchase_order_lines
                SET variant_id = {line.VariantId}::uuid, created_in_catalog = {line.Created},
                    confirmed_quantity = {line.Confirmed}, confirmed_unit_cost = {line.Cost}
                WHERE order_id = {orderId} AND ordinal = {ordinal}
                """);
        }

        await ExecuteAsync(Factory, $"UPDATE purchases.purchase_orders SET status = {status} WHERE id = {orderId}");
        return orderId;
    }

    private async Task<IReadOnlyList<UnlinkedSource>> ListAsync(Guid tenantId, Guid? variantId = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>()
            .ListUnlinkedSourcesAsync(tenantId, variantId, Ct);
    }

    private async Task AddLinkAsync(SupplierProduct link)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>().Add(link);
        await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task SourcesWithoutALinkAreGroupedByProductAndSupplierVariant()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariant = Guid.CreateVersion7();
        var otherSupplierVariant = Guid.CreateVersion7();
        // Dos compras del mismo origen al mismo producto: se agrupan, y los datos son los de la más reciente.
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Received", "COP",
            new SeedLine(supplierVariant, scenario.VariantA, Created: true, Confirmed: 3m, Cost: 100m, Code: "OLD", Name: "Nombre viejo"));
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(2), "Confirmed", "USD",
            new SeedLine(supplierVariant, scenario.VariantA, Created: false, Confirmed: 4m, Cost: 250m, Code: "001", Name: "Guante nitrilo L"),
            new SeedLine(otherSupplierVariant, scenario.VariantB, Confirmed: 1m, Cost: 80m, Code: "002", Name: "Guante nitrilo S"));

        var sources = await ListAsync(scenario.TenantId);

        Assert.Equal(2, sources.Count);
        var grouped = sources.Single(source => source.SupplierVariantId == supplierVariant);
        Assert.Equal(
            (scenario.VariantA, scenario.SupplierId, (Guid?)null, true, Now),
            (grouped.VariantId, grouped.SupplierId, grouped.LinkVariantId, grouped.CreatedInCatalog, grouped.FirstOrderedAt));
        Assert.Equal(("001", "Guante nitrilo L", "USD", 250m), (grouped.Code, grouped.Name, grouped.Currency, grouped.UnitCost));
        var single = sources.Single(source => source.SupplierVariantId == otherSupplierVariant);
        Assert.Equal((scenario.VariantB, false, "002", 80m), (single.VariantId, single.CreatedInCatalog, single.Code, single.UnitCost));

        // El filtro por variante deja sólo las suyas.
        var onlyB = await ListAsync(scenario.TenantId, scenario.VariantB);
        Assert.Equal(otherSupplierVariant, Assert.Single(onlyB).SupplierVariantId);
    }

    [Fact]
    public async Task ALinkToTheSameProductOrAPendingLinkIsNotASource()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var linkedToSame = Guid.CreateVersion7();
        var pending = Guid.CreateVersion7();
        var linkedToOther = Guid.CreateVersion7();
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Confirmed", "COP",
            new SeedLine(linkedToSame, scenario.VariantA),
            new SeedLine(pending, scenario.VariantA),
            new SeedLine(linkedToOther, scenario.VariantA));
        await AddLinkAsync(SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, linkedToSame, "001", scenario.VariantA, Now));
        await AddLinkAsync(
            SupplierProduct.ForNewProduct(scenario.TenantId, scenario.SupplierId, pending, "002", "Guante", "002-2", Now));
        await AddLinkAsync(SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, linkedToOther, "003", scenario.VariantB, Now));

        var sources = await ListAsync(scenario.TenantId);

        // Sólo el vínculo hacia OTRA variante viene, con su variante: el lector decide después si ese vínculo sigue vivo.
        var source = Assert.Single(sources);
        Assert.Equal(linkedToOther, source.SupplierVariantId);
        Assert.Equal(scenario.VariantB, source.LinkVariantId);
    }

    [Fact]
    public async Task CancelledOrRejectedLinesAreNotPurchasesButStillTellWhoCreatedTheProduct()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var cancelledOnly = Guid.CreateVersion7();
        var rejectedOnly = Guid.CreateVersion7();
        var cancelledAndConfirmed = Guid.CreateVersion7();
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Cancelled", "COP",
            new SeedLine(cancelledOnly, scenario.VariantA, Created: true),
            new SeedLine(cancelledAndConfirmed, scenario.VariantA, Created: true));
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(1), "Confirmed", "COP",
            new SeedLine(rejectedOnly, scenario.VariantA, Confirmed: 0m),
            new SeedLine(cancelledAndConfirmed, scenario.VariantA, Created: false));

        var sources = await ListAsync(scenario.TenantId);

        // Una cancelada o una línea rechazada no es una compra: no entra. Pero la cancelada sí dice que ese origen creó el producto.
        var source = Assert.Single(sources);
        Assert.Equal(cancelledAndConfirmed, source.SupplierVariantId);
        Assert.True(source.CreatedInCatalog);
    }

    [Fact]
    public async Task ExternalOrdersAndOtherTenantsAreLeftOut()
    {
        using var scenario = await NewScenarioAsync(Factory);
        using var foreign = await NewScenarioAsync(Factory);
        await SeedOrderAsync(
            foreign.TenantId, foreign.SupplierId, Now, "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), foreign.VariantA));
        // Una orden externa: sus líneas traen la variante propia y nunca la del proveedor.
        var external = PurchaseOrder.Create(
            scenario.TenantId,
            $"OC-{Guid.NewGuid():N}"[..14],
            scenario.SupplierId,
            null,
            "COP",
            null,
            [new PurchaseOrderLineDraft(scenario.VariantA, "SKU-A", "Camiseta", 2m, 10m, 19m)],
            Guid.CreateVersion7(),
            Now);
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>().Add(external);
            await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
        }

        var externalId = external.Id.Value;
        await ExecuteAsync(
            Factory,
            $"UPDATE purchases.purchase_order_lines SET confirmed_quantity = 2 WHERE order_id = {externalId}");
        await ExecuteAsync(Factory, $"UPDATE purchases.purchase_orders SET status = 'Confirmed' WHERE id = {externalId}");

        Assert.Empty(await ListAsync(scenario.TenantId));
        var foreignSources = await ListAsync(foreign.TenantId);
        Assert.Equal(foreign.VariantA, Assert.Single(foreignSources).VariantId);
    }
}
