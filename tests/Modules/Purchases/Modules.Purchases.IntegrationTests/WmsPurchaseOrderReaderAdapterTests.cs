using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// El adaptador de Bootstrapper que le deja al WMS leer las órdenes de compra (spec T3a §10b.11): sólo las confirmadas, la más
/// reciente primero, con las cantidades confirmadas y sin las líneas que el proveedor rechazó. Se resuelve el puerto del WMS del
/// contenedor real, contra el esquema migrado.
/// </summary>
public sealed class WmsPurchaseOrderReaderAdapterTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<T> WithReaderAsync<T>(Func<IWmsPurchaseOrderReader, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IWmsPurchaseOrderReader>());
    }

    private static async Task<Modules.Purchases.Application.PurchaseOrderDetailDto> SentOrderAsync(
        PurchasesScenario scenario, Guid supplierId, params (Guid VariantId, decimal Quantity, decimal UnitCost)[] lines)
    {
        var draft = await CreateOrderAsync(scenario.Manager, scenario.TenantId, OrderBody(supplierId, lines));
        return await TransitionAsync(scenario.Manager, scenario.TenantId, draft, "send");
    }

    [Fact]
    public async Task TheAdapterListsOnlyConfirmedOrdersNewestConfirmationFirst()
    {
        using var scenario = await NewScenarioAsync(host.Factory);
        var tenant = scenario.TenantId;
        // Se crean en un orden y se confirman en el contrario: la lista sigue la confirmación, no la creación.
        var first = await SentOrderAsync(scenario, scenario.SupplierId, (scenario.VariantA, 2m, 100m));
        var second = await SentOrderAsync(scenario, scenario.SupplierId, (scenario.VariantB, 3m, 50m));
        var draft = await CreateOrderAsync(scenario.Manager, tenant, OrderBody(scenario.SupplierId, (scenario.VariantA, 1m, 10m)));
        await ConfirmAsIsAsync(scenario.Manager, tenant, second);
        await ConfirmAsIsAsync(scenario.Manager, tenant, first);

        var (items, total) = await WithReaderAsync(reader => reader.ListReceivableAsync(tenant, null, 1, 20, Ct));

        Assert.Equal(2, total);
        Assert.Equal([first.Id, second.Id], items.Select(item => item.Id));
        Assert.DoesNotContain(items, item => item.Id == draft.Id);
        Assert.Equal((first.Number, "Textiles Andinos", 1), (items[0].Number, items[0].SupplierName, items[0].LineCount));
        Assert.True(items[0].ConfirmedAt >= items[1].ConfirmedAt);
    }

    [Fact]
    public async Task TheAdapterSearchesByNumberOrSupplierName()
    {
        using var scenario = await NewScenarioAsync(host.Factory);
        var tenant = scenario.TenantId;
        var other = await CreateSupplierAsync(scenario.Manager, tenant, "Ferretería Norte");
        var a = await SentOrderAsync(scenario, scenario.SupplierId, (scenario.VariantA, 2m, 100m));
        var b = await SentOrderAsync(scenario, other, (scenario.VariantB, 3m, 50m));
        await ConfirmAsIsAsync(scenario.Manager, tenant, a);
        await ConfirmAsIsAsync(scenario.Manager, tenant, b);

        var byNumber = await WithReaderAsync(reader => reader.ListReceivableAsync(tenant, b.Number, 1, 20, Ct));
        var bySupplier = await WithReaderAsync(reader => reader.ListReceivableAsync(tenant, "norte", 1, 20, Ct));
        var nothing = await WithReaderAsync(reader => reader.ListReceivableAsync(tenant, "no-existe-xyz", 1, 20, Ct));

        Assert.Equal([b.Id], byNumber.Items.Select(item => item.Id));
        Assert.Equal([b.Id], bySupplier.Items.Select(item => item.Id));
        Assert.Equal((0, 0), (nothing.Items.Count, nothing.Total));
    }

    [Fact]
    public async Task TheAdapterReadsConfirmedQuantitiesAndDropsRejectedLines()
    {
        using var scenario = await NewScenarioAsync(host.Factory);
        var tenant = scenario.TenantId;
        var sent = await SentOrderAsync(
            scenario, scenario.SupplierId, (scenario.VariantA, 5m, 100m), (scenario.VariantB, 3m, 50m));
        var response = await WriteAsync(
            scenario.Manager,
            HttpMethod.Post,
            $"{OrderUrl(tenant, sent.Id)}/confirm",
            sent.Version,
            ConfirmBody((sent.Lines[0].Id, 4m, 100m), (sent.Lines[1].Id, 0m, 50m)));
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));

        var order = await WithReaderAsync(reader => reader.GetAsync(tenant, sent.Id, Ct));
        var listed = await WithReaderAsync(reader => reader.ListReceivableAsync(tenant, null, 1, 20, Ct));

        Assert.NotNull(order);
        Assert.Equal((sent.Number, WmsPurchaseOrderStatus.Confirmed, "Textiles Andinos"), (order.Number, order.Status, order.SupplierName));
        var line = Assert.Single(order.Lines);
        Assert.Equal((sent.Lines[0].Id, scenario.VariantA, 4m), (line.LineId, line.VariantId, line.Quantity));
        Assert.Equal("SKU-A", line.Code);
        Assert.Equal(1, Assert.Single(listed.Items).LineCount);
    }

    [Fact]
    public async Task AnOrderOfAnotherTenantIsNull()
    {
        using var scenario = await NewScenarioAsync(host.Factory);
        using var stranger = await NewScenarioAsync(host.Factory);
        var sent = await SentOrderAsync(scenario, scenario.SupplierId, (scenario.VariantA, 2m, 100m));
        await ConfirmAsIsAsync(scenario.Manager, scenario.TenantId, sent);

        Assert.Null(await WithReaderAsync(reader => reader.GetAsync(stranger.TenantId, sent.Id, Ct)));
        Assert.NotNull(await WithReaderAsync(reader => reader.GetAsync(scenario.TenantId, sent.Id, Ct)));
        Assert.Empty((await WithReaderAsync(reader => reader.ListReceivableAsync(stranger.TenantId, null, 1, 20, Ct))).Items);
    }
}
