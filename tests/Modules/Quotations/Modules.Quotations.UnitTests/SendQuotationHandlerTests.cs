using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.RichText;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// US-12: qué se le entrega al canal de WhatsApp al enviar la cotización. El status HTTP no
/// alcanza para verificarlo — un envío puede responder 200 con el mensaje incompleto.
/// </summary>
public sealed class SendQuotationHandlerTests
{
    private const string PresignedUrl = "https://r2.example.com/cot.pdf?X-Amz-Signature=abc";

    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 9, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly ValidUntil = new(2026, 9, 30);

    // La URL **publica**, no la firmada: Meta no puede descargar el PDF desde una prefirmada de
    // R2 --le falla y descarta el mensaje entero, minutos despues del 200 de Zenvia-- asi que el
    // envio publica una copia con clave aleatoria y manda esa.
    [Fact]
    public async Task SendHandsTheSenderThePublicPdfUrl()
    {
        var harness = NewHandler();

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Equal(RecordingPdfStorage.PublicUrl, harness.Sender.Sent.DocumentUrl);
        Assert.NotEqual(PresignedUrl, harness.Sender.Sent.DocumentUrl);
    }

    // Lo que se publica es el objeto que `QuotationPdfProvider` dejo al dia, no un archivo que
    // el navegador haya subido.
    [Fact]
    public async Task SendPublishesTheCurrentGeneratedDocument()
    {
        var harness = NewHandler();

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Repository.Pdf);
        Assert.Equal(harness.Repository.Pdf.StorageKey, harness.Storage.PublishedKey);
    }

    // El mensaje y el documento salen del mismo ajuste regional (spec 2026-10-23, D-R4).
    [Fact]
    public async Task TheMessageAndTheDocumentUseTheSameNumberFormat()
    {
        var harness = NewHandler(
            tenantDirectory: StubTenantDirectory.WithNumberFormat(TenantNumberFormats.DotDecimal));

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(TenantNumberFormats.DotDecimal, harness.Sender.Sent!.NumberFormat);
        Assert.Equal(",", harness.Renderer.Last!.ThousandsSeparator);
    }

    [Fact]
    public async Task WithoutRegionalSettingsTheMessageHasNoNumberFormat()
    {
        var harness = NewHandler(tenantDirectory: new StubTenantDirectory { Regional = null });

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Null(harness.Sender.Sent!.NumberFormat);
    }

    [Fact]
    public async Task SendHandsTheSenderTheQuotationTotalAndValidity()
    {
        var harness = NewHandler();

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Equal("QUO-2026-0001", harness.Sender.Sent.OrderNumber);
        Assert.Equal(ValidUntil, harness.Sender.Sent.ValidUntil);
        Assert.Equal("Ferretería El Tornillo", harness.Sender.Sent.FullName);
        Assert.Equal("3001234567", harness.Sender.Sent.ToPhone);
    }

    // Spec 2026-10-13 §4.5: el envío deja quotations.quotation.sent.v1 en la misma unidad de trabajo, con el total y la moneda
    // con los que Pipeline mueve el monto del negocio.
    [Fact]
    public async Task SendPublishesTheSentEventWithTheTotalAndCurrency()
    {
        var harness = NewHandler();

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        var published = Assert.Single(harness.Lifecycle.Published);
        Assert.Equal(("sent", CurrentQuotationId, "COP"), (published.Event, published.QuotationId, published.Currency));
        Assert.True(published.Total > 0m);
    }

    // H5 del spec 2026-10-13: reenviar es el mismo hecho para el agregado; el consumidor es idempotente.
    [Fact]
    public async Task AResendPublishesTheSentEventAgain()
    {
        var harness = NewHandler(alreadySent: true);

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Equal("sent", Assert.Single(harness.Lifecycle.Published).Event);
    }

    // Un envío que no llegó a guardarse no avisa nada: el evento sólo existe si la cotización quedó en Sent.
    [Fact]
    public async Task AFailedSendPublishesNothing()
    {
        var harness = NewHandler(whatsAppFailure: new TaskCanceledException("A task was canceled."));

        await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Empty(harness.Lifecycle.Published);
    }

    // Con datos propios de facturacion, la cotizacion se le puede mandar a ese telefono en vez
    // del cliente: quien factura no siempre es quien recibe el WhatsApp. Lo elige la pantalla y
    // viaja como opcion cerrada --Customer o Billing--, no como un telefono suelto.
    [Fact]
    public async Task SendToTheBillingPartyUsesItsPhoneAndName()
    {
        var harness = NewHandler(billing: BillingParty);

        await harness.Handler.HandleAsync(
            NewCommand("Billing"), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Equal("3013574996", harness.Sender.Sent.ToPhone);
        Assert.Equal("Danilo Amaris Ojeda", harness.Sender.Sent.FullName);
    }

    // Sin elegir, sigue yendo al cliente: es lo que hacia antes de que la opcion existiera.
    [Fact]
    public async Task SendWithoutARecipientStillGoesToTheCustomer()
    {
        var harness = NewHandler(billing: BillingParty);

        await harness.Handler.HandleAsync(
            NewCommand(), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Equal("3001234567", harness.Sender.Sent.ToPhone);
    }

    // Pedir el telefono de facturacion cuando la cotizacion factura a los datos del cliente es
    // una opcion que la pantalla no deberia haber ofrecido: 422 con codigo, no un envio
    // silencioso al cliente que nadie pidio.
    [Fact]
    public async Task SendToTheBillingPartyWithoutOneIsRejected()
    {
        var harness = NewHandler();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(
                NewCommand("Billing"), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.billing_phone_missing", error.Code);
        Assert.Null(harness.Sender.Sent);
    }

    [Fact]
    public async Task SendToTheBillingPartyWithoutAPhoneIsRejected()
    {
        var harness = NewHandler(
            billing: new QuotationPartyDetails { Name = "Danilo Amaris Ojeda", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit });

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(
                NewCommand("Billing"), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.billing_phone_missing", error.Code);
    }

    [Fact]
    public async Task SendWithAnUnknownRecipientIsRejected()
    {
        var harness = NewHandler(billing: BillingParty);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(
                NewCommand("Whoever"), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.recipient_invalid", error.Code);
    }

    // Enum.TryParse leería "2" como Contact: el valor numérico tiene que ser el mismo 422 de un nombre desconocido.
    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public async Task ANumericRecipientIsRejectedAsInvalid(string recipient)
    {
        var harness = NewHandler(billing: BillingParty);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(
                NewCommand(recipient), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.recipient_invalid", error.Code);
    }

    // El envio por WhatsApp y la firma de la URL son efectos externos irreversibles: si el
    // agregado no puede pasar a Sent, no se puede haber mandado nada. Sin este guard el cliente
    // recibia la cotizacion y el sistema la dejaba en borrador -- el estado a medias que el
    // orden de este handler existe para evitar.
    [Fact]
    public async Task SendDoesNotReachWhatsAppWhenTheQuotationCannotBeSent()
    {
        var harness = NewHandler(withValidUntil: false);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.valid_until_required", error.Code);
        Assert.Null(harness.Sender.Sent);
        Assert.Null(harness.Storage.PublishedKey);
    }

    // US-12 (reenvío): la cotización ya enviada y sin cambios se vuelve a mandar. Lo que
    // distingue un reenvío de un envío no es lo que sale hacia WhatsApp —es idéntico— sino
    // cómo queda registrado: evento Resent en el historial y acción `.resent` en auditoría.
    [Fact]
    public async Task ResendingAnAlreadySentQuotationRecordsItAsAResend()
    {
        var harness = NewHandler(alreadySent: true);

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Equal(
            QuotationHistoryEventType.Resent,
            Assert.Single(harness.Repository.HistoryEntries).EventType);
        Assert.Equal("quotation.quotation.resent", Assert.Single(harness.Audit.Actions));
    }

    [Fact]
    public async Task SendingADraftRecordsItAsAFirstSend()
    {
        var harness = NewHandler();

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(
            QuotationHistoryEventType.Sent,
            Assert.Single(harness.Repository.HistoryEntries).EventType);
        Assert.Equal("quotation.quotation.sent", Assert.Single(harness.Audit.Actions));
    }

    // Owner, 2026-09-26: enviar es salir del borrador, y desde ahí cada línea conserva el código y
    // el nombre que tenía su producto en el catálogo. Los resuelve el handler, no la pantalla.
    [Fact]
    public async Task SendingSnapshotsTheCatalogProductOfEveryLine()
    {
        var harness = NewHandler();

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        var item = Assert.Single(harness.Repository.Quotation.Items);
        Assert.Equal(("TOR-001", "Tornillo 1/4"), (item.ProductCode, item.ProductName));
    }

    // Si WhatsApp falla la cotizacion sigue en borrador, y un borrador lee el catalogo en vivo:
    // no puede quedar con productos congelados de un envio que no ocurrio.
    [Fact]
    public async Task AFailedSendDoesNotSnapshotTheProducts()
    {
        var harness = NewHandler(
            whatsAppFailure: new TaskCanceledException("A task was canceled."));

        await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Null(Assert.Single(harness.Repository.Quotation.Items).ProductCode);
    }

    // ---- El envio que falla ----
    //
    // El motivo de todo esto: un envio que se caia no dejaba rastro. La transaccion del request
    // se descarta a proposito --la cotizacion tiene que quedar en borrador-- y con ella se iba
    // cualquier registro de que alguien intento enviarla y no pudo.

    [Fact]
    public async Task AFailedSendIsAnnotatedWithTheStageThatBrokeIt()
    {
        var harness = NewHandler(
            whatsAppFailure: new QuotationsDomainException(
                "quotation.whatsapp.send_failed", "Zenvia responded 401: unauthorized"));

        await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        var entry = harness.FailureLog.HistoryEntry;
        Assert.NotNull(entry);
        Assert.Equal(AdvisorId, entry.MemberId);
        // El paso, en el texto que lee quien vende. La traza y la respuesta cruda de Zenvia no
        // estan aca: las guarda el log de la aplicacion, con el resto de las fallas de la API.
        Assert.NotNull(entry.Details);
        Assert.Contains("WhatsApp", entry.Details, StringComparison.Ordinal);
    }

    // La cara del mismo hecho que ve quien vende: sin traza, sin respuesta cruda, en espanol.
    [Fact]
    public async Task AFailedSendLeavesAReadableEntryInTheTimeline()
    {
        var harness = NewHandler(
            whatsAppFailure: new QuotationsDomainException(
                "quotation.whatsapp.send_failed", "Zenvia responded 401: unauthorized"));

        await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        var entry = harness.FailureLog.HistoryEntry;
        Assert.NotNull(entry);
        Assert.Equal(QuotationHistoryEventType.SendFailed, entry.EventType);
        Assert.NotNull(entry.Details);
        Assert.DoesNotContain("Zenvia", entry.Details, StringComparison.Ordinal);
        Assert.DoesNotContain("401", entry.Details, StringComparison.Ordinal);

        // Y no viaja por el repositorio: iria en la transaccion que se descarta.
        Assert.Empty(harness.Repository.HistoryEntries);
    }

    // Un error de dominio ya se explica solo. Relanzarlo tal cual es lo que evita esconder
    // "el cliente no tiene telefono" detras de un generico que no dice que hacer.
    [Fact]
    public async Task ADomainFailureKeepsItsOwnCode()
    {
        var harness = NewHandler(
            whatsAppFailure: new QuotationsDomainException(
                "quotation.whatsapp.recipient_missing", "The client has no phone number."));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.whatsapp.recipient_missing", error.Code);
    }

    // `qcode-pdf` caído es un 502 con el código del PDF (UpstreamServiceException); envolverlo en `quotation.send.failed` lo
    // volvía un 422 genérico que no decía qué servicio falló. La falla sí queda anotada, con la etapa del PDF.
    [Fact]
    public async Task APdfServiceFailureKeepsItsCodeAndIsRecorded()
    {
        var harness = NewHandler(
            pdfFailure: new UpstreamServiceException("quotation.pdf.render_failed", "qcode-pdf responded 503."));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.pdf.render_failed", error.Code);
        Assert.Equal("qcode-pdf responded 503.", error.Message);
        var entry = harness.FailureLog.HistoryEntry;
        Assert.NotNull(entry);
        Assert.Equal(QuotationHistoryEventType.SendFailed, entry.EventType);
        Assert.Null(harness.Sender.Sent);
    }

    // El caso que abrio esto: un timeout salia como 500 server.unexpected y la pantalla no tenia
    // nada que mostrar. Ahora sale con codigo propio, nombrando el paso, y con la original
    // adentro para que el log de la aplicacion la guarde entera.
    [Fact]
    public async Task AnUnexpectedFailureBecomesAClearErrorThatNamesTheStage()
    {
        var harness = NewHandler(
            whatsAppFailure: new TaskCanceledException("A task was canceled."));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.send.failed", error.Code);
        Assert.Contains("WhatsApp", error.Message, StringComparison.Ordinal);
        // La original no se pierde: viaja como interna, que es de donde la levanta el log.
        Assert.IsType<TaskCanceledException>(error.InnerException);
    }

    // El envio fallido no marca la cotizacion como enviada: es la invariante que ya existia, y
    // registrar la falla no puede haberla aflojado.
    [Fact]
    public async Task AFailedSendLeavesTheQuotationAsADraft()
    {
        var harness = NewHandler(
            whatsAppFailure: new TaskCanceledException("A task was canceled."));

        await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal(QuotationStatus.Draft, harness.Repository.Quotation.Status);
        Assert.Empty(harness.Audit.Actions);
    }

    // Una cotizacion sin vigencia no es un envio que fallo, es uno que nunca empezo: anotarlo
    // llenaria el registro de ruido que no se arregla mirando una traza.
    [Fact]
    public async Task AQuotationThatCannotBeSentIsNotRecordedAsAFailure()
    {
        var harness = NewHandler(withValidUntil: false);

        await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Null(harness.FailureLog.HistoryEntry);
    }

    // Spec 2026-12-11 CA1: otro «Enviar» de la misma cotización ya está en curso. Es un envío que nunca empezó: nada sale, no se genera
    // el PDF y la línea de tiempo no anota una falla.
    [Fact]
    public async Task ASendAlreadyInProgressIs409AndSendsNothing()
    {
        var harness = NewHandler();
        harness.Leases.Hold(SendLeaseDocument.Quotation, CurrentQuotationId);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.send.in_progress", error.Code);
        Assert.Null(harness.Sender.Sent);
        Assert.Equal(0, harness.Renderer.Calls);
        Assert.Null(harness.FailureLog.HistoryEntry);
        Assert.Equal(QuotationStatus.Draft, harness.Repository.Quotation.Status);
    }

    // CA3: un envío que termina, bien o mal, deja el lease libre para el siguiente.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFinishedSendReleasesTheLease(bool fails)
    {
        var harness = NewHandler(whatsAppFailure: fails ? new TaskCanceledException("A task was canceled.") : null);

        if (fails)
        {
            await Assert.ThrowsAsync<QuotationsDomainException>(() =>
                harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));
        }
        else
        {
            await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);
        }

        Assert.False(harness.Leases.IsHeld(SendLeaseDocument.Quotation, CurrentQuotationId));
    }

    // Soltar el lease también puede fallar (la base caída). Esa falla no puede reemplazar lo que el envío ya decidió: con el guardado
    // fallido sigue saliendo `unrecorded` (no un 500, que haría reenviar), y con todo bien sigue saliendo el éxito. El lease vence solo.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureToReleaseTheLeaseDoesNotReplaceTheOutcome(bool saveFails)
    {
        var harness = NewHandler(
            saveFailure: saveFails ? new InvalidOperationException("The database is down.") : null,
            releaseFailure: new InvalidOperationException("The database is down."));

        if (saveFails)
        {
            var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
                harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));
            Assert.Equal("quotation.send.unrecorded", error.Code);
        }
        else
        {
            var sent = await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);
            Assert.Equal("Sent", sent.Status);
        }

        Assert.NotNull(harness.Sender.Sent);
    }

    // Spec 2026-12-11 CA4: el mensaje ya salió y guardar falla (el 412 de concurrencia o la base caída). Decir «no se pudo enviar» haría
    // que la persona reenviara y el cliente recibiera dos: el código nuevo dice que salió y no quedó registrado, y la excepción original
    // viaja adentro.
    [Theory]
    [InlineData("concurrency")]
    [InlineData("database")]
    public async Task AFailureToSaveAfterTheMessageLeftIsUnrecorded(string failure)
    {
        Exception saveFailure = failure == "concurrency"
            ? new RequestConcurrencyException("quotation.concurrency", "The quotation changed.")
            : new InvalidOperationException("The database is down.");
        var harness = NewHandler(saveFailure: saveFailure);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.send.unrecorded", error.Code);
        Assert.Same(saveFailure, error.InnerException);
        Assert.NotNull(harness.Sender.Sent);
        // La anotación de la línea de tiempo dice lo que importa: el mensaje salió.
        var entry = harness.FailureLog.HistoryEntry;
        Assert.NotNull(entry);
        Assert.Equal(QuotationHistoryEventType.SendFailed, entry.EventType);
        Assert.Contains("el mensaje salió", entry.Details, StringComparison.Ordinal);
    }

    // CA5: lo que falla antes de que el mensaje salga se sigue respondiendo como siempre, aunque guardar también fallaría. El spec pide
    // que sea el PDF el que lanza; el proveedor de WhatsApp cubre el último paso antes de salir.
    [Theory]
    [InlineData("pdf")]
    [InlineData("provider")]
    public async Task AFailureBeforeTheMessageLeftIsStillSendFailed(string failingStep)
    {
        var failure = new InvalidOperationException("qcode-pdf is down.");
        var harness = NewHandler(
            whatsAppFailure: failingStep == "provider" ? new TaskCanceledException("A task was canceled.") : null,
            pdfFailure: failingStep == "pdf" ? failure : null,
            saveFailure: new InvalidOperationException("The database is down."));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.send.failed", error.Code);
        Assert.IsType(failingStep == "pdf" ? typeof(InvalidOperationException) : typeof(TaskCanceledException), error.InnerException);
        Assert.Null(harness.Sender.Sent);
        Assert.False(harness.Leases.IsHeld(SendLeaseDocument.Quotation, CurrentQuotationId));
    }

    // CA6: el proveedor aceptó el mensaje y justo después el request se cancela. Guardar no puede quedar cortado: la cotización pasa a
    // Sent con su historial, su auditoría y su evento.
    [Fact]
    public async Task TheSaveAfterTheMessageLeftIgnoresTheRequestCancellation()
    {
        using var request = new CancellationTokenSource();
        var harness = NewHandler(requestCancelledWhenTheMessageLeaves: request);

        var sent = await harness.Handler.HandleAsync(NewCommand(), request.Token);

        Assert.Equal("Sent", sent.Status);
        Assert.Equal(QuotationStatus.Sent, harness.Repository.Quotation.Status);
        Assert.Equal(QuotationHistoryEventType.Sent, Assert.Single(harness.Repository.HistoryEntries).EventType);
        Assert.Equal("quotation.quotation.sent", Assert.Single(harness.Audit.Actions));
        Assert.Equal("sent", Assert.Single(harness.Lifecycle.Published).Event);
        Assert.Equal(1, harness.UnitOfWork.Saves);
    }

    // CA6: con el request cancelado, el lease se suelta igual (el token del request ya no sirve para escribir) en vez de quedar tomado cinco minutos.
    [Fact]
    public async Task TheLeaseIsReleasedEvenIfTheRequestIsCancelledAfterTheMessageLeft()
    {
        using var request = new CancellationTokenSource();
        var harness = NewHandler(requestCancelledWhenTheMessageLeaves: request);

        await harness.Handler.HandleAsync(NewCommand(), request.Token);

        Assert.False(harness.Leases.IsHeld(SendLeaseDocument.Quotation, CurrentQuotationId));
    }

    [Fact]
    public async Task TheRememberedChannelIsSavedEvenIfTheRequestIsCancelledAfterTheMessageLeft()
    {
        using var request = new CancellationTokenSource();
        var first = WhatsAppChannels.Any();
        var second = WhatsAppChannels.Meta();
        var choices = new InMemoryWhatsAppChannelChoiceStore();
        var harness = NewHandler(
            channels: [first, second], choices: choices, requestCancelledWhenTheMessageLeaves: request);

        await harness.Handler.HandleAsync(NewCommand(connectionId: second.ConnectionId), request.Token);

        Assert.Equal(second.ConnectionId, choices.Saved);
        Assert.Equal(QuotationStatus.Sent, harness.Repository.Quotation.Status);
    }

    // Plan 2026-10-21 (Zenvia por tenant): sale por la conexión del tenant, no por una cuenta global.
    [Fact]
    public async Task SendsThroughTheOnlyAvailableChannel()
    {
        var channel = WhatsAppChannels.Any();
        var harness = NewHandler(channels: [channel]);

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(channel.ConnectionId, harness.Sender.Channel?.ConnectionId);
        Assert.Equal(QuotationStatus.Sent, harness.Repository.Quotation.Status);
    }

    // R2: sin canal no hay envío. Es uno que nunca empezó: ni PDF, ni registro de falla, ni cambio de estado.
    [Fact]
    public async Task NoChannelIsRejectedBeforeAnyExternalEffect()
    {
        var harness = NewHandler(channels: []);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.whatsapp.no_channel", error.Code);
        Assert.Equal(0, harness.Renderer.Calls);
        Assert.Null(harness.FailureLog.HistoryEntry);
        Assert.Equal(QuotationStatus.Draft, harness.Repository.Quotation.Status);
    }

    // R1: con varias, elegir es del plan 3; mientras tanto no se adivina.
    [Fact]
    public async Task SeveralChannelsRequireAChoice()
    {
        var harness = NewHandler(channels: [WhatsAppChannels.Any(), WhatsAppChannels.Any()]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.whatsapp.channel_required", error.Code);
        Assert.Equal(0, harness.Renderer.Calls);
        Assert.Null(harness.FailureLog.HistoryEntry);
        Assert.Equal(QuotationStatus.Draft, harness.Repository.Quotation.Status);
    }

    // Spec 2026-10-21 D17: Meta lee el PDF privado desde Mensajería, así que no hay copia pública que publicar.
    [Fact]
    public async Task AMetaChannelSkipsThePublicCopyAndCarriesTheStorageKey()
    {
        var harness = NewHandler(channels: [WhatsAppChannels.Meta()]);

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Null(harness.Storage.PublishedKey);
        Assert.IsType<MetaWhatsAppChannel>(harness.Sender.Channel);
        Assert.NotNull(harness.Sender.Sent);
        Assert.Null(harness.Sender.Sent.DocumentUrl);
        Assert.Equal(harness.Repository.Pdf!.StorageKey, harness.Sender.Sent.DocumentStorageKey);
        Assert.Equal(AdvisorId.Value, harness.Sender.Sent.SentByMemberId);
        Assert.Equal(ClientId, harness.Sender.Sent.CustomerId);
        // El adaptador de Meta lanza sin tenant y la prueba de integración reemplaza el sender: sólo aquí se ve.
        Assert.Equal(TenantId, harness.Sender.Sent.TenantId);
    }

    [Fact]
    public async Task AZenviaChannelStillPublishesTheCopy()
    {
        var harness = NewHandler(channels: [WhatsAppChannels.Any()]);

        await harness.Handler.HandleAsync(NewCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(harness.Repository.Pdf!.StorageKey, harness.Storage.PublishedKey);
        Assert.Equal(RecordingPdfStorage.PublicUrl, harness.Sender.Sent!.DocumentUrl);
        Assert.Equal(harness.Repository.Pdf.StorageKey, harness.Sender.Sent.DocumentStorageKey);
    }

    // Los datos de facturación no son un cliente: el mensaje no se asocia a ninguna ficha.
    [Fact]
    public async Task ABillingRecipientCarriesNoCustomerId()
    {
        var harness = NewHandler(billing: BillingParty, channels: [WhatsAppChannels.Meta()]);

        await harness.Handler.HandleAsync(NewCommand("Billing"), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Null(harness.Sender.Sent.CustomerId);
        Assert.Equal(AdvisorId.Value, harness.Sender.Sent.SentByMemberId);
    }

    // Una elección rechazada es un envío que nunca empezó: ni PDF, ni registro de falla, ni cambio de estado.
    [Theory]
    [InlineData("channel_already_set")]
    [InlineData("channel_unavailable")]
    public async Task ARejectedChoiceTouchesNothing(string code)
    {
        var saved = WhatsAppChannels.Any();
        var other = WhatsAppChannels.Meta();
        var harness = code == "channel_already_set"
            ? NewHandler(channels: [saved, other], choices: new InMemoryWhatsAppChannelChoiceStore(saved.ConnectionId))
            : NewHandler(channels: [saved]);
        var requested = code == "channel_already_set" ? other.ConnectionId : Guid.CreateVersion7();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand(connectionId: requested), TestContext.Current.CancellationToken));

        Assert.Equal($"quotation.whatsapp.{code}", error.Code);
        Assert.Equal(0, harness.Renderer.Calls);
        Assert.Null(harness.FailureLog.HistoryEntry);
        Assert.Equal(QuotationStatus.Draft, harness.Repository.Quotation.Status);
    }

    private static SendQuotationCommand NewCommand(
        string? recipient = null, Guid? connectionId = null, Guid? contactId = null, Guid? threadConnectionId = null) =>
        new(TenantId, CurrentQuotationId, recipient, connectionId, contactId, threadConnectionId);

    private static readonly Guid ContactId = Guid.CreateVersion7();

    private static readonly QuotationClientContact Contact = new(ContactId, "Laura Gómez", "3115550101");

    // Spec 2026-11-10 §4.6: a un contacto de la empresa del documento, con su teléfono y a su nombre.
    [Fact]
    public async Task ContactSendsToTheContactsPhoneAndName()
    {
        var harness = NewHandler(contacts: [Contact]);

        await harness.Handler.HandleAsync(NewCommand("Contact", contactId: ContactId), TestContext.Current.CancellationToken);

        Assert.NotNull(harness.Sender.Sent);
        Assert.Equal(
            ("3115550101", "Laura Gómez", (Guid?)ContactId),
            (harness.Sender.Sent.ToPhone, harness.Sender.Sent.FullName, harness.Sender.Sent.CustomerId));
    }

    // El id de un contacto de otra empresa, de otro tenant o fusionado, o el del propio cliente, es lo que el puerto no
    // devuelve: nada sale y nada queda (ni historial, ni falla, ni elección del canal).
    [Theory]
    [InlineData("anotherCompanyOrTenantOrMerged")]
    [InlineData("theDocumentsOwnClient")]
    [InlineData("noContactId")]
    public async Task AContactThatIsNotOfTheClientIsRejectedAndNothingIsWritten(string scenario)
    {
        var first = WhatsAppChannels.Any();
        var second = WhatsAppChannels.Meta();
        var choices = new InMemoryWhatsAppChannelChoiceStore();
        var harness = NewHandler(contacts: [Contact], channels: [first, second], choices: choices);
        Guid? contactId = scenario switch
        {
            "theDocumentsOwnClient" => ClientId,
            "noContactId" => null,
            _ => Guid.CreateVersion7(),
        };

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => harness.Handler.HandleAsync(
            NewCommand("Contact", connectionId: second.ConnectionId, contactId: contactId), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.contact_not_of_client", error.Code);
        Assert.Null(harness.Sender.Sent);
        Assert.Empty(harness.Repository.HistoryEntries);
        Assert.Null(harness.FailureLog.HistoryEntry);
        Assert.Empty(harness.Audit.Actions);
        Assert.Null(choices.Saved);
        Assert.Equal(0, choices.Remembered);
        Assert.Equal(0, harness.Renderer.Calls);
        Assert.Equal(QuotationStatus.Draft, harness.Repository.Quotation.Status);
    }

    [Fact]
    public async Task ContactWithoutPhoneReachesTheSenderWithoutOneAndTheRouterAnswersRecipientMissing()
    {
        var noPhone = Contact with { Phone = null };
        var harness = NewHandler(contacts: [noPhone]);

        await harness.Handler.HandleAsync(NewCommand("Contact", contactId: ContactId), TestContext.Current.CancellationToken);
        Assert.Null(harness.Sender.Sent!.ToPhone);

        // La falta de teléfono la responde WhatsAppSenderRouter (WhatsAppSenderRouterTests), con el código de siempre.
        var failing = NewHandler(contacts: [noPhone], whatsAppFailure: new QuotationsDomainException(
            "quotation.whatsapp.recipient_missing", "The client has no phone number."));
        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            failing.Handler.HandleAsync(NewCommand("Contact", contactId: ContactId), TestContext.Current.CancellationToken));
        Assert.Equal("quotation.whatsapp.recipient_missing", error.Code);
        Assert.Equal(QuotationStatus.Draft, failing.Repository.Quotation.Status);
    }

    [Fact]
    public async Task EligibilityIsStillCheckedOnTheClient()
    {
        var harness = NewHandler(
            contacts: [Contact],
            customerOverride: new QuotationCustomerRef(
                ClientId, TenantId, "CUC-001", IsActive: false, "Ferretería El Tornillo",
                "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            harness.Handler.HandleAsync(NewCommand("Contact", contactId: ContactId), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.client_inactive", error.Code);
        Assert.Null(harness.Sender.Sent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Customer")]
    [InlineData("Billing")]
    public async Task ContactIdAndThreadAreIgnoredWithoutTheContactRecipient(string? recipient)
    {
        var thread = WhatsAppChannels.Meta();
        var harness = NewHandler(billing: BillingParty, contacts: [Contact], channels: [WhatsAppChannels.Any(), thread]);

        // Con dos canales y ninguno elegido, un hilo ignorado deja el `channel_required` de siempre.
        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => harness.Handler.HandleAsync(
            NewCommand(recipient, contactId: ContactId, threadConnectionId: thread.ConnectionId), TestContext.Current.CancellationToken));
        Assert.Equal("quotation.whatsapp.channel_required", error.Code);

        var single = NewHandler(billing: BillingParty, contacts: [Contact]);
        await single.Handler.HandleAsync(NewCommand(recipient, contactId: ContactId), TestContext.Current.CancellationToken);
        Assert.NotEqual(ContactId, single.Sender.Sent!.CustomerId);
        Assert.NotEqual("Laura Gómez", single.Sender.Sent.FullName);
        Assert.Equal(0, single.CustomerLookup.FindContactCalls);
    }

    [Fact]
    public async Task TheThreadConnectionDoesNotTouchTheSavedChoice()
    {
        var saved = WhatsAppChannels.Any();
        var thread = WhatsAppChannels.Meta();
        var choices = new InMemoryWhatsAppChannelChoiceStore(saved.ConnectionId);
        var harness = NewHandler(contacts: [Contact], channels: [saved, thread], choices: choices);

        await harness.Handler.HandleAsync(
            NewCommand("Contact", contactId: ContactId, threadConnectionId: thread.ConnectionId), TestContext.Current.CancellationToken);

        Assert.Equal(thread.ConnectionId, harness.Sender.Channel?.ConnectionId);
        Assert.Equal(saved.ConnectionId, choices.Saved);
        Assert.Equal(0, choices.Remembered);
        Assert.DoesNotContain(ChooseWhatsAppChannelHandler.AuditAction, harness.Audit.Actions);
    }

    [Fact]
    public async Task AThreadConnectionThatCannotSendFallsBackToChannelRequired()
    {
        var harness = NewHandler(contacts: [Contact], channels: [WhatsAppChannels.Any(), WhatsAppChannels.Meta()]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => harness.Handler.HandleAsync(
            NewCommand("Contact", contactId: ContactId, threadConnectionId: Guid.CreateVersion7()), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.whatsapp.channel_required", error.Code);
        Assert.Null(harness.Sender.Sent);
    }

    [Theory]
    [InlineData(false, "Enviada a Laura Gómez con su PDF.")]
    [InlineData(true, "Reenviada a Laura Gómez con su PDF.")]
    public async Task TheHistoryNamesTheContact(bool alreadySent, string expected)
    {
        var harness = NewHandler(contacts: [Contact], alreadySent: alreadySent);

        await harness.Handler.HandleAsync(NewCommand("Contact", contactId: ContactId), TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(harness.Repository.HistoryEntries).Details);
    }

    private static readonly QuotationPartyDetails BillingParty = new()
    {
        Name = "Danilo Amaris Ojeda",
        IdentificationNumber = "1020304050",
        IdentificationType = PartyIdentificationType.Nit,
        Phone = "3013574996",
        Email = "daniloamaris@ejemplo.co",
        Address = "calle 90#45",
    };

    private static Guid CurrentQuotationId;

    /// <summary>
    /// Lo que arma <see cref="NewHandler"/>. Un registro y no una tupla: son seis piezas y con
    /// posiciones cada prueba abria con una fila de guiones bajos que habia que contar.
    /// </summary>
    private sealed record Harness(
        SendQuotationHandler Handler,
        RecordingWhatsAppSender Sender,
        RecordingPdfStorage Storage,
        StubQuotationRepository Repository,
        RecordingQuotationAuditPublisher Audit,
        RecordingQuotationSendFailureLog FailureLog,
        RecordingQuotationLifecycleEventPublisher Lifecycle,
        CountingPdfRenderer Renderer,
        StubQuotationCustomerLookup CustomerLookup,
        InMemoryDocumentSendLeases Leases,
        TokenAwareQuotationsUnitOfWork UnitOfWork);

    private static Harness NewHandler(
        bool withValidUntil = true,
        bool alreadySent = false,
        Exception? whatsAppFailure = null,
        QuotationPartyDetails? billing = null,
        WhatsAppChannel[]? channels = null,
        StubTenantDirectory? tenantDirectory = null,
        InMemoryWhatsAppChannelChoiceStore? choices = null,
        IEnumerable<QuotationClientContact>? contacts = null,
        QuotationCustomerRef? customerOverride = null,
        Exception? saveFailure = null,
        CancellationTokenSource? requestCancelledWhenTheMessageLeaves = null,
        Exception? releaseFailure = null,
        Exception? pdfFailure = null)
    {
        var tenant = tenantDirectory ?? new StubTenantDirectory();
        var quotation = Quotation.Create(
            QuotationId.New(),
            TenantId,
            "QUO-2026-0001",
            ClientId,
            AdvisorId,
            withValidUntil ? ValidUntil : null,
            paymentMethod: "Transferencia bancaria",
            notes: null,
            billing is null
                ? QuotationParties.Empty
                : new QuotationParties(billing, null),
            // Enviar exige empresa facturadora (spec impuestos por tipo §7.7).
            OrderBuilders.BillingAccount,
            defaultCurrency: "COP",
            customerVatSurplus: false,
            customerWithholdings: [],
            MunicipalContext.None,
            AdvisorId,
            Now);
        quotation.AddItem(
            QuotationItemId.New(), ProductId, ProductId, quantity: 1m, unitPrice: 1_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        if (alreadySent)
        {
            // Un envío anterior, no el que la prueba ejerce: por eso no pasa por el handler y
            // no deja rastro en los dobles que la aserción mira.
            quotation.Send(AdvisorId, Now.AddHours(-2), QuotationProductSnapshot.None);
        }

        CurrentQuotationId = quotation.Id.Value;
        var sender = new RecordingWhatsAppSender();
        var storage = new RecordingPdfStorage(PresignedUrl);
        var repository = new StubQuotationRepository(quotation);
        var audit = new RecordingQuotationAuditPublisher();
        var customer = customerOverride ?? new QuotationCustomerRef(
            ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
            "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false);
        var customerLookup = new StubQuotationCustomerLookup(customer);
        customerLookup.Contacts.AddRange(contacts ?? []);

        var failureLog = new RecordingQuotationSendFailureLog();
        var lifecycle = new RecordingQuotationLifecycleEventPublisher();
        var renderer = new CountingPdfRenderer(pdfFailure);
        var leases = new InMemoryDocumentSendLeases(releaseFailure);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork(saveFailure);

        var handler = new SendQuotationHandler(
            repository,
            unitOfWork,
            audit,
            lifecycle,
            new QuotationPdfProvider(
                repository,
                new StubQuotationResponseComposer(),
                renderer,
                storage,
                new FixedTenantClock(Now),
                new StubQuotationLogoLookup(),
                tenant,
                new StubPdfContentStore(),
                new RichTextHtmlReader()),
            storage,
            customerLookup,
            new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>
            {
                [ProductId] = new(ProductId, ProductId, "Tornillo 1/4", "TOR-001", ImageUrl: null, Scales: []),
            }),
            whatsAppFailure is not null
                ? new FailingWhatsAppSender(whatsAppFailure)
                : requestCancelledWhenTheMessageLeaves is not null
                    ? new CancelWhenAcceptedWhatsAppSender(sender, requestCancelledWhenTheMessageLeaves)
                    : sender,
            new StubWhatsAppChannelDirectory(channels ?? [WhatsAppChannels.Any()]),
            choices ?? new InMemoryWhatsAppChannelChoiceStore(),
            tenant,
            new StubMembershipDirectory(AdvisorId.Value),
            failureLog,
            new StubExecutionContext(SubjectId, TenantId),
            new FixedClock(Now),
            FixedTenantModules.Simulated,
            leases,
            NullLogger<SendQuotationHandler>.Instance);

        return new Harness(handler, sender, storage, repository, audit, failureLog, lifecycle, renderer, customerLookup, leases, unitOfWork);
    }
}
