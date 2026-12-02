using System.Text.Json;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Outbound;

/// <summary>Spec T7 §5.6: <c>wms.outbound.packed.v1</c> viaja por el outbox tal cual el record; Quotations (T7b) lo lee por nombre. Renombrar un
/// parámetro compila y rompe al consumidor: esta prueba fija los nombres.</summary>
public sealed class OutboundPackedEventTests
{
    [Fact]
    public void ThePackedEventContractIsFixed()
    {
        var evt = new OutboundPackedEvent(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "PED-1", Guid.CreateVersion7(), DateTimeOffset.UnixEpoch,
            Guid.CreateVersion7(), 7, false, 2, [new OutboundPackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 5m, 5m)]);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(evt));

        Assert.Equal("wms.outbound.packed.v1", OutboundPackedEvent.EventName);
        Assert.Equal(
            ["tenantId", "outboundOrderId", "orderId", "orderNumber", "warehouseId", "packedAt", "packedBy", "orderVersion", "partial",
             "handlingUnitCount", "lines"],
            json.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(
            ["orderLineId", "variantId", "requestedQty", "packedQty"],
            json.RootElement.GetProperty("lines")[0].EnumerateObject().Select(property => property.Name));
    }

    // Spec T7 §5.8: wms.shipment.dispatched.v1, sin consumidor en T7 (D-14): el contrato queda fijo para el que llegue.
    [Fact]
    public void TheDispatchedEventContractIsFixed()
    {
        var evt = new ShipmentDispatchedEvent(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UnixEpoch,
            Guid.CreateVersion7(), 2, "Servientrega", "GUIA-1", false);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(evt));

        Assert.Equal("wms.shipment.dispatched.v1", ShipmentDispatchedEvent.EventName);
        Assert.Equal(
            ["tenantId", "outboundOrderId", "orderId", "warehouseId", "dispatchedAt", "dispatchedBy", "handlingUnitCount", "carrierName",
             "trackingNumber", "partial"],
            json.RootElement.EnumerateObject().Select(property => property.Name));
    }
}
