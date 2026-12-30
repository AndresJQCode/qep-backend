using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Tarjeta 941: el motivo de cada ajuste de un pedido mayorista, por HTTP. El pedido de
/// <c>CreateWholesaleOrderAsync</c> trae una línea de 1 × 90.000. El JSON se lee crudo porque es el contrato.</summary>
public sealed class WholesaleReasonApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACreatedOrderStoresWhatWasRequested()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        await using var scope = factory.Services.CreateAsyncScope();
        var order = await scope.ServiceProvider.GetRequiredService<IOrderRepository>()
            .FindByIdAsync(tenantId, new OrderId(orderId), Ct);

        var requested = Assert.Single(order!.RequestedLines);
        Assert.Equal((variantId, 1m, 90_000m), (requested.VariantId, requested.Quantity, requested.UnitPrice));
    }
}
