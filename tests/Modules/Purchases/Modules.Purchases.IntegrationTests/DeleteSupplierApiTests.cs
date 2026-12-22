using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Spec 2026-12-08: eliminar un proveedor contra órdenes de compra reales. Corre el lector de <c>purchases.purchase_orders</c>
/// de Bootstrapper sobre el esquema migrado, y las dos carreras entre el borrado y una orden que se está guardando.
/// </summary>
public sealed class DeleteSupplierApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task ASupplierWithADraftOrACancelledOrderIs409InUseAndNothingChanges()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await CreateOrderAsync(scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 1, 1_000)));
        var cancelledSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Hilos del Sur");
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(cancelledSupplier, (scenario.VariantA, 1, 1_000)));
        var sent = await TransitionAsync(scenario.Manager, scenario.TenantId, order, "send");
        await TransitionAsync(scenario.Manager, scenario.TenantId, sent, "cancel");

        foreach (var supplierId in new[] { scenario.SupplierId, cancelledSupplier })
        {
            Assert.False(await CanDeleteAsync(scenario, supplierId));

            var response = await scenario.Manager.DeleteAsync(SupplierUrl(scenario, supplierId), Ct);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("suppliers.supplier.in_use", await CodeOfAsync(response));
            Assert.Equal(HttpStatusCode.OK, (await scenario.Manager.GetAsync(SupplierUrl(scenario, supplierId), Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task DeletingTheOnlyDraftFreesTheSupplier()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var draft = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 1, 1_000)));
        var removed = await WriteAsync(
            scenario.Manager, HttpMethod.Delete, OrderUrl(scenario.TenantId, draft.Id), draft.Version);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.True(await CanDeleteAsync(scenario, scenario.SupplierId));

        var response = await scenario.Manager.DeleteAsync(SupplierUrl(scenario, scenario.SupplierId), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task AnOrderCreatedWhileTheDeleteHoldsTheLockSeesTheSupplierGone()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await using var scope = Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database;
        // El borrado en vuelo: candado exclusivo y la fila ya borrada, sin confirmar.
        await using var deletion = await database.BeginTransactionAsync(Ct);
        await database.ExecuteSqlAsync(SupplierReferenceLock.Protocol.Exclusive(scenario.TenantId, scenario.SupplierId), Ct);
        await database.ExecuteSqlAsync($"DELETE FROM suppliers.suppliers WHERE id = {scenario.SupplierId}", Ct);

        var post = scenario.Manager.PostAsJsonAsync(
            OrderUrl(scenario.TenantId), OrderBody(scenario.SupplierId, (scenario.VariantA, 1, 1_000)), Ct);
        await WaitUntilWaitingAsync(Factory, post, SupplierLockIsWaitedFor(scenario, scenario.SupplierId), "the supplier lock");
        await deletion.CommitAsync(Ct);
        var response = await post;

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("suppliers.supplier.not_found", await CodeOfAsync(response));
        Assert.Equal(0, await ScalarAsync<int>(
            Factory,
            $"""SELECT count(*)::int AS "Value" FROM purchases.purchase_orders WHERE supplier_id = {scenario.SupplierId}"""));
    }

    [Fact]
    public async Task ADeleteThatWaitsForAnOrderInFlightSeesItAndIs409()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var other = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Hilos del Sur");
        var draft = await CreateOrderAsync(scenario.Manager, scenario.TenantId, OrderBody(other, (scenario.VariantA, 1, 1_000)));
        await using var scope = Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database;
        // La orden en vuelo: candado compartido y la referencia ya escrita, sin confirmar.
        await using var writing = await database.BeginTransactionAsync(Ct);
        await database.ExecuteSqlAsync(SupplierReferenceLock.Protocol.Shared(scenario.TenantId, scenario.SupplierId), Ct);
        await database.ExecuteSqlAsync(
            $"UPDATE purchases.purchase_orders SET supplier_id = {scenario.SupplierId} WHERE id = {draft.Id}", Ct);

        var delete = scenario.Manager.DeleteAsync(SupplierUrl(scenario, scenario.SupplierId), Ct);
        await WaitUntilWaitingAsync(Factory, delete, SupplierLockIsWaitedFor(scenario, scenario.SupplierId), "the supplier lock");
        await writing.CommitAsync(Ct);
        var response = await delete;

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("suppliers.supplier.in_use", await CodeOfAsync(response));
        Assert.Equal(HttpStatusCode.OK, (await scenario.Manager.GetAsync(SupplierUrl(scenario, scenario.SupplierId), Ct)).StatusCode);
    }

    [Fact]
    public async Task EditingADraftTowardsADeletedSupplierIs404()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var deleted = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Hilos del Sur");
        var draft = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 1, 1_000)));
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await scenario.Manager.DeleteAsync(SupplierUrl(scenario, deleted), Ct)).StatusCode);

        var response = await WriteAsync(
            scenario.Manager,
            HttpMethod.Put,
            OrderUrl(scenario.TenantId, draft.Id),
            draft.Version,
            OrderBody(deleted, (scenario.VariantA, 1, 1_000)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("suppliers.supplier.not_found", await CodeOfAsync(response));
        var kept = await GetOrderAsync(scenario.Manager, scenario.TenantId, draft.Id);
        Assert.Equal(draft.Version, kept.Version);
        Assert.Equal(1, await ScalarAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM purchases.purchase_orders
            WHERE id = {draft.Id} AND supplier_id = {scenario.SupplierId}
            """));
    }

    private static string SupplierUrl(PurchasesScenario scenario, Guid supplierId) =>
        $"/api/v1/tenants/{scenario.TenantId}/suppliers/{supplierId}";

    private static async Task<bool> CanDeleteAsync(PurchasesScenario scenario, Guid supplierId)
    {
        var detail = await scenario.Manager.GetFromJsonAsync<JsonElement>(SupplierUrl(scenario, supplierId), Ct);
        return detail.GetProperty("canDelete").GetBoolean();
    }

    // La consulta de esta clase: hay una sentencia detenida en el candado consultivo del proveedor, mirando pg_locks (como PosSaleApiTests).
    private static FormattableString SupplierLockIsWaitedFor(PurchasesScenario scenario, Guid supplierId)
    {
        var key = SupplierReferenceLock.Protocol.KeyFor(scenario.TenantId, supplierId);
        return $"""
            SELECT count(*)::int AS "Value" FROM pg_locks
            WHERE locktype = 'advisory' AND objsubid = 1 AND NOT granted
              AND ((classid::bigint << 32) | objid::bigint) = hashtextextended({key}, 0)
            """;
    }
}
