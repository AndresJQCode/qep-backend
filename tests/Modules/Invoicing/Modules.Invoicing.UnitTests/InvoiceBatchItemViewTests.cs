using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-11-24 §2: lo que la pantalla lee de un ítem de tanda y de su fila (errores del proveedor, avisos y qué se ofrece), a partir
/// del estado efectivo que prueba <c>InvoiceBatchItemEffectiveStateTests</c>.</summary>
public sealed class InvoiceBatchItemViewTests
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
            Now, InvoiceFixtures.Timings);

    private static Invoice Unanswered()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkUnanswered("siigo.invoice.timeout", null, Now);
        return invoice;
    }

    private static InvoiceBatchItem NewItem() =>
        InvoiceBatch.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], Now).Items[0];

    // El ítem se cerró antes de lo último que le pasó a la fila (otro reenvío, el vencimiento, una resolución): manda la fila.
    private static InvoiceBatchItem ToConfirm(Invoice invoice) => ToConfirm(invoice, "siigo.invoice.network", Now.AddMinutes(-1));

    private static InvoiceBatchItem ToConfirm(Invoice invoice, string? errorCode, DateTimeOffset settledAt)
    {
        var item = NewItem();
        item.MarkToConfirm(invoice.Id, errorCode, settledAt);
        return item;
    }

    // Los códigos de Siigo de la fila son del envío que dejó su código: junto al motivo de un reenvío que no salió mezclarían dos
    // intentos.
    [Theory]
    [InlineData("siigo.connection_unavailable")]
    [InlineData("siigo.invoice_batch.forbidden")]
    public void ACodeOfTheItemThatIsNotTheRowOneTravelsWithoutTheProviderErrorsOfTheRow(string itemCode)
    {
        var invoice = UnansweredByADeadService();
        var item = ToConfirm(invoice, itemCode, Now.AddMinutes(5));

        var dto = DtoOf(item, invoice, Now.AddMinutes(5));

        Assert.Equal(itemCode, dto.ErrorCode);
        Assert.Empty(dto.ProviderErrors);
    }

    // El envío normal copia el código de la fila, y un ítem sin código muestra el de ella: son del mismo intento.
    [Theory]
    [InlineData("siigo.invoice.siigo_service")]
    [InlineData(null)]
    public void TheCodeOfAnUnchangedRowKeepsItsProviderErrors(string? itemCode)
    {
        var invoice = UnansweredByADeadService();
        var item = ToConfirm(invoice, itemCode, Now.AddMinutes(5));

        var dto = DtoOf(item, invoice, Now.AddMinutes(5));

        Assert.Equal("siigo.invoice.siigo_service", dto.ErrorCode);
        Assert.Equal(["documents_service"], dto.ProviderErrors);
    }

    [Fact]
    public void ARowThatChangedLaterTravelsWithItsProviderErrors()
    {
        var invoice = UnansweredByADeadService();
        var item = ToConfirm(invoice, "siigo.connection_unavailable", Now.AddMinutes(-1));

        var dto = DtoOf(item, invoice, Now.AddMinutes(1));

        Assert.Equal("siigo.invoice.siigo_service", dto.ErrorCode);
        Assert.Equal(["documents_service"], dto.ProviderErrors);
    }

    // Fuera de por confirmar nada cambia: una que alguien declaró inexistente sigue mostrando lo que contestó Siigo.
    [Fact]
    public void AResolvedMissingItemKeepsTheProviderErrorsOfItsRow()
    {
        var invoice = UnansweredByADeadService();
        var item = ToConfirm(invoice);
        invoice.ResolveMissing(Now.AddMinutes(10));

        var dto = DtoOf(item, invoice, Now.AddMinutes(10));

        Assert.Equal("invoicing.invoice.resolved_missing", dto.ErrorCode);
        Assert.Equal(["documents_service"], dto.ProviderErrors);
    }

    private static Invoice UnansweredByADeadService()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);
        invoice.MarkUnanswered("siigo.invoice.siigo_service", "documents_service", Now);
        return invoice;
    }

    private static InvoiceBatchItemDto DtoOf(InvoiceBatchItem item, Invoice invoice, DateTimeOffset now) =>
        InvoiceBatchItemDto.From(item, item.Effective(invoice, now), invoice, null, false, Providers, Codes);

    private static readonly IInvoicingProvider[] Providers =
        [new ScriptedProvider(InvoiceFixtures.Provider) { Name = "Proveedor guionado" }];

    private static readonly InvoicingStoredCodes Codes = new([]);

    private static InvoiceDto RowOf(Invoice invoice, DateTimeOffset now, bool queued = false) =>
        InvoiceDto.From(
            invoice, new InvoicingProviderRefDto(InvoiceFixtures.Provider, "Proveedor guionado"), Codes, now, queued: queued);

    [Fact]
    public void AnItemShowsTheProviderOfItsLinkedInvoice()
    {
        var invoice = CreatedInSiigo();
        var item = NewItem();
        item.MarkInvoiced("FV-1-9", Now, invoice.Id);

        var dto = DtoOf(item, invoice, Now);

        Assert.Equal(new InvoicingProviderRefDto("fake", "Proveedor guionado"), dto.Provider);
    }

    [Fact]
    public void AnItemWithoutInvoiceHasNoProvider()
    {
        var item = NewItem();
        item.MarkSkipped("invoicing.invoice.not_ready", [], Now);

        var dto = InvoiceBatchItemDto.From(item, item.Effective(null, Now), null, null, false, Providers, Codes);

        Assert.Null(dto.Provider);
    }

    [Fact]
    public void AnItemStoredWithASecondSliceBatchCodeReadsTheContractOne()
    {
        var item = NewItem();
        item.MarkFailed("invoicing.invoice_batch.forbidden", Now);

        var dto = InvoiceBatchItemDto.From(item, item.Effective(null, Now), null, null, false, Providers, Codes);

        Assert.Equal("invoicing.batch.forbidden", dto.ErrorCode);
    }

    // «No se pudo marcar el pedido» era de una factura que ya no existe: no hay número que marcar.
    [Fact]
    public void AnAnnulledItemNoLongerWarnsOfTheOrderMark()
    {
        var invoice = CreatedInSiigo();
        var item = NewItem();
        item.MarkInvoiced("FV-1-9", Now, invoice.Id, orderMarkFailed: true);
        invoice.MarkAnnulled(false, Now.AddMinutes(1));

        var dto = DtoOf(item, invoice, Now.AddMinutes(1));

        Assert.False(dto.OrderMarkFailed);
        Assert.Null(dto.InvoiceNumber);
        Assert.Empty(dto.ProviderErrors);
        Assert.Equal((false, false, false), (dto.CanResend, dto.CanResolve, dto.CanResolveMissing));
    }

    private static Invoice CreatedInSiigo()
    {
        var invoice = Unanswered();
        invoice.MarkCreated("id-1", "FV-1-9", 100m, null, Now);
        return invoice;
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("unknown")]
    public void AFreightCodeCarriesNoProviderErrorsOfTheOrderRow(string freightCase)
    {
        var invoice = UnansweredByADeadService();
        var item = ToConfirm(invoice);
        invoice.ResolveExists("FV-1-9", Now);

        var dto = InvoiceBatchItemDto.From(
            item, item.Effective(invoice, Now, FreightIn(invoice, freightCase)), invoice, null, false, Providers, Codes);

        Assert.Empty(dto.ProviderErrors);
        Assert.False(dto.CanResend);
        Assert.False(dto.CanResolve);
    }

    // «Existe» se acepta con el pedido en una tanda; «No existe» responde 409.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void MissingIsNotOfferedWhileABatchHoldsTheOrder(bool queued, bool canResolveMissing)
    {
        var invoice = Unanswered();
        var item = ToConfirm(invoice);
        var now = Now.AddMinutes(10);

        var dto = InvoiceBatchItemDto.From(item, item.Effective(invoice, now), invoice, null, queued, Providers, Codes);
        var row = RowOf(invoice, now, queued);

        Assert.Equal((true, canResolveMissing), (dto.CanResolve, dto.CanResolveMissing));
        Assert.Equal((true, canResolveMissing), (row.CanResolve, row.CanResolveMissing));
    }

    [Fact]
    public void ARowThatOffersNoResolutionDoesNotOfferMissingEither()
    {
        var invoice = NewInvoice();
        invoice.BeginSend(Now);

        var row = RowOf(invoice, Now);

        Assert.Equal((false, false), (row.CanResolve, row.CanResolveMissing));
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

    // El detalle de la fila del pedido es de otro intento: no explica que falte la de flete.
    [Fact]
    public void AFreightPendingItemCarriesNoProviderErrors()
    {
        var invoice = UnansweredByADeadService();
        var item = ToConfirm(invoice);
        invoice.ResolveExists("FV-1-9", Now);

        var dto = InvoiceBatchItemDto.From(
            item, item.Effective(invoice, Now, PendingFreight(invoice)), invoice, null, false, Providers, Codes);

        Assert.Equal("invoicing.invoice.freight_pending", dto.ErrorCode);
        Assert.Empty(dto.ProviderErrors);
    }

    private static Invoice PendingFreight(Invoice order) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(),
            order.TenantId, InvoiceFixtures.Provider,
            order.ConnectionId,
            order.OrderId,
            InvoiceKind.Freight,
            """{"a":1}""",
            7,
            Guid.CreateVersion7(),
            Now, InvoiceFixtures.Timings);

}
