using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.IntegrationTests.Inbound;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Mira los lotes que llegan al ledger real y, con <see cref="Fail"/>, hace que rechace después de asentar: lo último que puede fallar en una
/// recepción, con todo lo demás ya escrito.</summary>
internal sealed class LedgerSpy
{
    public List<LedgerBatch> Batches { get; } = [];

    public bool Fail { get; set; }

    public void Install(IServiceCollection services)
    {
        var real = services.Last(descriptor => descriptor.ServiceType == typeof(IInventoryLedger)).ImplementationType!;
        services.RemoveAll<IInventoryLedger>();
        services.AddScoped<IInventoryLedger>(provider => new Ledger(this, (IInventoryLedger)ActivatorUtilities.CreateInstance(provider, real)));
    }

    private sealed class Ledger(LedgerSpy spy, IInventoryLedger inner) : IInventoryLedger
    {
        public async Task<LedgerPosting> PostAsync(LedgerBatch batch, CancellationToken cancellationToken)
        {
            spy.Batches.Add(batch);
            var posting = await inner.PostAsync(batch, cancellationToken);
            return spy.Fail ? throw new WmsDomainException(WmsErrorCodes.LocationBlocked, "El muelle está bloqueado.") : posting;
        }
    }
}

/// <summary>Spec T8: pedidos de salida y recepción sobre la misma bodega. Compras y Quotations son los falsos de sus fixtures.</summary>
internal sealed class CrossDockFixture : IAsyncDisposable
{
    private CrossDockFixture(OutboundFixture outbound, ReceivingFixture receiving)
    {
        Outbound = outbound;
        Receiving = receiving;
    }

    public OutboundFixture Outbound { get; }

    public ReceivingFixture Receiving { get; }

    public Guid Variant => Outbound.Variant;

    public static async Task<CrossDockFixture> CreateAsync(bool enabled = true, LedgerSpy? ledger = null)
    {
        var purchases = new FakePurchaseOrderReader();
        // Con el espía del ledger el host es propio: cambia más que los lectores.
        var outbound = await OutboundFixture.CreateAsync(
            ledger is null ? null : ledger.Install, purchaseOrders: purchases);
        return await DisposeOnFailureAsync(outbound.DisposeAsync, async () =>
        {
            var receiving = ReceivingFixture.Over(outbound.Database, outbound.Factory, purchases, outbound.Manager, outbound.WarehouseId);
            await receiving.SetReceivingAsync(true);
            var fixture = new CrossDockFixture(outbound, receiving);
            if (enabled)
            {
                await fixture.EnableAsync(outbound.WarehouseId);
            }

            return fixture;
        });
    }

    /// <summary>Por la ruta real, con la versión que la bodega tenga.</summary>
    public async Task EnableAsync(Guid warehouseId)
    {
        var version = await ScalarAsync<long>(Outbound.Database, "SELECT version FROM wms.warehouses WHERE id = @w", ("w", warehouseId));
        var response = await Outbound.Manager.PutAsJsonAsync(
            $"{Outbound.Url}/warehouses/{warehouseId}/cross-dock",
            new { enabled = true, maxWaitHours = 24, version },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
    }

    /// <summary>Un pedido liberado y asignado sin stock suficiente: queda <c>Short</c>.</summary>
    public async Task<OutboundOrderDto> ShortOrderAsync(decimal quantity, DateTimeOffset? dueAt = null, Guid? warehouseId = null, Guid? variant = null)
    {
        var order = await Outbound.ReservedOrderAsync([Outbound.Line(quantity, variant)]);
        var response = await Outbound.ReleaseRawAsync(order.Id, warehouseId);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var released = (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(TestContext.Current.CancellationToken))!;
        if (dueAt is { } due)
        {
            await ExecuteAsync(Outbound.Database, "UPDATE wms.outbound_orders SET due_at = @d WHERE id = @id", ("d", due), ("id", released.Id));
        }

        var allocated = await Outbound.AllocateAsync(released.Id, released.Version);
        Assert.Equal("Short", allocated.Status);
        return allocated;
    }

    /// <summary>Abre el documento de una orden por <paramref name="expected"/>, cuenta y deja la recepción lista para confirmar.</summary>
    public async Task<(InboundDocumentDto Document, ReceiptDto Receipt)> CountedReceiptAsync(decimal quantity, decimal? expected = null, Guid? variant = null)
    {
        var target = variant ?? Variant;
        var document = await Receiving.OpenDocumentAsync(Receiving.ConfirmedOrder(ReceivingFixture.Line(target, expected ?? quantity)).Id);
        var receipt = await Receiving.StartReceiptAsync(document.Id);
        await Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(target, quantity));
        return (document, receipt);
    }

    public async Task<ReceiptDto> ReceiveAsync(decimal quantity, decimal? expected = null)
    {
        var (_, receipt) = await CountedReceiptAsync(quantity, expected);
        await Receiving.ConfirmAsync(receipt.Id, receipt.Version);
        return receipt;
    }

    /// <summary>Las líneas de las tareas de un tipo: <c>cantidad</c> en orden de número y posición, separadas por coma.</summary>
    public Task<string> TaskQuantitiesAsync(string type) =>
        ScalarAsync<string>(
            Outbound.Database,
            """
            SELECT coalesce(string_agg(trim_scale(l.quantity_planned)::text, ',' ORDER BY t.number, l.position), '')
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = @type
            """,
            ("type", type));

    /// <summary>Lo que un pedido de salida tiene cruzado, sumado de sus <c>CrossDock</c>.</summary>
    public Task<decimal> CrossDockedForAsync(Guid outboundOrderId) =>
        ScalarAsync<decimal>(
            Outbound.Database,
            """
            SELECT coalesce(sum(l.quantity_planned), 0) FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'CrossDock' AND t.source_id = @id
            """,
            ("id", outboundOrderId));

    public ValueTask DisposeAsync() => Outbound.DisposeAsync();
}
