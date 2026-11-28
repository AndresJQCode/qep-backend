using BuildingBlocks.Application;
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

/// <summary>T5 D-11: el ledger escribe <c>stock_balances.reserved</c>, ya sea con un <see cref="ReservationShift"/> (aparta o libera) o
/// con una entrada que lleva su asignación (<see cref="LedgerEntry.CarriesReservation"/>). El freno <c>on_hand &gt;= reserved</c> sigue
/// siendo del ledger y el único orden de bloqueo es el de <see cref="StockKeyComparer"/>.</summary>
public sealed class InventoryLedgerReservationTests
{
    private const StockStatus Available = StockStatus.Available;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<decimal> ReservedAsync(PostgreSqlContainer database, Guid location, Guid variant, Guid? lot = null) =>
        ScalarAsync<decimal>(
            database,
            """
            SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances
            WHERE location_id = @location AND variant_id = @variant AND status = 'Available' AND lot_id IS NOT DISTINCT FROM @lot::uuid
            """,
            ("location", location),
            ("variant", variant),
            ("lot", lot));

    private static LedgerBatch ShiftBatch(LedgerSetup s, params ReservationShift[] shifts) =>
        new(
            s.TenantId,
            Guid.CreateVersion7(),
            Guid.NewGuid().ToString(),
            new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null),
            [],
            shifts);

    private static StockKey KeyOf(LedgerSetup s, Guid location, Guid? variant = null, Guid? lot = null) =>
        new(s.OwnerId, location, variant ?? s.VariantId, lot, Available);

    /// <summary>Abre la asignación (fila con ubicación) y aparta su cantidad con una sola llamada al ledger, como lo hará la estrategia.</summary>
    private static async Task<Guid> AllocateAsync(
        QepApiFactory factory, LedgerSetup s, Guid location, decimal quantity, Guid? variant = null, Guid? lot = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();
        var warehouseId = s.WarehouseId;
        var reservation = Reservation.OpenLocated(
            s.TenantId, s.OwnerId, warehouseId, variant ?? s.VariantId, location, lot is { } l ? new LotId(l) : null, quantity,
            InventoryDocumentTypes.Order, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow);

        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        dbContext.Set<Reservation>().Add(reservation);
        await ledger.PostAsync(ShiftBatch(s, new ReservationShift(KeyOf(s, location, variant, lot), quantity)), Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return reservation.Id;
    }

    private static async Task ReleaseAsync(QepApiFactory factory, LedgerSetup s, Guid reservationId, decimal quantity)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();

        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var reservation = await dbContext.Set<Reservation>().SingleAsync(row => row.Id == reservationId, Ct);
        var key = new StockKey(
            reservation.OwnerId, reservation.LocationId!.Value, reservation.VariantId, reservation.LotId?.Value, Available);
        reservation.Close();
        await ledger.PostAsync(ShiftBatch(s, new ReservationShift(key, -quantity)), Ct);
        await unitOfWork.SaveChangesAsync(Ct);
    }

    private static LedgerEntry Carry(LedgerSetup s, Guid from, Guid to, decimal quantity, Guid reservationId) =>
        new(
            KeyOf(s, from),
            KeyOf(s, to),
            quantity,
            null,
            MovementReason.InternalMove,
            null,
            DateTimeOffset.UtcNow,
            carriesReservation: reservationId);

    [Fact]
    public async Task ReservingRaisesReservedAndNeverAboveOnHand()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);

        await AllocateAsync(factory, s, s.BinA, 3);

        Assert.Equal(3m, await ReservedAsync(database, s.BinA, s.VariantId));
        Assert.Equal(5m, await OnHandAsync(database, s.BinA, s.VariantId, Available));
        Assert.True(await ScalarAsync<long>(database, "SELECT count(*) FROM wms.balance_change_queue") > 0);

        // Lo disponible es 2: apartar 3 más no cabe y no deja nada escrito.
        var error = await Assert.ThrowsAsync<StockInsufficientException>(() => AllocateAsync(factory, s, s.BinA, 3));
        Assert.Equal(2m, (decimal)error.ProblemExtensions["available"]!);
        Assert.Equal(3m, await ReservedAsync(database, s.BinA, s.VariantId));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.reservations WHERE location_id IS NOT NULL"));

        // Sin saldo en la ubicación tampoco hay nada que apartar.
        await Assert.ThrowsAsync<StockInsufficientException>(() => AllocateAsync(factory, s, s.Receiving, 1));
        Assert.Equal(0L, await ScalarAsync<long>(
            database, "SELECT count(*) FROM wms.stock_balances WHERE location_id = @l", ("l", s.Receiving)));
    }

    [Fact]
    public async Task ReleasingLowersReserved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 3);

        await ReleaseAsync(factory, s, reservationId, 3);

        Assert.Equal(0m, await ReservedAsync(database, s.BinA, s.VariantId));
        Assert.Equal(5m, await OnHandAsync(database, s.BinA, s.VariantId, Available));
        Assert.Equal("Released", await ScalarAsync<string>(
            database, "SELECT status FROM wms.reservations WHERE id = @id", ("id", reservationId)));

        // Soltar más de lo apartado es un descuadre del llamador, no un caso de usuario: nada queda escrito.
        var second = await AllocateAsync(factory, s, s.BinA, 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReleaseAsync(factory, s, second, 2));
        Assert.Equal(1m, await ReservedAsync(database, s.BinA, s.VariantId));
    }

    [Fact]
    public async Task AMoveCannotTakeWhatIsReserved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        await AllocateAsync(factory, s, s.BinA, 4);

        var move = Entry(s, s.BinA, Available, s.Receiving, Available, 2, MovementReason.InternalMove);
        var error = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(factory, Batch(s, move)));

        Assert.Equal("wms.stock.reserved", error.Code);
        Assert.Equal(5m, await OnHandAsync(database, s.BinA, s.VariantId, Available));

        // Lo que sobra por encima de lo apartado sí se mueve.
        await PostAsync(factory, Batch(s, Entry(s, s.BinA, Available, s.Receiving, Available, 1, MovementReason.InternalMove)));
        Assert.Equal(4m, await OnHandAsync(database, s.BinA, s.VariantId, Available));
        Assert.Equal(4m, await ReservedAsync(database, s.BinA, s.VariantId));
    }

    [Fact]
    public async Task ACarriedReservationMovesWithTheStockInOneStatement()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 4);

        // Sin llevarla, mover 4 invadiría lo apartado.
        await Assert.ThrowsAnyAsync<DomainException>(() =>
            PostAsync(factory, Batch(s, Entry(s, s.BinA, Available, s.Receiving, Available, 4, MovementReason.InternalMove))));

        await PostAsync(factory, Batch(s, Carry(s, s.BinA, s.Receiving, 4, reservationId)));

        Assert.Equal(1m, await OnHandAsync(database, s.BinA, s.VariantId, Available));
        Assert.Equal(0m, await ReservedAsync(database, s.BinA, s.VariantId));
        Assert.Equal(4m, await OnHandAsync(database, s.Receiving, s.VariantId, Available));
        Assert.Equal(4m, await ReservedAsync(database, s.Receiving, s.VariantId));
        // La fila conserva su id y sólo cambia de ubicación.
        Assert.Equal(s.Receiving, await ScalarAsync<Guid>(
            database, "SELECT location_id FROM wms.reservations WHERE id = @id AND status = 'Open'", ("id", reservationId)));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.reservations WHERE location_id IS NOT NULL"));
    }

    [Fact]
    public async Task APartiallyCarriedReservationLeavesTheRestAtOrigin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 4);

        await PostAsync(factory, Batch(s, Carry(s, s.BinA, s.Receiving, 3, reservationId)));

        Assert.Equal(1m, await ReservedAsync(database, s.BinA, s.VariantId));
        Assert.Equal(3m, await ReservedAsync(database, s.Receiving, s.VariantId));
        Assert.Equal(3m, await ScalarAsync<decimal>(
            database, "SELECT quantity FROM wms.reservations WHERE id = @id", ("id", reservationId)));
        Assert.Equal(1m, await ScalarAsync<decimal>(
            database,
            "SELECT quantity FROM wms.reservations WHERE id <> @id AND location_id = @l AND status = 'Open'",
            ("id", reservationId),
            ("l", s.BinA)));
    }

    [Fact]
    public async Task AReservationNeverLeavesOnHandBelowReserved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 5);

        var debit = await Assert.ThrowsAnyAsync<DomainException>(() =>
            PostAsync(factory, Batch(s, Entry(s, s.BinA, Available, s.Receiving, Available, 1, MovementReason.InternalMove))));
        Assert.Equal("wms.stock.reserved", debit.Code);

        // Una asignación que no está en el origen del movimiento no puede viajar.
        // Tras el bloqueo se revalida y el desajuste es un 409 de dominio, nunca un 500.
        await Assert.ThrowsAsync<ResourceConflictException>(() =>
            PostAsync(factory, Batch(s, Carry(s, s.Receiving, s.BinA, 1, reservationId))));
        // Ni una cerrada.
        await ReleaseAsync(factory, s, reservationId, 5);
        await Assert.ThrowsAsync<ResourceConflictException>(() =>
            PostAsync(factory, Batch(s, Carry(s, s.BinA, s.Receiving, 1, reservationId))));

        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.stock_balances WHERE on_hand < reserved AND NOT allows_negative"));
    }

    [Fact]
    public async Task TwoBatchesWithReservationsInOppositeOrderNeverDeadlock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Lot");
        var l1 = await CreateLotAsync(factory, s, s.VariantId, "L1");
        var l2 = await CreateLotAsync(factory, s, s.VariantId, "L2");
        var v2 = await CreateVariantAsync(factory, "V2", null, [12]);
        await StockAsync(factory, s, s.BinA, 100, lot: l1);
        await StockAsync(factory, s, s.BinA, 100, lot: l2);
        await StockAsync(factory, s, s.Receiving, 100, lot: l1);
        await StockAsync(factory, s, s.BinA, 100, variant: v2);
        await StockAsync(factory, s, s.Receiving, 100, variant: v2);

        // Cada lote mezcla un movimiento y tres apartados sobre las mismas claves, listadas en orden contrario.
        LedgerBatch First() => new(
            s.TenantId, Guid.CreateVersion7(), Guid.NewGuid().ToString(),
            new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null),
            [Entry(s, s.BinA, Available, s.Receiving, Available, 1, lot: l1)],
            [
                new ReservationShift(KeyOf(s, s.BinA, lot: l2), 1),
                new ReservationShift(KeyOf(s, s.Receiving, lot: l1), 1),
                new ReservationShift(KeyOf(s, s.BinA, v2), 1),
            ]);
        LedgerBatch Second() => new(
            s.TenantId, Guid.CreateVersion7(), Guid.NewGuid().ToString(),
            new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null),
            [Entry(s, s.Receiving, Available, s.BinA, Available, 1, lot: l1)],
            [
                new ReservationShift(KeyOf(s, s.BinA, v2), 1),
                new ReservationShift(KeyOf(s, s.Receiving, lot: l1), 1),
                new ReservationShift(KeyOf(s, s.BinA, lot: l2), 1),
            ]);

        // Un 40P01 sube como excepción y Task.WhenAll la deja caer acá.
        await Task.WhenAll(Enumerable.Range(0, 15).SelectMany(_ => new[]
        {
            Task.Run(() => PostAsync(factory, First()), Ct),
            Task.Run(() => PostAsync(factory, Second()), Ct),
        }));

        Assert.Equal(30m, await ReservedAsync(database, s.BinA, s.VariantId, l2));
        Assert.Equal(30m, await ReservedAsync(database, s.Receiving, s.VariantId, l1));
        Assert.Equal(30m, await ReservedAsync(database, s.BinA, v2));
        Assert.Equal(100m, await OnHandAsync(database, s.BinA, s.VariantId, Available, l1));
    }

    [Fact]
    public async Task TwoConcurrentCarriesOfTheSameAllocationMoveItOnlyOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 10);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 4);

        // Las dos leen la asignación antes de que ninguna tome los saldos: la que pierde tiene que revalidar tras el bloqueo y responder
        // 409 de dominio, no mover de más ni caer en una InvalidOperationException (500).
        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try
            {
                await PostAsync(factory, Batch(s, Carry(s, s.BinA, s.Receiving, 4, reservationId)));
                return (Exception?)null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }, Ct)));

        Assert.Single(attempts, attempt => attempt is null);
        var failure = Assert.IsAssignableFrom<ResourceConflictException>(Assert.Single(attempts, attempt => attempt is not null));
        Assert.Equal("wms.reservation.changed", failure.Code);
        Assert.Equal(4m, await ReservedAsync(database, s.Receiving, s.VariantId));
        Assert.Equal(0m, await ReservedAsync(database, s.BinA, s.VariantId));
        Assert.Equal(4m, await OnHandAsync(database, s.Receiving, s.VariantId, Available));
    }

    [Fact]
    public async Task AReservationOnlyLivesOnAvailableStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 2);

        var shift = Assert.Throws<WmsDomainException>(() =>
            new ReservationShift(new StockKey(s.OwnerId, s.BinA, s.VariantId, null, StockStatus.Quarantine), 1));
        Assert.Equal("wms.stock.status_invalid", shift.Code);

        var carry = new LedgerEntry(
            new StockKey(s.OwnerId, s.BinA, s.VariantId, null, StockStatus.Available),
            new StockKey(s.OwnerId, s.Receiving, s.VariantId, null, StockStatus.Quarantine),
            1,
            null,
            MovementReason.InternalMove,
            null,
            DateTimeOffset.UtcNow,
            carriesReservation: reservationId);
        var error = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(factory, Batch(s, carry)));
        Assert.Equal("wms.stock.status_invalid", error.Code);
        Assert.Equal(2m, await ReservedAsync(database, s.BinA, s.VariantId));
    }

    [Fact]
    public async Task AShiftObeysTheTrackingRulesAndTheLotOfItsKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // El perfil se fija con versión 0: antes de que el ledger cree el de defecto.
        var tracked = await CreateVariantAsync(factory, "V2", null, [12]);
        var other = await CreateVariantAsync(factory, "V3", null, [12]);
        await SetTrackingAsync(s.Manager, tracked, "Lot");
        await SetTrackingAsync(s.Manager, other, "Lot");
        var lotOfOther = await CreateLotAsync(factory, s, other, "X1");
        var unknownLot = await ScalarAsync<Guid>(database, "SELECT gen_random_uuid()");

        // Sin seguimiento por lote, una clave con lote no se aparta.
        var notAllowed = await Assert.ThrowsAnyAsync<DomainException>(() =>
            PostAsync(factory, ShiftBatch(s, new ReservationShift(KeyOf(s, s.BinA, lot: unknownLot), 1))));
        Assert.Equal("wms.lot.not_allowed", notAllowed.Code);

        var required = await Assert.ThrowsAnyAsync<DomainException>(() =>
            PostAsync(factory, ShiftBatch(s, new ReservationShift(KeyOf(s, s.BinA, tracked), 1))));
        Assert.Equal("wms.lot.required", required.Code);

        // Un lote que no existe, o que es de otra variante, no es un 23503 ni un 500.
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            PostAsync(factory, ShiftBatch(s, new ReservationShift(KeyOf(s, s.BinA, tracked, unknownLot), 1))));
        Assert.Equal("wms.lot.not_found", missing.Code);
        var foreign = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            PostAsync(factory, ShiftBatch(s, new ReservationShift(KeyOf(s, s.BinA, tracked, lotOfOther), 1))));
        Assert.Equal("wms.lot.not_found", foreign.Code);
    }

    [Fact]
    public async Task ReversingAMovementThatCarriedAnAllocationLeavesTheAllocationAtTheDestination()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 5);
        var reservationId = await AllocateAsync(factory, s, s.BinA, 4);
        var carry = Carry(s, s.BinA, s.Receiving, 4, reservationId);
        var posting = await PostAsync(factory, Batch(s, carry));

        // El reverso no lleva la asignación: queda en el destino y el freno decide si el saldo todavía puede darla.
        var reversal = LedgerEntry.Reverse(carry, posting.MovementIds.Single(), carry.OccurredAt, DateTimeOffset.UtcNow, null);
        var error = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(factory, Batch(s, reversal)));

        Assert.Equal("wms.stock.reserved", error.Code);
        Assert.Equal(4m, await ReservedAsync(database, s.Receiving, s.VariantId));
        Assert.Equal(4m, await OnHandAsync(database, s.Receiving, s.VariantId, Available));
        Assert.Equal(s.Receiving, await ScalarAsync<Guid>(
            database, "SELECT location_id FROM wms.reservations WHERE id = @id AND status = 'Open'", ("id", reservationId)));
    }

    [Fact]
    public async Task TaskLinesCanPointAtAReservationWithARestrictForeignKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await ArrangeAsync(database, factory);

        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'wms' AND table_name = 'task_lines' AND column_name = 'reservation_id' AND is_nullable = 'YES'"));
        Assert.Equal(
            "r",
            await ScalarAsync<string>(
                database,
                "SELECT confdeltype::text FROM pg_constraint WHERE conname = 'FK_task_lines_reservation'"));
    }
}
