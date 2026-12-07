using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Tasks;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El lector de la reubicación (spec 2026-12-07 §7.2) contra el esquema migrado: amarra los nombres de columna del SQL
/// (renombrar una compila y rompe) y los filtros del picking.</summary>
public sealed class RelocationReadStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheReadStoreReadsTheMigratedSchema()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "None");
        var destination = await TaskTestSupport.CreateDestinationAsync(s);
        var withClosedUnit = await TaskTestSupport.CreateDestinationAsync(s, "C-01-01");
        await StockAsync(factory, s, s.BinA, 5m);
        await TaskTestSupport.SaveAsync(factory, TaskTestSupport.NewMove(s, s.BinA, destination, 2m));
        // Una tarea cancelada no deja líneas abiertas que cuenten.
        var cancelled = TaskTestSupport.NewMove(s, s.BinA, withClosedUnit, 1m);
        cancelled.Cancel("prueba", Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await TaskTestSupport.SaveAsync(factory, cancelled);
        await ExecuteAsync(database, "UPDATE wms.locations SET storage_classes = ARRAY['FRIO','SECO'] WHERE id = @id", ("id", s.BinA));
        // Dos placas abiertas en el destino (una sola ubicación en la respuesta) y una cerrada, que no cuenta.
        await SeedHandlingUnitAsync(database, s, destination);
        await SeedHandlingUnitAsync(database, s, destination, "Building");
        await SeedHandlingUnitAsync(database, s, withClosedUnit, "Closed");

        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRelocationReadStore>();

        var balances = await store.ListBalancesAsync(s.TenantId, s.WarehouseId, Ct);
        Assert.Equal(
            new RelocationBalanceFact(s.BinA, s.OwnerId, s.VariantId, null, "Available", null, 5m, 0m),
            Assert.Single(balances, balance => balance.LocationId == s.BinA));

        Assert.Equal(
            new RelocationOpenTaskLineFact(s.BinA, destination, s.VariantId, null),
            Assert.Single(await store.ListOpenTaskLinesAsync(s.TenantId, s.WarehouseId, Ct)));

        var traits = await store.ListLocationTraitsAsync(s.TenantId, s.WarehouseId, Ct);
        var bin = Assert.Single(traits, trait => trait.Id == s.BinA);
        Assert.True(bin.AllowsPicking);
        Assert.Equal(["FRIO", "SECO"], bin.StorageClasses);
        Assert.Empty(Assert.Single(traits, trait => trait.Id == destination).StorageClasses);

        Assert.Equal(
            new RelocationVariantFact(s.VariantId, "FRIO", 1.5m, null),
            Assert.Single(await store.ListVariantTraitsAsync(s.TenantId, [s.VariantId, Guid.CreateVersion7()], Ct)));

        Assert.Equal([destination], await store.ListHandlingUnitLocationsAsync(s.TenantId, s.WarehouseId, Ct));

        // Otro tenant no lee nada.
        var elsewhere = Guid.CreateVersion7();
        Assert.Empty(await store.ListBalancesAsync(elsewhere, s.WarehouseId, Ct));
        Assert.Empty(await store.ListOpenTaskLinesAsync(elsewhere, s.WarehouseId, Ct));
        Assert.Empty(await store.ListLocationTraitsAsync(elsewhere, s.WarehouseId, Ct));
        Assert.Empty(await store.ListVariantTraitsAsync(elsewhere, [s.VariantId], Ct));
        Assert.Empty(await store.ListHandlingUnitLocationsAsync(elsewhere, s.WarehouseId, Ct));
    }

    [Fact]
    public async Task PickLinesCountDistinctTaskLinesAndSkipHandlingAndReversals()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var handling = await ScalarAsync<Guid>(
            database, "SELECT handling_location_id FROM wms.warehouses WHERE id = @w", ("w", s.WarehouseId));
        var other = Guid.CreateVersion7();
        var now = new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
        var (line1, line2) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // Una línea tomada en dos veces, otra línea y un movimiento sin línea: tres líneas desde el bin, la primera hace 20 días.
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now.AddDays(-20), line1);
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now.AddDays(-19), line1);
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now.AddDays(-5), line2);
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now.AddDays(-4), null);
        // Otra variante, desde la misma ubicación.
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now.AddDays(-1), null, variant: other);
        // No cuentan: la entrega HANDLING -> estación, otro motivo, una reversa y lo que queda fuera de [desde, hasta).
        await SeedMovementAsync(database, s, handling, s.Receiving, "Pick", now.AddDays(-3), Guid.CreateVersion7());
        await SeedMovementAsync(database, s, s.BinA, handling, "InternalMove", now.AddDays(-3), Guid.CreateVersion7());
        await SeedMovementAsync(
            database, s, s.BinA, handling, "Pick", now.AddDays(-2), Guid.CreateVersion7(), reverses: Guid.CreateVersion7());
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now.AddDays(-100), Guid.CreateVersion7());
        await SeedMovementAsync(database, s, s.BinA, handling, "Pick", now, Guid.CreateVersion7());

        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRelocationReadStore>();

        var picks = await store.ListPickLinesAsync(s.TenantId, s.WarehouseId, now.AddDays(-90), now, Ct);

        Assert.Equal(
            [
                new RelocationPickFact(s.VariantId, s.BinA, 3, now.AddDays(-20)),
                new RelocationPickFact(other, s.BinA, 1, now.AddDays(-1)),
            ],
            picks.OrderByDescending(pick => pick.Lines));
        Assert.Empty(await store.ListPickLinesAsync(Guid.CreateVersion7(), s.WarehouseId, now.AddDays(-90), now, Ct));
        Assert.Empty(await store.ListPickLinesAsync(s.TenantId, Guid.CreateVersion7(), now.AddDays(-90), now, Ct));
    }

    // Insertar sí se puede: el trigger del libro sólo impide cambiar o borrar.
    private static async Task SeedMovementAsync(
        PostgreSqlContainer database,
        LedgerSetup s,
        Guid from,
        Guid to,
        string reason,
        DateTimeOffset occurredAt,
        Guid? documentLine,
        Guid? variant = null,
        Guid? reverses = null) =>
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.stock_movements
                (id, tenant_id, owner_id, variant_id, from_location_id, from_status, to_location_id, to_status, quantity, reason,
                 document_line_id, reverses_movement_id, reverses_occurred_at, batch_id, idempotency_key, actor_id, actor_type,
                 occurred_at, recorded_at)
            VALUES
                (@id, @tenant, @owner, @variant, @from, 'Available', @to, 'Available', 1, @reason,
                 @line::uuid, @reverses::uuid, CASE WHEN @reverses::uuid IS NULL THEN NULL ELSE @at END, @batch, @key, @actor, 'Human',
                 @at, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("tenant", s.TenantId),
            ("owner", s.OwnerId),
            ("variant", variant ?? s.VariantId),
            ("from", from),
            ("to", to),
            ("reason", reason),
            ("line", documentLine),
            ("reverses", reverses),
            ("batch", Guid.CreateVersion7()),
            ("key", Guid.NewGuid().ToString()),
            ("actor", Guid.Parse(SubjectId)),
            ("at", occurredAt));
}
