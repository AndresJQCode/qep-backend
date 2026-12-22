using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Npgsql;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Tarjeta 617, CA-3 y CA-6: qué borrador elige <c>draft-lines</c> y cómo lo bloquea, por el repositorio y la base reales. Sólo sirve el
/// borrador más reciente de quien llama para ese proveedor, de su moneda y de su modo; y la fila se toma <c>FOR UPDATE</c> para que quien
/// edita, envía o borra el mismo borrador no se cruce con quien agrega una línea.
/// </summary>
public sealed class PurchaseOrderDraftPersistenceTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static PurchaseOrderLineDraft ExternalLine(Guid variantId) =>
        new(variantId, "SKU-1", "Camiseta", 2m, 10m, 19m);

    private static PurchaseOrderLineDraft LinkedLine() =>
        new(null, "ACE-1", "Aceite", 2m, 10000m, 19m, new LinkedLinePrice(Guid.CreateVersion7(), 12500m, 4.8m, 11900m));

    // Una orden ya guardada por el repositorio y el unit of work reales. Cada número es único: el índice (tenant, número) lo exige.
    private async Task<Guid> SeedAsync(
        Guid tenantId,
        Guid supplierId,
        Guid memberId,
        DateTimeOffset createdAt,
        IReadOnlyList<PurchaseOrderLineDraft> lines,
        string currency = "COP",
        Guid? supplierTenantId = null,
        Action<PurchaseOrder>? change = null)
    {
        var order = PurchaseOrder.Create(
            tenantId, $"OC-{Guid.NewGuid():N}"[..14], supplierId, supplierTenantId, currency, null, lines, memberId, createdAt);
        change?.Invoke(order);
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>().Add(order);
        await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
        return order.Id.Value;
    }

    private sealed record Found(Guid Id, IReadOnlyList<decimal?> Quantities);

    // Busca dentro de una transacción (el repositorio la exige) y la deshace al terminar.
    private async Task<Found?> FindAsync(
        Guid tenantId, Guid memberId, Guid supplierId, Guid? supplierTenantId = null, string currency = "COP")
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().BeginTransactionAsync(Ct);
        var order = await scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>()
            .FindLatestDraftForUpdateAsync(tenantId, memberId, supplierId, supplierTenantId, currency, Ct);
        return order is null ? null : new Found(order.Id.Value, [.. order.Lines.Select(line => line.Quantity)]);
    }

    [Fact]
    public async Task TheLatestOwnDraftOfTheSupplierIsChosen()
    {
        using var scenario = await NewScenarioAsync(Factory);
        using var foreign = await NewScenarioAsync(Factory);
        var other = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Otro proveedor");
        var mine = scenario.Tenant.MemberId;
        var someoneElse = Guid.CreateVersion7();
        IReadOnlyList<PurchaseOrderLineDraft> Lines() => [ExternalLine(scenario.VariantA)];

        await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now, Lines());
        var chosen = await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now.AddHours(1), Lines());
        // Todos los que siguen son más recientes y ninguno sirve: de otra persona, de otro proveedor, de otro tenant y una enviada.
        await SeedAsync(scenario.TenantId, scenario.SupplierId, someoneElse, Now.AddHours(2), Lines());
        await SeedAsync(scenario.TenantId, other, mine, Now.AddHours(3), Lines());
        await SeedAsync(foreign.TenantId, foreign.SupplierId, mine, Now.AddHours(4), [ExternalLine(foreign.VariantA)]);
        await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now.AddHours(5), Lines(), change: order => order.Send(mine, Now.AddHours(5)));

        var found = await FindAsync(scenario.TenantId, mine, scenario.SupplierId);

        Assert.Equal(chosen, found!.Id);
        Assert.Single(found.Quantities);
    }

    [Fact]
    public async Task ADraftInAnotherCurrencyOrModeIsNotChosen()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var mine = scenario.Tenant.MemberId;
        var wholesaler = Guid.CreateVersion7();

        var good = await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now, [ExternalLine(scenario.VariantA)]);
        var dollars = await SeedAsync(
            scenario.TenantId, scenario.SupplierId, mine, Now.AddHours(1), [ExternalLine(scenario.VariantA)], currency: "USD");
        var linked = await SeedAsync(
            scenario.TenantId, scenario.SupplierId, mine, Now.AddHours(2), [LinkedLine()], supplierTenantId: wholesaler);
        // Un borrador que fue vinculado y quedó externo (el mayorista se eliminó): sus líneas no traen variante propia y no sirve.
        await SeedAsync(
            scenario.TenantId, scenario.SupplierId, mine, Now.AddHours(3), [LinkedLine()], supplierTenantId: wholesaler,
            change: order => order.ReleaseSupplierTenant(Now.AddHours(3)));

        Assert.Equal(good, (await FindAsync(scenario.TenantId, mine, scenario.SupplierId))!.Id);
        Assert.Equal(dollars, (await FindAsync(scenario.TenantId, mine, scenario.SupplierId, null, "USD"))!.Id);
        Assert.Equal(linked, (await FindAsync(scenario.TenantId, mine, scenario.SupplierId, wholesaler))!.Id);
        Assert.Null(await FindAsync(scenario.TenantId, mine, scenario.SupplierId, null, "EUR"));
        Assert.Null(await FindAsync(scenario.TenantId, mine, scenario.SupplierId, Guid.CreateVersion7()));
    }

    // CA-6: mientras otra transacción tiene la fila, quien busca espera. Si esa transacción envía el borrador, la fila deja de servir al
    // confirmarse y se elige el anterior (con LIMIT 1 el motor la descartaría y devolvería cero filas aunque hubiera otro borrador).
    [Fact]
    public async Task ADraftSentWhileWaitingIsNotChosen()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var mine = scenario.Tenant.MemberId;
        var older = await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now, [ExternalLine(scenario.VariantA)]);
        var newer = await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now.AddHours(1), [ExternalLine(scenario.VariantA)]);

        await using var holder = await OpenHolderAsync(newer);
        var search = FindAsync(scenario.TenantId, mine, scenario.SupplierId);
        await WaitUntilSearchWaitsAsync(search);
        await holder.ExecuteAsync("UPDATE purchases.purchase_orders SET status = 'Sent' WHERE id = @id", newer);
        await holder.CommitAsync();

        Assert.Equal(older, (await search)!.Id);
    }

    // La orden se carga en una sentencia aparte, después del candado: lo que la otra transacción confirmó mientras se esperaba se lee.
    [Fact]
    public async Task AChangeCommittedWhileWaitingIsRead()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var mine = scenario.Tenant.MemberId;
        var draft = await SeedAsync(scenario.TenantId, scenario.SupplierId, mine, Now, [ExternalLine(scenario.VariantA)]);

        await using var holder = await OpenHolderAsync(draft);
        var search = FindAsync(scenario.TenantId, mine, scenario.SupplierId);
        await WaitUntilSearchWaitsAsync(search);
        // La otra transacción agrega una línea (copia de la que había) y sube la versión.
        await holder.ExecuteAsync(
            """
            INSERT INTO purchases.purchase_order_lines (id, order_id, ordinal, variant_id, code, name, quantity, unit_cost, tax_rate_percent, created_in_catalog)
            SELECT gen_random_uuid(), order_id, ordinal + 1, variant_id, code, name, 7, unit_cost, tax_rate_percent, false
            FROM purchases.purchase_order_lines WHERE order_id = @id;
            UPDATE purchases.purchase_orders SET version = version + 1 WHERE id = @id
            """,
            draft);
        await holder.CommitAsync();

        var found = await search;

        Assert.Equal(draft, found!.Id);
        Assert.Equal([2m, 7m], found.Quantities.Select(quantity => quantity!.Value).Order());
    }

    [Fact]
    public async Task WithoutATransactionItThrows()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await using var scope = Factory.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>().FindLatestDraftForUpdateAsync(
                scenario.TenantId, scenario.Tenant.MemberId, scenario.SupplierId, null, "COP", Ct));
    }

    // Se espera sondeando pg_stat_activity: hay una sentencia del candado de borradores esperando una fila, sin una pausa fija.
    private async Task WaitUntilSearchWaitsAsync(Task search)
    {
        var deadline = DateTimeOffset.UtcNow + WaitTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            Assert.False(search.IsCompleted, "The search finished without waiting for the locked row.");
            var waiting = await ScalarAsync<int>(
                Factory,
                $"""
                SELECT count(*)::int AS "Value" FROM pg_stat_activity
                WHERE wait_event_type = 'Lock' AND query ILIKE '%FROM purchases.purchase_orders o%FOR UPDATE OF o%'
                """);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        Assert.Fail("The search never waited for the locked row.");
    }

    private async Task<Holder> OpenHolderAsync(Guid orderId)
    {
        var connectionString = Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        var holder = new Holder(connection, transaction);
        await holder.ExecuteAsync("SELECT id FROM purchases.purchase_orders WHERE id = @id FOR UPDATE", orderId);
        return holder;
    }

    // Una transacción de otra conexión que tiene tomada la fila hasta que la prueba la confirma.
    private sealed class Holder(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async Task ExecuteAsync(string sql, Guid id)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public Task CommitAsync() => transaction.CommitAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
