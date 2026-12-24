using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>El envío de una factura al proveedor y el registro de lo que contesta, iguales para un pedido y para un cobro (tarjeta 677).</summary>
public sealed class InvoiceSenderTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private readonly EventLog _log = new();
    private readonly ScriptedProvider _provider = new();
    private readonly FakeUnitOfWork _unitOfWork;
    private readonly FakeAuditPublisher _audit;

    public InvoiceSenderTests()
    {
        _unitOfWork = new FakeUnitOfWork(_log);
        _audit = new FakeAuditPublisher(_log);
    }

    private InvoiceSender Sender() => new([_provider], _unitOfWork, _audit, new IssuerContext(Tenant), new FakeClock(Now), NullLogger.Instance);

    private static Invoice Sending()
    {
        var row = Invoice.PendingForProjectCharge(
            Guid.CreateVersion7(), Tenant, InvoiceFixtures.Provider, Guid.CreateVersion7(), Guid.CreateVersion7(), "{\"a\":1}", 3,
            Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);
        row.BeginSend(Now);
        return row;
    }

    private Task<InvoiceSendOutcome> RecordAsync(Invoice row, InvoiceSendResult result, bool sourceChanged = false) =>
        Sender().RecordAsync(row, result, _ => Task.FromResult(sourceChanged), Now, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACreatedInvoiceKeepsTheNumberAndSaysIfTheSourceChanged(bool changed)
    {
        var row = Sending();

        var outcome = await RecordAsync(row, new InvoiceSendResult.Created("p-1", "FV-1-123", 119m, null), changed);

        Assert.Equal(InvoiceSendOutcome.Created, outcome);
        Assert.Equal(InvoiceStatus.Created, row.Status);
        Assert.Equal("FV-1-123", row.Number);
        Assert.Equal(changed, row.OrderChanged);
        Assert.Equal(InvoicingAuditActions.InvoiceCreated, Assert.Single(_audit.Details).Action);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ARejectionLeavesItRejected()
    {
        var row = Sending();

        var outcome = await RecordAsync(row, new InvoiceSendResult.Rejected(InvoiceRejection.Data, "invalid_reference", null, null));

        Assert.Equal(InvoiceSendOutcome.Rejected, outcome);
        Assert.Equal(InvoiceStatus.Rejected, row.Status);
        Assert.Equal(InvoicingAuditActions.InvoiceRejected, Assert.Single(_audit.Details).Action);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoAnswerAwaitsAPersonOnlyIfTheRequestCouldHaveLeft(bool mayHaveLeft)
    {
        var row = Sending();

        var outcome = await RecordAsync(row, new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, mayHaveLeft));

        Assert.Equal(InvoiceSendOutcome.Unconfirmed, outcome);
        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal(mayHaveLeft, row.UnansweredAt is not null);
        Assert.Equal(InvoicingErrorCodes.InvoiceTimeout, row.ErrorCode);
        Assert.Equal(mayHaveLeft ? 1 : 0, _audit.Details.Count);
    }

    [Fact]
    public async Task APaymentsRejectionIsResentOnceWithTheAdjustment()
    {
        var row = Sending();
        var firstKey = row.IdempotencyKey;
        var answers = new Queue<InvoiceSendResult>(
        [
            new InvoiceSendResult.Rejected(InvoiceRejection.PaymentsTotal, "invalid_total_payments", 119m, "{\"a\":2}"),
            new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Network, true),
        ]);
        _provider.Send = _ => answers.Dequeue();

        var result = await Sender().PostAsync(row, [], CancellationToken.None);

        Assert.IsType<InvoiceSendResult.NoAnswer>(result);
        Assert.Equal(["{\"a\":1}", "{\"a\":2}"], _provider.Sent.Select(sent => sent.Payload));
        Assert.Equal(firstKey, _provider.Sent[0].IdempotencyKey);
        Assert.NotEqual(firstKey, _provider.Sent[1].IdempotencyKey);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(InvoiceSendOutcome.Unconfirmed, await RecordAsync(row, result));
        Assert.NotNull(row.UnansweredAt);
    }
}
