using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>§11.3: un documento lo procesa una sola petición a la vez, y el lock vive lo que vive la transacción.</summary>
public sealed class WmsUnitOfWorkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheDocumentLockIsExclusiveWhileTheTransactionIsOpen()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var documentId = Guid.CreateVersion7();
        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var first = firstScope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var second = secondScope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();

        var firstTransaction = await first.BeginTransactionAsync(Ct);
        Assert.True(await first.TryLockDocumentAsync(documentId, Ct));

        await using (await second.BeginTransactionAsync(Ct))
        {
            Assert.False(await second.TryLockDocumentAsync(documentId, Ct));
        }

        // Sin guardar: disponer deshace la transacción y con ella suelta el lock.
        await firstTransaction.DisposeAsync();

        await using (await second.BeginTransactionAsync(Ct))
        {
            Assert.True(await second.TryLockDocumentAsync(documentId, Ct));
        }
    }

    [Fact]
    public async Task TryLockWithoutATransactionThrows()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.TryLockDocumentAsync(Guid.CreateVersion7(), Ct));
    }

    // Último recurso: el candado del handler serializa las asociaciones; si algo escribe sin él, el índice lo frena y se traduce.
    [Fact]
    public async Task TwoTagsWithTheSameEpcOutsideTheLockAreAConcurrencyConflict()
    {
        await using var lease = await RentAsync();
        var (_, factory) = lease;
        var tenant = Guid.Parse(TenantId);
        const string epc = "E28011700000021902C74370";

        async Task SaveTagAsync(Guid tenantId)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IRfidTagRepository>().AddRange(
                [RfidTag.Create(Guid.CreateVersion7(), tenantId, epc, Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow)]);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await SaveTagAsync(tenant);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveTagAsync(tenant));
        Assert.Equal("concurrency.conflict", conflict.Code);
        await SaveTagAsync(Guid.Parse(OtherTenantId));
    }
}
