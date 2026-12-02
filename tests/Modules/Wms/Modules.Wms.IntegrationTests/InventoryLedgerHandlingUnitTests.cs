using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec T7 §5.3 (D-8, §11.3-§11.4): el ledger acepta placas. Bloquea sus filas antes que los saldos, verifica «una placa, una
/// ubicación» al final del lote, no deja entrar nada a una placa cerrada y lleva la asignación dentro de la placa en la misma ubicación sin
/// perder ni duplicar stock.</summary>
public sealed class InventoryLedgerHandlingUnitTests
{
    private const StockStatus Available = StockStatus.Available;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StockKey Loose(LedgerSetup s, Guid location) => new(s.OwnerId, location, s.VariantId, null, Available);

    private static StockKey Boxed(LedgerSetup s, Guid location, Guid unit) => Loose(s, location) with { HandlingUnitId = unit };

    private static Task<decimal> ReservedAsync(PostgreSqlContainer database, StockKey key) =>
        ScalarAsync<decimal>(
            database,
            """
            SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances
            WHERE location_id = @location AND variant_id = @variant AND status = 'Available'
              AND handling_unit_id IS NOT DISTINCT FROM @unit::uuid
            """,
            ("location", key.LocationId),
            ("variant", key.VariantId),
            ("unit", key.HandlingUnitId));

