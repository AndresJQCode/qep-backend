namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T8 §5.2 y §5.3: la recepción aparta para los pedidos cortos lo que llegó.</summary>
public sealed class ReceivingCrossDockTests
{
    // D-3: el muelle por defecto admite almacenamiento, así que un saldo Available ahí era candidato de reserva.
    [Fact]
    public async Task TheDockIsNeverAnAllocationCandidate()
    {
        await using var f = await CrossDockFixture.CreateAsync(enabled: false);
        await f.Outbound.StockAsync(f.Outbound.Setup.Receiving, 5m);

        // ShortOrderAsync exige que la asignación deje el pedido Short aunque haya 5 en el muelle.
        var order = await f.ShortOrderAsync(5m);

        Assert.Equal((0m, 0m), (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting));
        Assert.Equal(0m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
    }
}
