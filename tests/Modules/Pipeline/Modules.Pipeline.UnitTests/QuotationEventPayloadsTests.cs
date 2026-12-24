using Modules.Pipeline.Infrastructure.Messaging;

namespace Modules.Pipeline.UnitTests;

/// <summary>Spec 2026-10-13 §4.5: el payload es contrato y se lee por nombre. Uno roto no se reintenta para siempre: se lee como
/// inválido y el worker lo marca procesado.</summary>
public sealed class QuotationEventPayloadsTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-0000000000e3");
    private static readonly Guid AdvisorId = Guid.Parse("01900000-0000-7000-8000-0000000000e4");
    private static readonly Guid OrderId = Guid.Parse("01900000-0000-7000-8000-0000000000e5");

    private static string Sent(string extra = "") =>
        $$"""{"tenantId":"{{TenantId}}","quotationId":"{{QuotationId}}","quotationNumber":"COT-0007","clientId":"{{ClientId}}","advisorMemberId":"{{AdvisorId}}","total":1234.50,"currency":"USD","occurredAt":"2026-10-13T15:00:00+00:00"{{extra}}}""";

    [Fact]
    public void ASentPayloadIsReadByName()
    {
        Assert.True(QuotationEventPayloads.TryReadQuotation(Sent(), out var fact));

        Assert.Equal((TenantId, QuotationId, "COT-0007", ClientId, AdvisorId), (fact!.TenantId, fact.QuotationId, fact.QuotationNumber, fact.ClientId, fact.AdvisorMemberId));
        Assert.Equal((1234.50m, "USD", (Guid?)null), (fact.Total, fact.Currency, fact.OrderId));
    }

    [Fact]
    public void AConvertedPayloadCarriesTheOrder()
    {
        Assert.True(QuotationEventPayloads.TryReadQuotation(Sent($$""","orderId":"{{OrderId}}","orderNumber":"PED-0003" """), out var fact));

        Assert.Equal((Guid?)OrderId, fact!.OrderId);
    }

    [Fact]
    public void ACancelledPayloadIsReadByName()
    {
        var json = $$"""{"tenantId":"{{TenantId}}","orderId":"{{OrderId}}","quotationId":"{{QuotationId}}","occurredAt":"2026-10-13T15:00:00+00:00"}""";

        Assert.True(QuotationEventPayloads.TryReadOrderCancelled(json, out var fact));

        Assert.Equal((TenantId, OrderId, QuotationId), (fact!.TenantId, fact.OrderId, fact.QuotationId));
    }

    // Tarjeta 604: el mismo JSON que afirma DeletingWritesTheAuditEntryAndTheDeletedEvent del lado de Quotations: tres campos, camelCase.
    [Fact]
    public void ADeletedPayloadIsReadByName()
    {
        var json = $$"""{"tenantId":"{{TenantId}}","quotationId":"{{QuotationId}}","occurredAt":"2026-12-22T15:00:00+00:00"}""";

        Assert.True(QuotationEventPayloads.TryReadQuotationDeleted(json, out var fact));

        Assert.Equal((TenantId, QuotationId), (fact!.TenantId, fact.QuotationId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"tenantId":"x"}""")]
    public void ABrokenPayloadIsNotRead(string json)
    {
        Assert.False(QuotationEventPayloads.TryReadQuotation(json, out _));
        Assert.False(QuotationEventPayloads.TryReadOrderCancelled(json, out _));
        Assert.False(QuotationEventPayloads.TryReadQuotationDeleted(json, out _));
        Assert.False(QuotationEventPayloads.TryReadOrderDeleted(json, out _));
    }

    // Tarjeta 606: los cinco campos que fija TheDeletedOrderPayloadCarriesOnlyItsIdentityAndVersion del lado de Quotations.
    // quotationId es null en un pedido manual.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeletedOrderPayloadIsReadByName(bool fromQuotation)
    {
        var quotation = fromQuotation ? $"\"{QuotationId}\"" : "null";
        var json = $$"""{"tenantId":"{{TenantId}}","orderId":"{{OrderId}}","quotationId":{{quotation}},"version":4,"occurredAt":"2026-12-23T15:00:00+00:00"}""";

        Assert.True(QuotationEventPayloads.TryReadOrderDeleted(json, out var fact));

        Assert.Equal((TenantId, OrderId, fromQuotation ? (Guid?)QuotationId : null), (fact!.TenantId, fact.OrderId, fact.QuotationId));
    }

    [Fact]
    public void ABlankNumberOrCurrencyIsNotRead()
    {
        Assert.False(QuotationEventPayloads.TryReadQuotation(Sent().Replace("\"COT-0007\"", "\"\"", StringComparison.Ordinal), out _));
        Assert.False(QuotationEventPayloads.TryReadQuotation(Sent().Replace("\"USD\"", "null", StringComparison.Ordinal), out _));
    }

    [Fact]
    public void AnOrderCreatedPayloadIsReadByNameWithANullQuotation()
    {
        var json = $$"""{"tenantId":"{{TenantId}}","orderId":"{{OrderId}}","orderNumber":"PED-0003","clientId":"{{ClientId}}","advisorMemberId":"{{AdvisorId}}","total":500.00,"currency":"COP","source":"Shopify","quotationId":null,"occurredAt":"2026-10-15T15:00:00+00:00"}""";

        Assert.True(QuotationEventPayloads.TryReadOrderCreated(json, out var fact));

        Assert.Equal((TenantId, OrderId, "PED-0003", ClientId, AdvisorId, 500.00m, "COP", "Shopify", (Guid?)null),
            (fact!.TenantId, fact.OrderId, fact.OrderNumber, fact.ClientId, fact.AdvisorMemberId, fact.Total, fact.Currency, fact.Source, fact.QuotationId));
    }

    [Fact]
    public void ACancelledPayloadAcceptsANullQuotation()
    {
        var json = $$"""{"tenantId":"{{TenantId}}","orderId":"{{OrderId}}","quotationId":null,"source":"Manual","occurredAt":"2026-10-15T15:00:00+00:00"}""";

        Assert.True(QuotationEventPayloads.TryReadOrderCancelled(json, out var fact));

        Assert.Equal(((Guid?)null, "Manual"), (fact!.QuotationId, fact.Source));
    }

    /// <summary>Spec 2026-10-17 §8: el envío no agrega campos al contrato. El <c>total</c> del <c>order.created.v1</c> ya
    /// incluye el envío cobrado (100000 de productos + 15000 de envío), y Pipeline lo guarda tal cual en la foto del pedido.
    /// Que Quotations escriba ese total está probado en <c>OrderShippingApiTests</c>.</summary>
    [Fact]
    public void TotalIncludesTheChargedFreight()
    {
        var json = $$"""{"tenantId":"{{TenantId}}","orderId":"{{OrderId}}","orderNumber":"PED-0004","clientId":"{{ClientId}}","advisorMemberId":"{{AdvisorId}}","total":115000.00,"currency":"COP","source":"Manual","quotationId":null,"occurredAt":"2026-10-17T15:00:00+00:00"}""";

        Assert.True(QuotationEventPayloads.TryReadOrderCreated(json, out var fact));

        Assert.Equal(115000.00m, fact!.Total);
    }
}
