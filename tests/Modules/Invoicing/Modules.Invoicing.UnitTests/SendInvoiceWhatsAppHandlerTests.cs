using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// Enviar la factura por WhatsApp (spec 2026-11-21): el caso de uso sólo orquesta (autoriza, busca la fila, pide el PDF al proveedor, lo
/// entrega por el puerto y audita) y la lista marca <c>canSendWhatsApp</c>. El canal, el teléfono y la plantilla son de Quotations.
/// </summary>
public sealed class SendInvoiceWhatsAppHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D];

    [Fact]
    public async Task ASuccessfulSendLoadsThePdfSendsItAndAudits()
    {
        var row = CreatedRow();
        var harness = new Harness([row]);

        var result = await harness.Send(row.Id);

        Assert.True(result.Sent);
        Assert.Equal([row.ProviderInvoiceId!], harness.Provider.Calls.Select(call => call.ProviderInvoiceId));
        var sent = Assert.Single(harness.Delivery.Sent);
        Assert.Equal((TenantId, OrderId, "FV-1-123", 288490.5m), (sent.TenantId, sent.OrderId, sent.InvoiceNumber, sent.InvoiceTotal));
        Assert.Equal(Pdf, sent.Pdf);
        var audit = Assert.Single(harness.Audit.Details);
        Assert.Equal(
            (TenantId, harness.Context.SubjectId, InvoicingAuditActions.InvoiceWhatsAppSent, InvoicingAuditActions.InvoiceResourceType, row.Id.ToString()),
            (audit.TenantId, audit.ActorId, audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal("invoicing.invoice.whatsapp_sent", InvoicingAuditActions.InvoiceWhatsAppSent);
        Assert.Equal(1, harness.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AnInvoiceOfAnotherOrderIsNotFoundAndNothingIsCalled()
    {
        var harness = new Harness([CreatedRow(orderId: Guid.CreateVersion7())]);

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => harness.Send(harness.Rows[0].Id));

        Assert.Equal(InvoicingErrorCodes.InvoiceNotFound, error.Code);
        harness.AssertNothingCalled();
    }

    [Fact]
    public async Task AnInvoiceWithoutPdfIsNotFoundAndNothingIsCalled()
    {
        var pending = PendingRow();
        var harness = new Harness([pending]);

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => harness.Send(pending.Id));

        Assert.Equal(InvoicingErrorCodes.InvoiceNotFound, error.Code);
        harness.AssertNothingCalled();
    }

    [Fact]
    public async Task WithoutThePermissionItIs403NotNotFound()
    {
        var row = CreatedRow();
        var harness = new Harness([row], hasPermission: false);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => harness.Send(row.Id));

        Assert.Equal("authorization.denied", error.Code);
        harness.AssertNothingCalled();
    }

    [Fact]
    public async Task ASendFailureIsNotAuditedAsSent()
    {
        var row = CreatedRow();
        var failure = new InvalidOperationException("invoice.whatsapp.send_failed");
        var harness = new Harness([row], deliveryFailure: failure);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Send(row.Id));

        Assert.Same(failure, error);
        Assert.Empty(harness.Audit.Details);
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    [Fact]
    public async Task TheAuditCarriesNeitherPhoneNorContent()
    {
        var row = CreatedRow();
        var harness = new Harness([row]);

        await harness.Send(row.Id);

        var json = Assert.Single(harness.Audit.Details).Details;
        using var document = JsonDocument.Parse(json);
        Assert.Equal(
            ["errorCode", "fromStatus", "kind", "number", "orderId", "outcome", "status"],
            [.. document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)]);
        Assert.DoesNotContain(Convert.ToBase64String(Pdf), json, StringComparison.Ordinal);
        Assert.DoesNotContain("phone", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheListMarksCanSendWhatsAppOnlyWhenThePdfExistsAndDeliveryCan()
    {
        var withPdf = CreatedRow();
        var withoutPdf = PendingRow(InvoiceKind.Freight);

        var allowed = await new Harness([withPdf, withoutPdf], canSend: true).List();
        var denied = await new Harness([withPdf, withoutPdf], canSend: false).List();

        Assert.Equal(
            [(InvoiceKind.Order.ToString(), true), (InvoiceKind.Freight.ToString(), false)],
            [.. allowed.Select(dto => (dto.Kind, dto.CanSendWhatsApp))]);
        Assert.All(denied, dto => Assert.False(dto.CanSendWhatsApp));
    }

    [Fact]
    public async Task TheListDoesNotAskDeliveryWhenNoRowHasPdf()
    {
        var harness = new Harness([PendingRow()], canSend: true);

        var list = await harness.List();

        Assert.All(list, dto => Assert.False(dto.CanSendWhatsApp));
        Assert.Equal(0, harness.Delivery.CanSendCalls);
    }

    // La pregunta es una pista opcional: que falle no puede tumbar la lista, que trae las filas que la pantalla tiene que mostrar.
    [Fact]
    public async Task AFailingAvailabilityCheckStillListsEveryRowWithoutTheHint()
    {
        var harness = new Harness([CreatedRow(), PendingRow(InvoiceKind.Freight)], canSendFailure: new InvalidOperationException("db down"));

        var list = await harness.List();

        Assert.Equal(2, list.Count);
        Assert.All(list, dto => Assert.False(dto.CanSendWhatsApp));
        Assert.Equal(1, harness.Delivery.CanSendCalls);
    }

    [Fact]
    public async Task ACancelledAvailabilityCheckStillPropagates()
    {
        var harness = new Harness([CreatedRow()], canSendFailure: new OperationCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => harness.List(cancelled.Token));
    }

    // Un timeout del HttpClient llega como TaskCanceledException aunque nadie haya cancelado la petición: es una falla, no una cancelación.
    [Fact]
    public async Task ATimeoutThatIsNotACancellationOfTheRequestFallsBackToNoHint()
    {
        var harness = new Harness([CreatedRow()], canSendFailure: new TaskCanceledException("timeout"));

        var list = await harness.List();

        Assert.All(list, dto => Assert.False(dto.CanSendWhatsApp));
    }

    [Fact]
    public async Task TheListAsksDeliveryOnceForTheWholeRequest()
    {
        var harness = new Harness([CreatedRow(), CreatedRow(InvoiceKind.Freight)], canSend: true);

        await harness.List();

        Assert.Equal(1, harness.Delivery.CanSendCalls);
    }

    private static Invoice PendingRow(InvoiceKind kind = InvoiceKind.Order, Guid? orderId = null) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, InvoiceFixtures.Provider, ConnectionId, orderId ?? OrderId, kind, """{"a":1}""", 7, SubjectId, Now,
            InvoiceFixtures.Timings);

    private static Invoice CreatedRow(InvoiceKind kind = InvoiceKind.Order, Guid? orderId = null)
    {
        var row = PendingRow(kind, orderId);
        row.MarkCreated($"p-{Guid.CreateVersion7():N}", "FV-1-123", 288490.5m, null, Now);
        return row;
    }

    private sealed class Harness
    {
        public Harness(
            IEnumerable<Invoice> rows, bool hasPermission = true, Exception? deliveryFailure = null, bool canSend = true, Exception? canSendFailure = null)
        {
            Rows = [.. rows];
            Delivery = new RecordingDelivery(deliveryFailure, canSend, canSendFailure);
            Provider = new ScriptedProvider { Pdf = _ => new InvoicePdf(SendInvoiceWhatsAppHandlerTests.Pdf) };
            Context = new ExecutionContext(SubjectId, TenantId, hasPermission);
            foreach (var row in Rows)
            {
                Invoices.Add(row);
            }
        }

        public Invoice[] Rows { get; }

        public RecordingDelivery Delivery { get; }

        public ScriptedProvider Provider { get; }

        public FakeInvoiceRepository Invoices { get; } = new();

        public ExecutionContext Context { get; }

        public FakeAuditPublisher Audit { get; } = new(new EventLog());

        public RecordingUnitOfWork UnitOfWork { get; } = new();

        public Task<InvoiceWhatsAppSent> Send(Guid invoiceId) =>
            new SendInvoiceWhatsAppHandler(
                Context, new NoModuleRegistry(), InvoicingDoubles.Access(), [Provider], Invoices, Delivery, UnitOfWork, Audit, new FakeClock(Now))
                .HandleAsync(new SendInvoiceWhatsAppCommand(TenantId, OrderId, invoiceId), TestContext.Current.CancellationToken);

        public async Task<IReadOnlyList<InvoiceDto>> List(CancellationToken? cancellationToken = null) =>
            await new GetInvoicesHandler(
                Context, new NoModuleRegistry(), InvoicingDoubles.Access(), Invoices, UnitOfWork, new FakeClock(Now), Delivery, new NoBatches(),
                new MarkedOrders(), new InvoiceDtoReader([Provider], new InvoicingStoredCodes([])), NullLogger<GetInvoicesHandler>.Instance)
                .HandleAsync(new GetInvoicesQuery(TenantId, OrderId), cancellationToken ?? TestContext.Current.CancellationToken);

        public void AssertNothingCalled()
        {
            Assert.Empty(Provider.Calls);
            Assert.Empty(Delivery.Sent);
            Assert.Empty(Audit.Details);
            Assert.Equal(0, UnitOfWork.Saves);
        }
    }

    private sealed class ExecutionContext(Guid subjectId, Guid tenantId, bool hasPermission) : IExecutionContext
    {
        public Guid SubjectId { get; } = subjectId;

        public TenantId TenantId { get; } = new(tenantId);

        public bool HasPermission(string permission) => hasPermission;
    }

    private sealed record SentInvoice(Guid TenantId, Guid OrderId, string InvoiceNumber, decimal? InvoiceTotal, byte[] Pdf);

    private sealed class RecordingDelivery(Exception? failure, bool canSend, Exception? canSendFailure = null) : IInvoiceWhatsApp
    {
        public List<SentInvoice> Sent { get; } = [];

        public int CanSendCalls { get; private set; }

        public Task SendAsync(
            Guid tenantId, Guid orderId, string invoiceNumber, decimal? invoiceTotal, ReadOnlyMemory<byte> pdf, CancellationToken cancellationToken)
        {
            if (failure is not null)
            {
                throw failure;
            }

            Sent.Add(new SentInvoice(tenantId, orderId, invoiceNumber, invoiceTotal, pdf.ToArray()));
            return Task.CompletedTask;
        }

        public Task<bool> CanSendAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
        {
            CanSendCalls++;
            if (canSendFailure is not null)
            {
                throw canSendFailure;
            }

            return Task.FromResult(canSend);
        }
    }

    private sealed class RecordingUnitOfWork : IInvoicingUnitOfWork
    {
        public int Saves { get; private set; }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.CompletedTask;
        }

        public Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
