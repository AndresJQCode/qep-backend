using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El paso que comparten los cuatro caminos de anulación (decisión del owner, 2026-12-07): anular un pedido anula la
/// cotización de la que salió, con su historial y su auditoría, sin guardar.
/// </summary>
public sealed class OriginQuotationVoidingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly RecordingQuotationAuditPublisher _audit = new();

    private Task<bool> ApplyAsync(StubQuotationRepository quotations, Order order, Guid? auditActorId) =>
        OriginQuotationVoiding.ApplyAsync(quotations, _audit, TenantId, order, Advisor, auditActorId, Now.AddHours(2), Ct);

    /// <summary>Una cotización ya convertida y el pedido que salió de ella.</summary>
    internal static (Quotation Quotation, Order Order) Converted()
    {
        var quotation = SentQuotation();
        quotation.ConvertToOrder(Advisor, Now, QuotationProductSnapshot.None);
        var order = Order.FromQuotation(
            OrderId.New(), TenantId, "PED-2026-0007", quotation, null, Advisor, [], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
        return (quotation, order);
    }

    private static Quotation SentQuotation()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 12, 31), null, null,
            QuotationParties.Empty, Account, "COP", customerVatSurplus: false, customerWithholdings: [],
            MunicipalContext.None, Advisor, Now);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 119_000m, 0m, 19, Advisor, Now);
        quotation.Send(Advisor, Now, QuotationProductSnapshot.None);
        return quotation;
    }

    [Fact]
    public async Task ApplyVoidsTheOriginQuotationAndRecordsHistoryAndAudit()
    {
        var (quotation, order) = Converted();
        var quotations = new StubQuotationRepository(quotation);
        var actor = Guid.CreateVersion7();

        var voided = await ApplyAsync(quotations, order, actor);

        Assert.True(voided);
        Assert.Equal(QuotationStatus.Voided, quotation.Status);
        var entry = Assert.Single(quotations.HistoryEntries);
        Assert.Equal(QuotationHistoryEventType.Voided, entry.EventType);
        Assert.Equal(Advisor, entry.MemberId);
        Assert.Equal($"Anulada: se anuló el pedido {order.OrderNumber}.", entry.Details);
        Assert.Equal([("quotation.quotation.voided", actor)], _audit.Entries);
    }

    [Fact]
    public async Task ApplyWithoutAuditActorAuditsAsIntegration()
    {
        var (quotation, order) = Converted();

        var voided = await ApplyAsync(new StubQuotationRepository(quotation), order, auditActorId: null);

        Assert.True(voided);
        Assert.Equal(["quotation.quotation.voided"], _audit.Actions);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task ApplyDoesNothingForAnOrderWithoutQuotation()
    {
        var (quotation, _) = Converted();
        var quotations = new StubQuotationRepository(quotation);
        var manual = Manual(new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 20_000m, 0m, 0));

        var voided = await ApplyAsync(quotations, manual, Guid.CreateVersion7());

        Assert.False(voided);
        Assert.Equal(QuotationStatus.Converted, quotation.Status);
        Assert.Empty(quotations.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }

    [Fact]
    public async Task ApplyOnAnAlreadyVoidedQuotationWritesNothing()
    {
        var (quotation, order) = Converted();
        quotation.VoidForCancelledOrder(Advisor, Now.AddHours(1));
        var quotations = new StubQuotationRepository(quotation);

        var voided = await ApplyAsync(quotations, order, Guid.CreateVersion7());

        Assert.False(voided);
        Assert.Empty(quotations.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }

    // Datos anteriores al 2026-09-13: la cotización siguió en Sent con su pedido y después venció.
    [Fact]
    public async Task ApplyLeavesAnExpiredQuotationWithoutHistory()
    {
        var (_, order) = Converted();
        var expired = SentQuotation();
        expired.Expire(Now.AddDays(60));
        var quotations = new StubQuotationRepository(expired);

        var voided = await ApplyAsync(quotations, order, Guid.CreateVersion7());

        Assert.False(voided);
        Assert.Equal(QuotationStatus.Expired, expired.Status);
        Assert.Empty(quotations.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }
}
