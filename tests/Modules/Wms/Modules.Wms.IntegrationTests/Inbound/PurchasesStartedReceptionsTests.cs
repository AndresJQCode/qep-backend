using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>
/// Tarjeta 619, CA-5: qué órdenes de compra ya empezaron su recepción en el WMS, leído por el adaptador real de Bootstrapper
/// (<see cref="IStartedReceptions"/>, SQL por nombre sobre <c>wms.inbound_documents</c>). Una orden «empezó» si tiene un documento de
/// entrada, abierto o cerrado, aunque nadie haya contado: ahí quedó copiada su variante. El adaptador toma antes el candado que toma
/// <c>OpenInboundDocumentHandler</c>, para que el WMS no copie la variante vieja mientras se separa. Si alguien renombra una de esas
/// columnas o cambia la clave del candado, esta clase falla.
/// </summary>
public sealed class PurchasesStartedReceptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // El adaptador exige la transacción del módulo de Compras (el candado vive en ella): se abre la del unit of work real.
    private static async Task<IReadOnlySet<Guid>> FindAsync(
        ReceivingFixture f, Guid tenantId, params Guid[] orderIds)
    {
        await using var scope = f.Factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().BeginTransactionAsync(Ct);
        return await scope.ServiceProvider.GetRequiredService<IStartedReceptions>().LockAndFindAsync(tenantId, orderIds, Ct);
    }

    [Fact]
    public async Task AnOpenOrClosedDocumentMeansTheReceptionStarted()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("SR-1");
        var open = f.ConfirmedOrder(Line(variant, 10));
        var closed = f.ConfirmedOrder(Line(variant, 5));
        await f.OpenDocumentAsync(open.Id);
        await f.SeedClosedDocumentAsync(closed);

        var started = await FindAsync(f, Tenant, open.Id, closed.Id);

        Assert.Equal(new[] { open.Id, closed.Id }.Order(), started.Order());
    }

    [Fact]
    public async Task AnOrderWithoutADocumentOrOfAnotherTenantHasNotStarted()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("SR-2");
        var withDocument = f.ConfirmedOrder(Line(variant, 10));
        var without = f.ConfirmedOrder(Line(variant, 5));
        await f.OpenDocumentAsync(withDocument.Id);

        Assert.Equal([withDocument.Id], await FindAsync(f, Tenant, withDocument.Id, without.Id));
        // El mismo id desde otro tenant no ve el documento.
        Assert.Empty(await FindAsync(f, Guid.Parse(OtherTenantId), withDocument.Id, without.Id));
        Assert.Empty(await FindAsync(f, Tenant));
    }

    // Con el candado tomado por el adaptador, abrir el documento de esa orden espera; al terminar la transacción de Compras, abre.
    [Fact]
    public async Task OpeningADocumentWaitsForTheSplit()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("SR-3");
        var order = f.ConfirmedOrder(Line(variant, 10));

        await using var scope = f.Factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().BeginTransactionAsync(Ct);
        var started = await scope.ServiceProvider.GetRequiredService<IStartedReceptions>().LockAndFindAsync(Tenant, [order.Id], Ct);
        Assert.Empty(started);

        var opening = f.OpenRawAsync(order.Id);
        await WaitUntilSomeoneWaitsForAnAdvisoryLockAsync(f);
        Assert.False(opening.IsCompleted, "Opening the document did not wait for the lock taken by the split.");

        await transaction.CommitAsync(Ct);
        var response = await opening;

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal([order.Id], await FindAsync(f, Tenant, order.Id));
    }

    // Espera (con tope) a que alguna sesión esté bloqueada pidiendo un candado advisory.
    private static async Task WaitUntilSomeoneWaitsForAnAdvisoryLockAsync(ReceivingFixture f)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await ScalarAsync<long>(f.Database, "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())") > 0)
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail("Nobody waited for the advisory lock.");
    }
}
