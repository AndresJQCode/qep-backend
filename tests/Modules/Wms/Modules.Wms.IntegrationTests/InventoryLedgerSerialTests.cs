using BuildingBlocks.Domain;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec serie R1: el ledger por serie contra el esquema real. Una entrada lleva sus series, el ledger escribe un movimiento por
/// serie, bloquea las series por id y verifica que cada una esté en el origen; una placa entera viaja con sus series sin escanear.</summary>
public sealed class InventoryLedgerSerialTests
{
    private const StockStatus Available = StockStatus.Available;
    private const StockStatus Received = StockStatus.Received;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SerialMovesOnlyFromWhereItIs()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var serial = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);

        var wrong = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(
            factory, Batch(s, SerialEntry(s, s.Receiving, s.BinA, [serial]))));
        Assert.Equal("wms.serial.not_at_location", wrong.Code);

        await PostAsync(factory, Batch(s, SerialEntry(s, s.BinA, s.Receiving, [serial])));

        Assert.Equal(s.Receiving, await LocationOfAsync(database, serial));
        Assert.Equal(1m, await OnHandAsync(database, s.Receiving, s.VariantId, Available));
    }

    // Una entrada con N series escribe N movimientos de cantidad 1, cada uno con su serie (§5.1).
    [Fact]
    public async Task AnEntryWithTwoSerialsWritesOneMovementPerSerial()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var a = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        var b = await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA);

        var posting = await PostAsync(factory, Batch(s, SerialEntry(s, s.BinA, s.Receiving, [a, b])));

        Assert.Equal(2, posting.MovementIds.Count);
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.stock_movements WHERE id = ANY(@ids) AND quantity = 1 AND serial_unit_id IS NOT NULL",
                ("ids", posting.MovementIds.ToArray())));
        Assert.Equal(2m, await OnHandAsync(database, s.Receiving, s.VariantId, Available));
    }

    [Fact]
    public async Task TwoBatchesWithTheSameSerialSerialize()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var serial = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            try
            {
                await PostAsync(factory, Batch(s, SerialEntry(s, s.BinA, s.Receiving, [serial])));
                return "ok";
            }
            catch (DomainException exception)
            {
                return exception.Code;
            }
        }, Ct)));

        Assert.Single(results, result => result == "ok");
        Assert.All(results.Where(result => result != "ok"), result => Assert.Equal("wms.serial.not_at_location", result));
        Assert.Equal(s.Receiving, await LocationOfAsync(database, serial));
    }

    [Fact]
    public async Task WholePlacaMovesItsSerialsWithoutScanning()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var placa = await SeedHandlingUnitAsync(database, s, s.BinA);
        var a = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA, placa);
        var b = await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA, placa);

        var posting = await PostAsync(factory, Batch(s, new LedgerEntry(
            new StockKey(s.OwnerId, s.BinA, s.VariantId, null, Available, placa),
            new StockKey(s.OwnerId, s.Receiving, s.VariantId, null, Available),
            2m,
            null,
            MovementReason.InternalMove,
            null,
            DateTimeOffset.UtcNow)));

        Assert.Equal(2, posting.MovementIds.Count);
        Assert.Equal(s.Receiving, await LocationOfAsync(database, a));
        Assert.Equal(s.Receiving, await LocationOfAsync(database, b));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.serial_units WHERE handling_unit_id IS NOT NULL AND tenant_id = @t", ("t", s.TenantId)));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                database,
                "SELECT count(DISTINCT serial_unit_id) FROM wms.stock_movements WHERE id = ANY(@ids)",
                ("ids", posting.MovementIds.ToArray())));
    }

    [Fact]
    public async Task PartialPlacaWithoutSerialsIsRejected()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var placa = await SeedHandlingUnitAsync(database, s, s.BinA);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA, placa);
        await ReceiveSerialAsync(factory, s, "IMEI-2", s.BinA, placa);

        var exception = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(factory, Batch(s, new LedgerEntry(
            new StockKey(s.OwnerId, s.BinA, s.VariantId, null, Available, placa),
            new StockKey(s.OwnerId, s.Receiving, s.VariantId, null, Available),
            1m,
            null,
            MovementReason.InternalMove,
            null,
            DateTimeOffset.UtcNow))));

        Assert.Equal("wms.serial.required", exception.Code);
    }

    // §5.3 (D-8): una serie despachada vuelve a entrar por una recepción y toma el dueño del documento; una que está en un bin, no.
    [Fact]
    public async Task ReturnedSerialReentersByReceipt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var customer = await ScalarAsync<Guid>(
            database, "SELECT id FROM wms.locations WHERE warehouse_id = @w AND role = 'Customer'", ("w", s.WarehouseId));
        var serial = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);

        var inStock = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(
            factory, Batch(s, SerialEntry(s, s.Supplier, s.Receiving, [serial], MovementReason.Receipt))));
        Assert.Equal("wms.serial.already_in_stock", inStock.Code);

        await PostAsync(factory, Batch(s, SerialEntry(s, s.BinA, customer, [serial], MovementReason.Ship)));
        await PostAsync(factory, Batch(s, SerialEntry(s, s.Supplier, s.Receiving, [serial], MovementReason.Receipt, Received)));

        Assert.Equal(s.Receiving, await LocationOfAsync(database, serial));
        Assert.Equal(
            "Received", await ScalarAsync<string>(database, "SELECT status FROM wms.serial_units WHERE id = @id", ("id", serial)));
    }

    // §5.3.4: dos recepciones que registran la misma serie a la vez chocan en el índice único, traducido por nombre.
    [Fact]
    public async Task ARegisteredSerialThatAlreadyExistsIsAlreadyInStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);

        var exception = await Assert.ThrowsAnyAsync<DomainException>(() => ReceiveSerialAsync(factory, s, "IMEI-1", s.Receiving));

        Assert.Equal("wms.serial.already_in_stock", exception.Code);
    }

    [Fact]
    public async Task ASerialAppearingTwiceInTheBatchIsDuplicate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var serial = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);

        var exception = await Assert.ThrowsAnyAsync<DomainException>(() => PostAsync(factory, Batch(
            s, SerialEntry(s, s.BinA, s.Receiving, [serial]), SerialEntry(s, s.BinA, s.Transit, [serial]))));

        Assert.Equal("wms.serial.duplicate", exception.Code);
    }

    // §11.3: el candado sólo actúa con series en el lote. Un lote sin series no espera a una fila de serie bloqueada por otra transacción.
    [Fact]
    public async Task BatchWithoutSerialsTakesNoSerialLock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeSerialAsync(database, factory);
        var serial = await ReceiveSerialAsync(factory, s, "IMEI-1", s.BinA);
        var plain = await CreateVariantAsync(factory, "V2", null, [12]);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("SELECT 1 FROM wms.serial_units WHERE id = @id FOR UPDATE", connection, transaction))
        {
            command.Parameters.AddWithValue("id", serial);
            await command.ExecuteScalarAsync(Ct);
        }

        var posting = await PostAsync(factory, Batch(s, Entry(s, s.Supplier, Available, s.BinA, Available, 3, variant: plain)))
            .WaitAsync(TimeSpan.FromSeconds(20), Ct);

        Assert.Single(posting.MovementIds);
        await transaction.RollbackAsync(Ct);
    }

    private static async Task<LedgerSetup> ArrangeSerialAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        await SetTrackingAsync(s.Manager, s.VariantId, "Serial");
        return s;
    }

    private static LedgerEntry SerialEntry(
        LedgerSetup s,
        Guid from,
        Guid to,
        IReadOnlyList<Guid> serials,
        MovementReason reason = MovementReason.InternalMove,
        StockStatus toStatus = Available) =>
        new(
            new StockKey(s.OwnerId, from, s.VariantId, null, Available),
            new StockKey(s.OwnerId, to, s.VariantId, null, toStatus),
            serials.Count,
            null,
            reason,
            null,
            DateTimeOffset.UtcNow,
            serialUnitIds: serials);

    /// <summary>Registra la serie en el <c>SUPPLIER</c> y la recibe en <paramref name="location"/> (y en la placa, si viene) en un lote.</summary>
    private static async Task<Guid> ReceiveSerialAsync(
        QepApiFactory factory, LedgerSetup s, string text, Guid location, Guid? placa = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var unit = SerialUnit.Register(s.TenantId, s.OwnerId, s.VariantId, text, s.Supplier, Available);
        scope.ServiceProvider.GetRequiredService<ISerialUnitRepository>().Add(unit);
        await scope.ServiceProvider.GetRequiredService<IInventoryLedger>().PostAsync(
            Batch(s, new LedgerEntry(
                new StockKey(s.OwnerId, s.Supplier, s.VariantId, null, Available),
                new StockKey(s.OwnerId, location, s.VariantId, null, Available, placa),
                1m,
                null,
                MovementReason.Receipt,
                null,
                DateTimeOffset.UtcNow,
                serialUnitIds: [unit.Id])),
            Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return unit.Id;
    }

    private static Task<Guid> LocationOfAsync(PostgreSqlContainer database, Guid serial) =>
        ScalarAsync<Guid>(database, "SELECT current_location_id FROM wms.serial_units WHERE id = @id", ("id", serial));
}