    private static LedgerBatch Batch(LedgerSetup s, IReadOnlyList<LedgerEntry> entries, IReadOnlyList<ReservationShift>? shifts = null) =>
        new(
            s.TenantId,
            Guid.CreateVersion7(),
            Guid.NewGuid().ToString(),
            new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null),
            entries,
            shifts ?? []);

    private static LedgerEntry Move(StockKey from, StockKey to, decimal quantity, Guid? carries = null) =>
        new(from, to, quantity, null, MovementReason.Pack, null, DateTimeOffset.UtcNow, carriesReservation: carries);

    private static async Task<LedgerPosting> PostAsync(QepApiFactory factory, LedgerBatch batch)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var posting = await ledger.PostAsync(batch, Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return posting;
    }

    /// <summary>Abre la asignación en una ubicación y la aparta, como lo hace la estrategia.</summary>
    private static async Task<Guid> AllocateAsync(QepApiFactory factory, LedgerSetup s, Guid location, decimal quantity)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();
        var reservation = Reservation.OpenLocated(
            s.TenantId, s.OwnerId, s.WarehouseId, s.VariantId, location, null, quantity, InventoryDocumentTypes.Order,
            Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        dbContext.Set<Reservation>().Add(reservation);
        await ledger.PostAsync(Batch(s, [], [new ReservationShift(Loose(s, location), quantity)]), Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return reservation.Id;
    }

    [Fact]
    public async Task PackingMovesLooseStockIntoTheUnitWithItsReservation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservation = await AllocateAsync(factory, s, s.BinA, 3);
        var box = await SeedHandlingUnitAsync(database, s, s.BinA, "Building");

        var posting = await PostAsync(factory, Batch(s, [Move(Loose(s, s.BinA), Boxed(s, s.BinA, box), 2, reservation)]));

        // Nada se pierde ni se duplica: 5 en la ubicación, 3 apartados, repartidos entre lo suelto y la placa.
        Assert.Equal((3m, 2m), (await OnHandAsync(database, Loose(s, s.BinA)), await OnHandAsync(database, Boxed(s, s.BinA, box))));
        Assert.Equal((1m, 2m), (await ReservedAsync(database, Loose(s, s.BinA)), await ReservedAsync(database, Boxed(s, s.BinA, box))));
        Assert.Equal(
            $"2|{box}",
            await ScalarAsync<string>(
                database,
                "SELECT trim_scale(quantity)::text || '|' || handling_unit_id::text FROM wms.reservations WHERE id = @id",
                ("id", reservation)));
        var rest = Assert.Single(posting.ReservationRests!).Value;
        Assert.Equal(
            "1|",
            await ScalarAsync<string>(
                database,
                "SELECT trim_scale(quantity)::text || '|' || coalesce(handling_unit_id::text, '') FROM wms.reservations WHERE id = @id",
                ("id", rest)));
        Assert.Equal(
            box,
            await ScalarAsync<Guid>(database, "SELECT to_handling_unit_id FROM wms.stock_movements WHERE reason = 'Pack'"));
    }

    [Fact]
    public async Task AUnitCannotEndInTwoLocations()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 4);
        var box = await SeedHandlingUnitAsync(database, s, s.BinA, "Building");
        await PostAsync(factory, Batch(s, [Move(Loose(s, s.BinA), Boxed(s, s.BinA, box), 4)]));

        // Mitad a otra ubicación: la placa quedaría en dos.
        var half = await Assert.ThrowsAsync<HandlingUnitSplitLocationException>(
            () => PostAsync(factory, Batch(s, [Move(Boxed(s, s.BinA, box), Boxed(s, s.Receiving, box), 2)])));
        Assert.Equal(WmsErrorCodes.HandlingUnitSplitLocation, half.Code);
        Assert.Equal(HandlingUnit.CodeOf(box), half.ProblemExtensions["handlingUnitCode"]);

        // Entera, pero sin mover antes la placa: quedaría fuera de su ubicación.
        await Assert.ThrowsAsync<HandlingUnitSplitLocationException>(
            () => PostAsync(factory, Batch(s, [Move(Boxed(s, s.BinA, box), Boxed(s, s.Receiving, box), 4)])));

        // Nada quedó escrito.
        Assert.Equal((4m, 0m), (await OnHandAsync(database, Boxed(s, s.BinA, box)), await OnHandAsync(database, Boxed(s, s.Receiving, box))));

        // Con la placa movida antes, sí.
        await ExecuteAsync(database, "UPDATE wms.handling_units SET current_location_id = @l WHERE id = @id", ("l", s.Receiving), ("id", box));
        await PostAsync(factory, Batch(s, [Move(Boxed(s, s.BinA, box), Boxed(s, s.Receiving, box), 4)]));
        Assert.Equal(4m, await OnHandAsync(database, Boxed(s, s.Receiving, box)));
    }

    [Fact]
    public async Task AClosedUnitReceivesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 4);
        var box = await SeedHandlingUnitAsync(database, s, s.BinA, "Closed");

        var error = await Assert.ThrowsAsync<WmsDomainException>(
            () => PostAsync(factory, Batch(s, [Move(Loose(s, s.BinA), Boxed(s, s.BinA, box), 1)])));

        Assert.Equal(WmsErrorCodes.HandlingUnitClosed, error.Code);
        Assert.Equal(4m, await OnHandAsync(database, Loose(s, s.BinA)));
    }

    [Fact]
    public async Task AnUnknownUnitIsInvalid()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 4);

        var error = await Assert.ThrowsAsync<WmsDomainException>(
            () => PostAsync(factory, Batch(s, [Move(Loose(s, s.BinA), Boxed(s, s.BinA, Guid.CreateVersion7()), 1)])));

        Assert.Equal(WmsErrorCodes.HandlingUnitInvalid, error.Code);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE reason = 'Pack'"));
    }

    // §7: placas (FOR UPDATE por id) antes que los saldos. Mientras otra transacción tiene la fila de la placa, el lote espera sin haber
    // tomado ningún saldo: una tercera transacción puede bloquear el saldo de origen sin esperar.
    [Fact]
    public async Task TheUnitRowIsLockedBeforeTheBalances()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 4);
        var box = await SeedHandlingUnitAsync(database, s, s.BinA, "Building");

        await using var holder = new Npgsql.NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var holding = await holder.BeginTransactionAsync(Ct);
        await using (var lockUnit = new Npgsql.NpgsqlCommand("SELECT 1 FROM wms.handling_units WHERE id = @id FOR UPDATE", holder, holding))
        {
            lockUnit.Parameters.AddWithValue("id", box);
            await lockUnit.ExecuteNonQueryAsync(Ct);
        }

        var posting = PostAsync(factory, Batch(s, [Move(Loose(s, s.BinA), Boxed(s, s.BinA, box), 1)]));
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.False(posting.IsCompleted);

        await using (var probe = new Npgsql.NpgsqlConnection(database.GetConnectionString()))
        {
            await probe.OpenAsync(Ct);
            await using var probing = await probe.BeginTransactionAsync(Ct);
            await using var nowait = new Npgsql.NpgsqlCommand(
                "SELECT 1 FROM wms.stock_balances WHERE location_id = @l AND handling_unit_id IS NULL FOR UPDATE NOWAIT", probe, probing);
            nowait.Parameters.AddWithValue("l", s.BinA);
            await nowait.ExecuteNonQueryAsync(Ct);
            await probing.RollbackAsync(Ct);
        }

        await holding.CommitAsync(Ct);
        await posting;
        Assert.Equal(1m, await OnHandAsync(database, Boxed(s, s.BinA, box)));
    }
}
