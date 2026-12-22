using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Npgsql;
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

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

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

    // Tarjeta 686: los datos del origen son los de la última línea comprada: la de mayor ordinal dentro de la orden más reciente que es una
    // compra. Una orden cancelada, aunque sea posterior, no cuenta como compra y no le presta ni el código, ni el nombre, ni el costo.
    [Fact]
    public async Task TheDataComeFromTheLatestPurchasedLine()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariant = Guid.CreateVersion7();
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Confirmed", "USD",
            new SeedLine(supplierVariant, scenario.VariantA, Cost: 100m, Code: "A-1", Name: "Primera línea"),
            new SeedLine(supplierVariant, scenario.VariantA, Cost: 175m, Code: "A-2", Name: "Segunda línea"));
        await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(3), "Cancelled", "COP",
            new SeedLine(supplierVariant, scenario.VariantA, Cost: 999m, Code: "CANCELADA", Name: "Línea cancelada"));

        var source = Assert.Single(await ListAsync(scenario.TenantId));

        Assert.Equal(("A-2", "Segunda línea", "USD", 175m), (source.Code, source.Name, source.Currency, source.UnitCost));
        Assert.Equal(Now, source.FirstOrderedAt);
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

    // ----- Bloquear las órdenes confirmadas de una variante (CA-5) -----

    private async Task<IReadOnlyList<PurchaseOrder>> LockedOrdersAsync(Guid tenantId, Guid variantId, Func<Task> whileLocked)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().BeginTransactionAsync(Ct);
        var orders = await scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>()
            .ListConfirmedByVariantForUpdateAsync(tenantId, variantId, Ct);
        await whileLocked();
        return orders;
    }

    // Una fila bloqueada por otra transacción hace fallar a un FOR UPDATE NOWAIT (55P03); una libre no.
    private async Task<bool> IsLockedAsync(Guid orderId)
    {
        await using var connection = new NpgsqlConnection(Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM purchases.purchase_orders WHERE id = @id FOR UPDATE NOWAIT", connection, transaction);
        command.Parameters.AddWithValue("id", orderId);
        try
        {
            await command.ExecuteScalarAsync(Ct);
            return false;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return true;
        }
    }

    [Fact]
    public async Task OnlyConfirmedOrdersWithThatVariantAreLocked()
    {
        using var scenario = await NewScenarioAsync(Factory);
        using var foreign = await NewScenarioAsync(Factory);
        var first = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Confirmed", "COP",
            new SeedLine(Guid.CreateVersion7(), scenario.VariantA), new SeedLine(Guid.CreateVersion7(), scenario.VariantB));
        var second = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(1), "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), scenario.VariantA));
        var received = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(2), "Received", "COP", new SeedLine(Guid.CreateVersion7(), scenario.VariantA));
        var otherVariant = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(3), "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), scenario.VariantB));
        var otherTenant = await SeedOrderAsync(
            foreign.TenantId, foreign.SupplierId, Now, "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), foreign.VariantA));
        var locked = new Dictionary<Guid, bool>();

        var orders = await LockedOrdersAsync(
            scenario.TenantId,
            scenario.VariantA,
            async () =>
            {
                foreach (var id in new[] { first, second, received, otherVariant, otherTenant })
                {
                    locked[id] = await IsLockedAsync(id);
                }
            });

        // En orden de id, con las líneas cargadas; sólo las dos confirmadas con la variante; y sólo ésas quedan bloqueadas.
        Assert.Equal(new[] { first, second }.Order(), orders.Select(order => order.Id.Value));
        Assert.Equal(new[] { first, second }.Order(), locked.Where(pair => pair.Value).Select(pair => pair.Key).Order());
        Assert.Equal(2, orders.Single(order => order.Id.Value == first).Lines.Count);
    }

    // G-1: el mayorista se eliminó (supplier_tenant_id en null) y la orden conserva estado y líneas: también se bloquea y se lista.
    [Fact]
    public async Task AConfirmedOrderWhoseWholesalerWasReleasedIsLocked()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var released = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), scenario.VariantA));
        await ExecuteAsync(Factory, $"UPDATE purchases.purchase_orders SET supplier_tenant_id = NULL, linked_order_id = NULL WHERE id = {released}");
        var isLocked = false;

        var orders = await LockedOrdersAsync(scenario.TenantId, scenario.VariantA, async () => isLocked = await IsLockedAsync(released));

        Assert.Equal([released], orders.Select(order => order.Id.Value));
        Assert.Null(orders.Single().SupplierTenantId);
        Assert.True(isLocked);
    }

    // Con la fila bloqueada por quien recibe, esta espera; cuando la recepción gana, la orden ya no es Confirmed y no sale.
    [Fact]
    public async Task AnOrderReceivedWhileWaitingIsLeftOut()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var stays = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now, "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), scenario.VariantA));
        var received = await SeedOrderAsync(
            scenario.TenantId, scenario.SupplierId, Now.AddDays(1), "Confirmed", "COP", new SeedLine(Guid.CreateVersion7(), scenario.VariantA));
        var connectionString = Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(Ct);
        await using var holderTransaction = await holder.BeginTransactionAsync(Ct);
        await using (var take = new NpgsqlCommand(
            "SELECT id FROM purchases.purchase_orders WHERE id = @id FOR UPDATE", holder, holderTransaction))
        {
            take.Parameters.AddWithValue("id", received);
            await take.ExecuteNonQueryAsync(Ct);
        }

        var search = LockedOrdersAsync(scenario.TenantId, scenario.VariantA, () => Task.CompletedTask);
        await WaitUntilSearchWaitsAsync(search);
        await using (var receive = new NpgsqlCommand(
            "UPDATE purchases.purchase_orders SET status = 'Received' WHERE id = @id", holder, holderTransaction))
        {
            receive.Parameters.AddWithValue("id", received);
            await receive.ExecuteNonQueryAsync(Ct);
        }

        await holderTransaction.CommitAsync(Ct);

        Assert.Equal([stays], (await search).Select(order => order.Id.Value));
    }

    [Fact]
    public async Task WithoutATransactionItThrows()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await using var scope = Factory.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>()
                .ListConfirmedByVariantForUpdateAsync(scenario.TenantId, scenario.VariantA, Ct));
    }

    // Se espera sondeando pg_locks: hay una sentencia del bloqueo de órdenes con un candado que no se concede, sin una pausa fija.
    private async Task WaitUntilSearchWaitsAsync(Task search)
    {
        var deadline = DateTimeOffset.UtcNow + WaitTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            Assert.False(search.IsCompleted, "The search finished without waiting for the locked row.");
            var waiting = await ScalarAsync<int>(
                Factory,
                $"""
                SELECT count(*)::int AS "Value" FROM pg_stat_activity a
                JOIN pg_locks l ON l.pid = a.pid AND NOT l.granted
                WHERE a.query ILIKE '%FROM purchases.purchase_orders o%FOR UPDATE OF o%'
                """);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        Assert.Fail("The search never waited for the locked row.");
    }
}
