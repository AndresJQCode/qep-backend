using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Lo propio de Quotations al sembrar el WMS: el cliente con los permisos de la siembra compartida y las reservas, aplicando
/// el evento de pedido que Quotations dejó en el outbox.</summary>
internal static class WmsOrderEvents
{
    private const string OrderCreated = "quotations.order.created.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un cliente del mismo usuario con los permisos del WMS que la siembra necesita, para no dárselos al de la prueba.</summary>
    public static HttpClient CreateWmsClient(QepApiFactory factory, Guid tenantId, Guid userId) =>
        CreateClient(factory, userId.ToString(), tenantId.ToString(), WmsStockSeeding.Permissions);

    /// <summary>Lo que haría el worker del inventario, que el host de prueba no corre: aplica cada pedido creado en esta prueba.</summary>
    public static async Task ApplyOrderCreatedEventsAsync(QepApiFactory factory)
    {
        foreach (var message in await OutboxMessagesAsync(factory, OrderCreated))
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
            var applier = scope.ServiceProvider.GetRequiredService<IInventoryEventApplier>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            await applier.ApplyAsync(
                new InventoryMessage(message.Id, OrderCreated, message.PayloadJson, message.OccurredAt, 1), Ct);
            await unitOfWork.SaveChangesAsync(Ct);
        }
    }
}
