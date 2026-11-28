using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Messaging;
using Modules.Wms.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// <c>wms.inbound.closed.v1</c> (spec T3a §5.5, §12 Q1) se lee por nombre (camelCase), tal como lo serializa el
/// <see cref="InboundClosedEvent"/> del WMS. Un payload roto es determinista: se lee como inválido y el procesador lo marca sin
/// efecto, igual que con los eventos del mayorista.
/// </summary>
public sealed class WmsInboundEventPayloadsTests
{
    private static readonly Guid Tenant = Guid.Parse("0196f1a0-0000-7000-8000-000000000011");
    private static readonly Guid Document = Guid.Parse("0196f1a0-0000-7000-8000-000000000012");
    private static readonly Guid Order = Guid.Parse("0196f1a0-0000-7000-8000-000000000013");
    private static readonly Guid Closer = Guid.Parse("0196f1a0-0000-7000-8000-000000000014");
    private static readonly DateTimeOffset ClosedAt = new(2026, 11, 28, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public void TheClosedPayloadIsReadByName()
    {
        // El JSON lo arma el record real del WMS: si alguien renombra un campo allá, esta prueba se cae acá.
        var json = JsonSerializer.Serialize(new InboundClosedEvent(
            Tenant,
            Document,
            Order,
            Guid.CreateVersion7(),
            ClosedAt,
            Closer,
            true,
            [new InboundClosedLine(Guid.CreateVersion7(), 10m, 8m, 1m)]));

        Assert.True(WmsInboundEventPayloads.TryReadClosed(json, out var evt));

        Assert.Equal(new WmsInboundClosed(Tenant, Document, Order, Closer, ClosedAt), evt);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"tenantId":"x","inboundDocumentId":"y"}""")]
    [InlineData("""{"tenantId":"0196f1a0-0000-7000-8000-000000000011","inboundDocumentId":"0196f1a0-0000-7000-8000-000000000012","purchaseOrderId":"0196f1a0-0000-7000-8000-000000000013","closedBy":"0196f1a0-0000-7000-8000-000000000014"}""")]
    public void AMalformedPayloadIsNotRead(string json) =>
        Assert.False(WmsInboundEventPayloads.TryReadClosed(json, out _));
}
