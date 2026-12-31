using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Quién espera a quién por el candado del producto (tarjeta 991): todo el que mueve o bloquea saldos lo toma compartido y sólo
/// quien contabiliza la entrada de un no esperado lo toma exclusivo.</summary>
public sealed class StockVariantLockTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LedgerEntry Move(LedgerSetup s, Guid from, Guid to, decimal quantity, Guid? variant = null) =>
        Entry(s, from, StockStatus.Available, to, StockStatus.Available, quantity, MovementReason.InternalMove, variant: variant);

    [Fact]
    public async Task AMovementWaitsForWhoeverHoldsItsProduct()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var other = await CreateVariantAsync(factory, "V2", null, [12]);
        await StockAsync(factory, s, s.BinA, 10);
        await StockAsync(factory, s, s.BinA, 10, variant: other);
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await unitOfWork.LockAsync(StockVariantLock.KeyFor(s.TenantId, s.VariantId), Ct);
        var holder = (NpgsqlConnection)scope.ServiceProvider.GetRequiredService<WmsDbContext>().Database.GetDbConnection();

        var waiting = Task.Run(() => PostAsync(factory, Batch(s, Move(s, s.BinA, s.Receiving, 1))), Ct);
        await AdvisoryLockQueue.WaitBehindAsync(holder, waiting, Wait);
        // El de otro producto no espera a nadie.
        await PostAsync(factory, Batch(s, Move(s, s.BinA, s.Receiving, 1, other))).WaitAsync(Wait, Ct);
        Assert.False(waiting.IsCompleted);
        await transaction.DisposeAsync();
        await waiting.WaitAsync(Wait, Ct);

        Assert.Equal(9m, await OnHandAsync(database, s.BinA, s.VariantId, StockStatus.Available));
        Assert.Equal(9m, await OnHandAsync(database, s.BinA, other, StockStatus.Available));
    }

    [Fact]
    public async Task TwoMovementsOfTheSameProductDoNotWaitForEachOther()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var oneB = (await CreateBinAsync(s.Manager, s.WarehouseId, "A", "B-01")).Id;
        var twoA = (await CreateBinAsync(s.Manager, s.WarehouseId, "A", "C-01")).Id;
        var twoB = (await CreateBinAsync(s.Manager, s.WarehouseId, "A", "D-01")).Id;
        await StockAsync(factory, s, s.BinA, 10);
        await StockAsync(factory, s, twoA, 10);

        await using var first = factory.Services.CreateAsyncScope();
        var firstUnit = first.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var firstTransaction = await firstUnit.BeginTransactionAsync(Ct);
        await first.ServiceProvider.GetRequiredService<IInventoryLedger>().PostAsync(Batch(s, Move(s, s.BinA, oneB, 1)), Ct);

        await using var second = factory.Services.CreateAsyncScope();
        var secondUnit = second.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var secondTransaction = await secondUnit.BeginTransactionAsync(Ct);
        // Si esperara a la primera, que no confirma, saldría con 55P03.
        await second.ServiceProvider.GetRequiredService<WmsDbContext>().Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", Ct);
        await second.ServiceProvider.GetRequiredService<IInventoryLedger>().PostAsync(Batch(s, Move(s, twoA, twoB, 1)), Ct);
        await secondUnit.SaveChangesAsync(Ct);
        await firstUnit.SaveChangesAsync(Ct);

        Assert.Equal(1m, await OnHandAsync(database, oneB, s.VariantId, StockStatus.Available));
        Assert.Equal(1m, await OnHandAsync(database, twoB, s.VariantId, StockStatus.Available));
    }

    // La asignación bloquea saldos antes de llamar al ledger: si pidiera el candado después, se trabaría con quien contabiliza.
    [Fact]
    public async Task LockingBalancesAlsoWaits()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 10);
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await unitOfWork.LockAsync(StockVariantLock.KeyFor(s.TenantId, s.VariantId), Ct);
        var holder = (NpgsqlConnection)scope.ServiceProvider.GetRequiredService<WmsDbContext>().Database.GetDbConnection();

        await using var allocating = factory.Services.CreateAsyncScope();
        var allocatingUnit = allocating.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var allocatingTransaction = await allocatingUnit.BeginTransactionAsync(Ct);
        var locking = allocating.ServiceProvider.GetRequiredService<IStockReadQueries>().LockBalancesAsync(
            s.TenantId, [new StockKey(s.OwnerId, s.BinA, s.VariantId, null, StockStatus.Available)], Ct);
        await AdvisoryLockQueue.WaitBehindAsync(holder, locking, Wait);
        // Mientras espera no tiene la fila: otra conexión la toma sin esperar.
        await using (var other = new NpgsqlConnection(database.GetConnectionString()))
        {
            await other.OpenAsync(Ct);
            await using var otherTransaction = await other.BeginTransactionAsync(Ct);
            await using var take = new NpgsqlCommand(
                "SELECT 1 FROM wms.stock_balances WHERE location_id = @id FOR UPDATE NOWAIT", other, otherTransaction);
            take.Parameters.AddWithValue("id", s.BinA);
            Assert.Equal(1, await take.ExecuteScalarAsync(Ct));
        }

        await transaction.DisposeAsync();
        await locking.WaitAsync(Wait, Ct);
    }
}
