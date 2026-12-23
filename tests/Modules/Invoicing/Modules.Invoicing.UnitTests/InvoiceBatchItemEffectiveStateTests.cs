using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-11-24 §2: el estado que se devuelve de un ítem por confirmar se calcula al leer, con la fila de la factura
/// enlazada.</summary>
public sealed class InvoiceBatchItemEffectiveStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private static Invoice NewInvoice() =>
        Invoice.PendingFor(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            InvoiceFixtures.Provider,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            InvoiceKind.Order,
            """{"a":1}""",
            7,
            Guid.CreateVersion7(),
            Now,
            InvoiceFixtures.Timings);

    private static Invoice Unanswered()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkUnanswered("invoicing.invoice.timeout", null, Now);
        return invoice;
    }

    private static InvoiceBatchItem NewItem() =>
        InvoiceBatch.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], Now).Items[0];

    // El ítem se cerró antes de lo último que le pasó a la fila (otro reenvío, el vencimiento, una resolución): manda la fila.
    private static InvoiceBatchItem ToConfirm(Invoice invoice) => ToConfirm(invoice, "invoicing.invoice.network", Now.AddMinutes(-1));

    private static InvoiceBatchItem ToConfirm(Invoice invoice, string? errorCode, DateTimeOffset settledAt)
    {
        var item = NewItem();
        item.MarkToConfirm(invoice.Id, errorCode, settledAt);
        return item;
    }

    // Los ítems guardados antes de la mudanza conservan su prefijo: se leen igual que los nuevos, sin el detalle de la fila, que es de
    // otro intento.
    [Theory]
    [InlineData("siigo.invoice.freight_pending")]
    [InlineData("invoicing.invoice.freight_pending")]
    public void AnItemStoredWithAnOldFreightCodeReadsLikeANewOne(string storedCode)
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkCreated("id-1", "FV-1-9", 100m, null, Now);
        invoice.MarkStampRejected("dian_error", "dian_error", Now);
        var item = NewItem();
        item.MarkFailed(storedCode, Now, invoice.Id);

        var dto = InvoiceBatchItemDto.From(item, item.Effective(invoice, Now), invoice, null, false, new InvoiceDtoReader([], new InvoicingStoredCodes([])));

        Assert.Equal(storedCode, dto.ErrorCode);
        Assert.Empty(dto.ProviderErrors);
    }

    // Un reenvío que no se pudo hacer (conexión, permiso) no toca la fila: su código es el de un envío anterior y no dice por qué no salió
    // éste. Con la misma hora también manda el ítem: la recuperación y el envío normal copian el de la fila.
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void AnItemSettledAfterTheLastChangeOfItsRowShowsItsOwnCode(int minutesAfter)
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice, "invoicing.connection_unavailable", Now.AddMinutes(minutesAfter));

        var state = item.Effective(invoice, Now.AddMinutes(minutesAfter));

        Assert.Equal(
            (InvoiceBatchItemStatus.ToConfirm, "invoicing.connection_unavailable"), (state.Status, state.ErrorCode));
    }

    private static Invoice UnansweredByADeadService()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkUnanswered("invoicing.invoice.provider_service", "documents_service", Now);
        return invoice;
    }

    [Fact]
    public void ARowThatChangesAfterTheItemSettledDecidesTheCode()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice, "invoicing.connection_unavailable", Now.AddMinutes(5));
        invoice.BeginSend(Now.AddMinutes(10));
        invoice.MarkUnanswered("invoicing.invoice.provider_service", "documents_service", Now.AddMinutes(11));

        var state = item.Effective(invoice, Now.AddMinutes(12));

        Assert.Equal("invoicing.invoice.provider_service", state.ErrorCode);
    }

    [Fact]
    public void ARowThatExpiresAfterTheItemSettledDecidesTheCode()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice, "invoicing.invoice_batch.forbidden", Now.AddMinutes(5));
        invoice.ExpireIfStale(Now.AddHours(25));

        var state = item.Effective(invoice, Now.AddHours(25));

        Assert.Equal("invoicing.invoice.timeout", state.ErrorCode);
    }

    [Fact]
    public void AnItemWithoutACodeTakesTheOneOfItsUnchangedRow()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice, null, Now.AddMinutes(5));

        var state = item.Effective(invoice, Now.AddMinutes(5));

        Assert.Equal("invoicing.invoice.timeout", state.ErrorCode);
    }

    [Fact]
    public void ARowThatChangedWithoutACodeKeepsTheItemCode()
    {
        var invoice = NewInvoice();
        var item = ToConfirm(invoice, "invoicing.connection_unavailable", Now);
        invoice.BeginSend(Now.AddMinutes(1));

        var state = item.Effective(invoice, Now.AddMinutes(1) + InvoiceFixtures.Timings.SendLease);

        Assert.Null(invoice.ErrorCode);
        Assert.Equal("invoicing.connection_unavailable", state.ErrorCode);
    }

    [Fact]
    public void AToConfirmWhoseInvoiceIsBeingSentLooksSending()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.BeginSend(Now.AddMinutes(1));

        var state = item.Effective(invoice, Now.AddMinutes(2));

        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Sending, null, null, false, false, null), state);
    }

    [Fact]
    public void AToConfirmWhoseInvoiceChangedLaterStaysToConfirmWithTheRowCodeAndItsActions()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);

        var state = item.Effective(invoice, Now.AddMinutes(1));

        Assert.Equal(
            new InvoiceBatchItemState(
                InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.timeout", null, true, true, Now + InvoiceFixtures.Timings.MissingResolutionDelay),
            state);
    }

    // Un primer envío cortado o muerto: la fila no tiene código, y el del ítem es lo único que dice qué pasó.
    [Fact]
    public void AToConfirmWhoseRowHasNoCodeKeepsTheItemCode()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        var item = NewItem();
        item.MarkToConfirm(invoice.Id, "invoicing.invoice.interrupted", Now);

        var state = item.Effective(invoice, Now + InvoiceFixtures.Timings.SendLease);

        Assert.Null(invoice.ErrorCode);
        Assert.Equal((InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.interrupted"), (state.Status, state.ErrorCode));
    }

    // Como en la pantalla del pedido: una que nunca salió (falla de configuración) se reintenta, pero no ofrece «Existe / No existe».
    [Fact]
    public void AToConfirmWhoseInvoiceNeverLeftIsNotOfferedForResolution()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkTransient("invoicing.invoice.unavailable", Now);
        var item = ToConfirm(invoice);

        var state = item.Effective(invoice, Now.AddMinutes(1));

        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.unavailable", null, true, false, null), state);
    }

    // Pasadas las 24 horas es Unknown aunque nadie la haya leído desde el pedido: se ofrece resolver.
    [Fact]
    public void AToConfirmWhoseStalePendingWasNotExpiredYetCanBeResolved()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkTransient("invoicing.invoice.unavailable", Now);
        var item = ToConfirm(invoice);

        var state = item.Effective(invoice, Now.AddHours(25));

        Assert.Equal(InvoiceStatus.Pending, invoice.Status);
        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.unavailable", null, false, true, null), state);
    }

    [Fact]
    public void AToConfirmWhoseInvoiceIsUnknownCanOnlyBeResolved()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.ExpireIfStale(Now.AddHours(25));

        var state = item.Effective(invoice, Now.AddHours(25));

        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.timeout", null, false, true, null), state);
    }

    [Fact]
    public void AToConfirmWhoseInvoiceBecameUnknownRightAfterASendStillSaysSinceWhenMissingCanBeDeclared()
    {
        var invoice = NewInvoice();
        var sentAt = Now + InvoiceFixtures.Timings.SafeResendWindow - TimeSpan.FromMinutes(1);
        invoice.BeginSend(sentAt);
        invoice.MarkUnanswered("invoicing.invoice.timeout", null, sentAt);
        var item = ToConfirm(invoice);
        invoice.ExpireIfStale(sentAt.AddMinutes(2));

        var state = item.Effective(invoice, sentAt.AddMinutes(2));

        Assert.Equal(
            new InvoiceBatchItemState(
                InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.timeout", null, false, true, sentAt.AddMinutes(10)),
            state);
    }

    [Theory]
    [InlineData(InvoiceStatus.Created)]
    [InlineData(InvoiceStatus.Stamped)]
    [InlineData(InvoiceStatus.StampRejected)]
    public void AToConfirmWhoseInvoiceIsCreatedLooksInvoicedWithTheRowNumber(InvoiceStatus status)
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.MarkCreated("id-1", "FV-1-9", 100m, status == InvoiceStatus.Stamped ? "cufe" : null, Now);
        if (status == InvoiceStatus.StampRejected)
        {
            invoice.MarkStampRejected("dian.rejected", "Regla 90", Now);
        }

        var state = item.Effective(invoice, Now);

        Assert.Equal(status, invoice.Status);
        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Invoiced, null, "FV-1-9", false, false, null), state);
    }

    [Fact]
    public void AToConfirmWhoseInvoiceWasResolvedMissingLooksFailedWithResolvedMissing()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.ResolveMissing(Now.AddMinutes(10));

        var state = item.Effective(invoice, Now.AddMinutes(10));

        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.Failed, "invoicing.invoice.resolved_missing", null, false, false, null), state);
    }

    [Fact]
    public void AToConfirmWhoseInvoiceIsRejectedLooksFailedWithTheRowCode()
    {
        var invoice = NewInvoice();
        var item = ToConfirm(invoice);
        invoice.MarkRejected("invoicing.invoice.rejected", "invalid_reference", null, Now);

        var state = item.Effective(invoice, Now);

        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Failed, "invoicing.invoice.rejected", null, false, false, null), state);
    }

    // Spec 2026-11-25 §1: se resolvió como existente (o salió) y después se anuló en el proveedor: el pedido ya no está facturado por esa tanda.
    [Fact]
    public void AToConfirmWhoseInvoiceWasAnnulledLooksFailedWithTheRowCode()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.MarkCreated("id-1", "FV-1-9", 100m, null, Now);
        invoice.MarkAnnulled(false, Now.AddMinutes(1));

        var state = item.Effective(invoice, Now.AddMinutes(1));

        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.Failed, "invoicing.invoice.annulled_by_provider", null, false, false, null),
            state);
    }

    // El que se guardó facturado también sigue a la anulación: sin número y sin nada que ofrecer.
    [Theory]
    [InlineData(false, "invoicing.invoice.annulled_by_provider")]
    [InlineData(true, "invoicing.invoice.deleted_by_provider")]
    public void AStoredInvoicedItemWhoseInvoiceWasAnnulledLooksFailedWithTheRowCode(bool deleted, string code)
    {
        var invoice = CreatedAtTheProvider();
        var item = NewItem();
        item.MarkInvoiced("FV-1-9", Now, invoice.Id);
        invoice.MarkAnnulled(deleted, Now.AddMinutes(1));

        var state = item.Effective(invoice, Now.AddMinutes(1));

        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Failed, code, null, false, false, null), state);
    }

    // Se leía fallido por la de flete: anulada la del pedido, no vuelve a leerse facturado, le pasen o no la de flete.
    [Theory]
    [InlineData("rejected")]
    [InlineData("failed")]
    public void AnItemThatReadFreightNotCreatedNeverLooksInvoicedAfterTheAnnulment(string freightCase)
    {
        var invoice = CreatedAtTheProvider();
        var toConfirm = ToConfirm(invoice);
        var invoiced = NewItem();
        invoiced.MarkInvoiced("FV-1-9", Now, invoice.Id);
        var freight = FreightIn(invoice, freightCase);
        Assert.Equal("invoicing.invoice.freight_not_created", invoiced.Effective(invoice, Now, freight).ErrorCode);
        invoice.MarkAnnulled(false, Now.AddMinutes(1));
        var expected = new InvoiceBatchItemState(
            InvoiceBatchItemStatus.Failed, "invoicing.invoice.annulled_by_provider", null, false, false, null);

        foreach (var item in new[] { toConfirm, invoiced })
        {
            Assert.Equal(expected, item.Effective(invoice, Now.AddMinutes(1), freight));
            Assert.Equal(expected, item.Effective(invoice, Now.AddMinutes(1)));
        }
    }

    private static Invoice CreatedAtTheProvider()
    {
        var invoice = Unanswered();
        invoice.MarkCreated("id-1", "FV-1-9", 100m, null, Now);
        return invoice;
    }

    [Fact]
    public void AnyOtherStoredStatusIsShownAsStored()
    {
        var invoice = Unanswered();
        var pending = NewItem();
        var failed = NewItem();
        failed.MarkFailed("invoicing.invoice.rejected", Now, invoice.Id);
        var invoiced = NewItem();
        invoiced.MarkInvoiced("FV-1-1", Now, invoice.Id);

        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.Pending, null, null, false, false, null), pending.Effective(invoice, Now));
        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.Failed, "invoicing.invoice.rejected", null, false, false, null),
            failed.Effective(invoice, Now));
        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.Invoiced, null, "FV-1-1", false, false, null),
            invoiced.Effective(invoice, Now));
    }

    [Fact]
    public void AnInvoiceOfAnotherIdIsIgnored()
    {
        var item = ToConfirm(Unanswered());
        var other = Unanswered();
        other.MarkCreated("id-9", "FV-1-99", 100m, null, Now);
        var stored = new InvoiceBatchItemState(InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.network", null, false, false, null);

        Assert.Equal(stored, item.Effective(other, Now));
        Assert.Equal(stored, item.Effective(null, Now));
    }

    // La del pedido existe pero la de flete no salió, o salió y no tuvo respuesta: «facturado» la dejaría sin mandar a la vista de nadie.
    [Theory]
    [InlineData("waiting")]
    [InlineData("unanswered")]
    [InlineData("dead-send")]
    public void AToConfirmWhoseOrderInvoiceExistsWithAPendingFreightLooksFailedAsFreightPending(string freightCase)
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.ResolveExists("FV-1-9", Now);
        var freight = PendingFreight(invoice);
        if (freightCase != "waiting")
        {
            freight.BeginSend(Now);
        }

        if (freightCase == "unanswered")
        {
            freight.MarkUnanswered("invoicing.invoice.timeout", "request_timeout", Now);
        }

        var state = item.Effective(invoice, Now + InvoiceFixtures.Timings.SendLease, freight);

        Assert.Equal(
            new InvoiceBatchItemState(InvoiceBatchItemStatus.Failed, "invoicing.invoice.freight_pending", null, false, false, null), state);
    }

    [Fact]
    public void AToConfirmWhoseFreightIsBeingSentLooksSending()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.ResolveExists("FV-1-9", Now);
        var freight = PendingFreight(invoice);
        freight.BeginSend(Now);

        var state = item.Effective(invoice, Now.AddMinutes(1), freight);

        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Sending, null, null, false, false, null), state);
    }

    [Fact]
    public void AFreightThatIsNoLongerPendingLeavesTheItemInvoiced()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        invoice.ResolveExists("FV-1-9", Now);
        var freight = PendingFreight(invoice);
        freight.BeginSend(Now);
        freight.MarkCreated("id-2", "FV-1-10", 10m, null, Now);

        var state = item.Effective(invoice, Now, freight);

        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Invoiced, null, "FV-1-9", false, false, null), state);
    }

    [Fact]
    public void APendingFreightDoesNotChangeAnOrderInvoiceStillToConfirm()
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);

        var state = item.Effective(invoice, Now, PendingFreight(invoice));

        Assert.Equal((InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.timeout"), (state.Status, state.ErrorCode));
    }

    [Theory]
    [InlineData("rejected", InvoiceBatchItemStatus.Failed, "invoicing.invoice.freight_not_created")]
    [InlineData("failed", InvoiceBatchItemStatus.Failed, "invoicing.invoice.freight_not_created")]
    [InlineData("annulled", InvoiceBatchItemStatus.Failed, "invoicing.invoice.freight_not_created")]
    [InlineData("unknown", InvoiceBatchItemStatus.ToConfirm, "invoicing.invoice.freight_unconfirmed")]
    [InlineData("pending", InvoiceBatchItemStatus.Failed, "invoicing.invoice.freight_pending")]
    public void AnOrderWhoseFreightIsNotAtTheProviderNeverLooksInvoiced(
        string freightCase, InvoiceBatchItemStatus status, string code)
    {
        var invoice = Unanswered();
        var resolved = ToConfirm(invoice);
        invoice.ResolveExists("FV-1-9", Now);
        // El que se guardó facturado, porque la de flete fue rechazada en la misma emisión o cambió después, se lee igual.
        var stored = NewItem();
        stored.MarkInvoiced("FV-1-9", Now, invoice.Id);

        foreach (var item in new[] { resolved, stored })
        {
            var state = item.Effective(invoice, Now, FreightIn(invoice, freightCase));

            Assert.Equal(new InvoiceBatchItemState(status, code, null, false, false, null), state);
        }
    }

    [Fact]
    public void AStoredInvoicedItemWithItsFreightAtTheProviderKeepsWhatItSaved()
    {
        var invoice = Unanswered();
        invoice.ResolveExists("FV-1-9", Now);
        var item = NewItem();
        item.MarkInvoiced("FV-1-9", Now, invoice.Id);

        var state = item.Effective(invoice, Now, FreightIn(invoice, "created"));

        Assert.Equal(new InvoiceBatchItemState(InvoiceBatchItemStatus.Invoiced, null, "FV-1-9", false, false, null), state);
    }

    [Fact]
    public void AStoredInvoicedItemWhoseFreightIsBeingSentLooksSending()
    {
        var invoice = Unanswered();
        invoice.ResolveExists("FV-1-9", Now);
        var item = NewItem();
        item.MarkInvoiced("FV-1-9", Now, invoice.Id);
        var freight = PendingFreight(invoice);
        freight.BeginSend(Now);

        var state = item.Effective(invoice, Now.AddMinutes(1), freight);

        Assert.Equal(InvoiceBatchItemStatus.Sending, state.Status);
    }

    private static Invoice FreightIn(Invoice order, string freightCase)
    {
        var freight = PendingFreight(order);
        switch (freightCase)
        {
            case "created":
                freight.BeginSend(Now);
                freight.MarkCreated("id-2", "FV-1-10", 10m, null, Now);
                break;
            case "annulled":
                freight.BeginSend(Now);
                freight.MarkCreated("id-2", "FV-1-10", 10m, null, Now);
                freight.MarkAnnulled(false, Now);
                break;
            case "rejected":
                freight.MarkRejected("invoicing.invoice.rejected", "invalid_reference", null, Now);
                break;
            case "failed":
                freight.MarkFailed("invoicing.invoice.order_rejected", "Discarded.", Now);
                break;
            case "unknown":
                freight.ExpireIfStale(Now + InvoiceFixtures.Timings.SafeResendWindow + TimeSpan.FromMinutes(1));
                break;
        }

        return freight;
    }

    private static Invoice PendingFreight(Invoice order) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(),
            order.TenantId,
            InvoiceFixtures.Provider,
            order.ConnectionId,
            order.OrderId!.Value,
            InvoiceKind.Freight,
            """{"a":1}""",
            7,
            Guid.CreateVersion7(),
            Now,
            InvoiceFixtures.Timings);

    [Fact]
    public void TheCountOrderIsFixed() =>
        Assert.Equal(
            [
                InvoiceBatchItemStatus.Pending,
                InvoiceBatchItemStatus.Sending,
                InvoiceBatchItemStatus.Invoiced,
                InvoiceBatchItemStatus.ToConfirm,
                InvoiceBatchItemStatus.Failed,
                InvoiceBatchItemStatus.Skipped,
            ],
            InvoiceBatchItemState.CountOrder);
}
