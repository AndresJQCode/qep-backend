using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// <paramref name="Recipient"/> elige a quien se le manda el WhatsApp: <c>"Customer"</c> (el
/// default, y lo que hacia antes de que la opcion existiera) o <c>"Billing"</c>, el telefono que
/// esta cotizacion guardo como datos propios de facturacion — quien factura no siempre es quien
/// recibe el documento.
///
/// Opcion cerrada y no un telefono suelto: el destinatario lo resuelve el backend contra lo que
/// la cotizacion ya tiene guardado. Aceptar un numero del cliente HTTP seria dejar que la
/// pantalla mande la cotizacion a donde quiera.
/// </summary>
public sealed record SendQuotationCommand(
    Guid TenantId,
    Guid QuotationId,
    string? Recipient = null,
    Guid? ConnectionId = null,
    Guid? ContactId = null,
    Guid? ThreadConnectionId = null) : ICommand<QuotationDto>;

/// <summary>A quien va el mensaje. Texto en el borde, enum adentro: llega por HTTP y un valor
/// que no matchea es un 422 con codigo, no un cast que revienta.</summary>
public enum QuotationRecipient
{
    Customer,
    Billing,
    /// <summary>Un contacto de la empresa de la cotización (spec 2026-11-10 §4.6), elegido con <c>ContactId</c>.</summary>
    Contact
}

public sealed partial class SendQuotationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IQuotationPdfProvider pdfProvider,
    IQuotationPdfStorage pdfStorage,
    IQuotationCustomerLookup customerLookup,
    IQuotationProductLookup productLookup,
    IWhatsAppSender whatsAppSender,
    IWhatsAppChannelDirectory whatsAppChannels,
    IWhatsAppChannelChoiceStore channelChoices,
    ITenantDirectory tenantDirectory,
    IMembershipDirectory membershipDirectory,
    IQuotationSendFailureLog sendFailureLog,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IDocumentSendLeases sendLeases,
    ILogger<SendQuotationHandler> logger)
    : ICommandHandler<SendQuotationCommand, QuotationDto>
{
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "No se pudo soltar el lease del envio de la cotizacion {QuotationId}. El envio ya tiene su resultado; " +
                  "el lease vence solo.")]
    private static partial void LogReleaseFailed(ILogger logger, Guid quotationId, Exception exception);

    /// <summary>
    /// Cuánto dura el lease del envío (spec 2026-12-11 §2). Tiene que ser mayor que el peor envío completo: <c>qcode-pdf</c> (cliente
    /// HTTP de 30 s, <c>AddPdfRenderer</c>) + la copia pública en R2 + el proveedor de WhatsApp (<c>new HttpClient()</c>, 100 s por
    /// defecto) + el guardado. Con cinco minutos queda holgado; un envío que muere a mitad de camino deja el lease y vence solo.
    /// </summary>
    internal static readonly TimeSpan SendLeaseDuration = TimeSpan.FromMinutes(5);

    public async Task<QuotationDto> HandleAsync(
        SendQuotationCommand command,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, QuotationsPermissions.QuotationManage);

        var quotation = await repository.FindAsync(
            command.TenantId, new QuotationId(command.QuotationId), cancellationToken)
            ?? throw QuotationNotFound.For(command.QuotationId);
        await ProjectModuleGuard.EnsureAsync(
            tenantModules, command.TenantId, quotation.Kind, cancellationToken);
        ProjectQuotationGuard.EnsureNotProject(quotation);

        // Antes de cualquier efecto externo: firmar la URL del PDF y entregarle el mensaje a
        // WhatsApp no se deshacen, y una cotización que no puede pasar a Sent no puede haberle
        // llegado al cliente. `Send` vuelve a comprobarlo al final — este llamado es para el
        // orden, no para reemplazar la invariante del agregado.
        //
        // Queda **fuera** del try de más abajo a propósito: una cotización anulada o vencida no es
        // un envío que falló, es un envío que nunca empezó, y anotarlo en el registro de fallas lo
        // llenaría de ruido que no se arregla mirando una traza.
        quotation.EnsureSendable();
        // Con OnCustomerSave, la fila de facturación sin tipo de persona no sale (spec 2026-10-26). Fuera del try,
        // igual que EnsureSendable: es un envío que nunca empezó.
        await BillingPersonTypeRequirement.EnsureForQuotationAsync(
            tenantDirectory, command.TenantId, quotation, cancellationToken);

        // El contacto, con el mismo criterio y antes que el canal: uno que no es de este cliente es un envío que nunca empezó,
        // y fuera del try no anota una falla en la línea de tiempo.
        var isContact = ContactRecipient.IsRequested(command.Recipient);
        var contact = isContact
            ? await ContactRecipient.RequireAsync(
                customerLookup, command.TenantId, quotation.ClientId, command.ContactId, WhatsAppDocument.Quotation, cancellationToken)
            : null;

        // Por dónde sale, con el mismo criterio: sin canal, o con varios sin elegir, el envío nunca empezó
        // (plan 2026-10-21), y una elección que no corresponde (otra conexión cuando el tenant ya tiene una, o una que no
        // está) tampoco: fuera del try, que anota las fallas. Antes del PDF, que cuesta una llamada a `qcode-pdf`.
        var resolved = WhatsAppChannelSelection.Resolve(
            await whatsAppChannels.ListAvailableAsync(command.TenantId, WhatsAppDocument.Quotation, cancellationToken),
            await channelChoices.FindAsync(command.TenantId, cancellationToken),
            command.ConnectionId,
            WhatsAppDocument.Quotation,
            ContactRecipient.ThreadFor(isContact, command.ThreadConnectionId));
        var channel = resolved.Channel;

        // Se lee antes de mutar: `Send` deja la cotización en Sent venga de donde venga, así que
        // después de llamarlo ya no hay forma de saber si esto fue el primer envío o un reenvío.
        var isResend = quotation.Status == QuotationStatus.Sent;

        // Spec 2026-12-11: un mensaje que ya salió no se deshace, y un doble clic mandaba dos. Sólo un envío por cotización a la vez, y
        // el lease se toma antes de cualquier efecto externo. Fuera del try, como lo demás que significa «este envío nunca empezó»: no
        // anota una falla en la línea de tiempo. No toca el agregado: no sube su versión.
        //
        // `CancellationToken.None`: es una sola sentencia corta, y si el request se cancela con el INSERT ya confirmado, el lease
        // quedaría tomado cinco minutos sin que ningún `finally` lo suelte (el `try` empieza después). Cancelado el request, el envío
        // falla en su primer paso con el lease tomado y lo suelta en el `finally`.
        var leaseUntil = await sendLeases.TryAcquireAsync(
            command.TenantId, SendLeaseDocument.Quotation, command.QuotationId, SendLeaseDuration, CancellationToken.None)
            ?? throw new ResourceConflictException(
                "quotation.send.in_progress", "Another send of this quotation is already in progress.");

        // El paso en curso. Se va moviendo para que la falla diga **dónde** se cayó, que es lo
        // único que separa "hay que revisar el teléfono del cliente" de "está caído Zenvia".
        var stage = QuotationSendStage.Advisor;
        MemberId? sentBy = null;
        // El proveedor ya aceptó el mensaje: desde ahí nada se puede deshacer, y lo que falle ya no es «no se pudo enviar».
        var delivered = false;

        try
        {
            // Se resuelve primero, antes de generar nada: si quien envía no es miembro del
            // tenant, es mejor saberlo antes de pagar una llamada a `qcode-pdf` — y además deja
            // el dato disponible para anotar quién intentó, si algo falla más adelante.
            sentBy = await QuotationAdvisorResolver.ResolveAsync(
                membershipDirectory, executionContext, command.TenantId, cancellationToken);

            // El documento se genera acá, no lo sube el navegador: así el PDF que recibe el
            // cliente no depende de qué pantalla lo pidió ni de qué versión del frontend estaba
            // abierta. Sólo cuesta una llamada a `qcode-pdf` si la cotización cambió.
            stage = QuotationSendStage.Pdf;
            // El catálogo de hoy para las líneas que el envío va a congelar (owner, 2026-09-26). Se
            // lee acá y no al marcarla enviada: es lo mismo que el composer va a imprimir en el PDF,
            // y una falla del catálogo tiene que cortar antes de que el mensaje salga. Cuenta como
            // paso del documento porque es su contenido.
            var products = await QuotationItemProductLabel.ResolveMissingAsync(
                productLookup, command.TenantId, quotation, cancellationToken);
            var pdf = await pdfProvider.EnsureCurrentAsync(quotation, cancellationToken);

            // Meta **no puede** bajar el PDF desde una URL prefirmada de R2: le falla y descarta
            // el mensaje entero, minutos después de que Zenvia ya respondió 200. Por eso se
            // publica una copia con clave aleatoria, que además evita que Meta sirva de su caché
            // el documento viejo en un reenvío. La copia la limpia el lifecycle del bucket.
            //
            // Sólo Zenvia la necesita: Meta lee el PDF privado desde Mensajería por su clave
            // (spec 2026-10-21 D17), sin copia pública.
            string? documentUrl = null;
            if (channel is ZenviaWhatsAppChannel)
            {
                stage = QuotationSendStage.Publish;
                documentUrl = await pdfStorage.PublishAsync(pdf.StorageKey, cancellationToken);
            }

            stage = QuotationSendStage.Recipient;
            var customer = await customerLookup.FindAsync(
                command.TenantId, quotation.ClientId, cancellationToken);
            QuotationCustomerEligibility.Ensure(customer, command.TenantId, quotation.ClientId);

            // El WhatsApp se manda antes de tocar el agregado y a propósito: si Zenvia falla, la
            // cotización tiene que seguir en borrador — "Enviar" significa que de verdad llegó, no
            // que quedó marcada como enviada sin que nadie la haya recibido. Así la persona
            // simplemente reintenta el mismo botón en vez de quedar en un estado a medio camino
            // que ningún otro flujo sabe destrabar.
            // A quien se le manda. Se resuelve despues de validar al cliente porque el default
            // --y el respaldo de nombre-- sigue saliendo de ahi.
            var (recipient, toPhone, fullName, recipientCustomerId, contactName) =
                ResolveRecipient(command.Recipient, quotation, customer!, contact);

            // El mismo ajuste regional con el que se armó el PDF: mensaje y documento no pueden
            // mostrar el monto con separadores distintos (spec 2026-10-23, D-R4).
            var regional = await tenantDirectory.GetRegionalSettingsAsync(
                new TenantId(command.TenantId), cancellationToken);

            stage = QuotationSendStage.WhatsApp;
            await whatsAppSender.SendQuotationAsync(
                channel,
                new WhatsAppQuotationMessage(
                    ToPhone: toPhone,
                    FullName: fullName,
                    OrderNumber: quotation.QuotationNumber,
                    Total: quotation.Total,
                    Currency: quotation.Currency,
                    ValidUntil: quotation.ValidUntil!.Value,
                    DocumentUrl: documentUrl,
                    NumberFormat: regional?.NumberFormat,
                    DocumentStorageKey: pdf.StorageKey,
                    Language: regional?.Language,
                    SentByMemberId: sentBy.Value.Value,
                    // Los datos de facturación no son un cliente: el mensaje no se asocia a ninguna ficha. El del contacto
                    // sí: cae en la conversación de esa persona.
                    CustomerId: recipientCustomerId,
                    TenantId: command.TenantId),
                cancellationToken);
            delivered = true;

            // Todo lo que sigue registra un mensaje que ya salió, así que corre con `CancellationToken.None`: si el request se cancela
            // justo ahora (el navegador cerró, venció un timeout) un guardado cortado dejaría la cotización en borrador con el cliente
            // ya notificado. Es la regla de `RecordFailureAsync`, y el token del request sólo vale hasta aquí (spec 2026-12-11 CA6).
            stage = QuotationSendStage.Persistence;
            var now = clock.UtcNow;
            quotation.Send(sentBy.Value, now, products);

            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(),
                quotation.Id,
                isResend ? QuotationHistoryEventType.Resent : QuotationHistoryEventType.Sent,
                sentBy,
                isResend ? QuotationChangeSummary.Resent(contactName) : QuotationChangeSummary.Sent(contactName),
                now));
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                isResend ? "quotation.quotation.resent" : "quotation.quotation.sent",
                quotation.Id.ToString(),
                "success",
                now);
            // Spec 2026-10-13 §4.5: en el mismo SaveChanges que el Sent. También en un reenvío (H5): Pipeline es idempotente.
            lifecycleEvents.PublishSent(quotation, now);

            if (resolved.Remember)
            {
                // La elección viaja con el `Sent` (spec D9): un envío que no llegó a guardarse no la deja. Sin
                // transacción, el INSERT ... ON CONFLICT quedaría confirmado aparte de la cotización.
                await using var transaction = await unitOfWork.BeginTransactionAsync(CancellationToken.None);
                var remembered = await channelChoices.RememberAsync(
                    command.TenantId, channel.ConnectionId, resolved.PreviousChoice, sentBy.Value.Value, now,
                    CancellationToken.None);
                if (remembered)
                {
                    auditPublisher.Publish(
                        command.TenantId,
                        executionContext.SubjectId,
                        ChooseWhatsAppChannelHandler.AuditAction,
                        channel.ConnectionId.ToString(),
                        "success",
                        now);
                }

                await unitOfWork.SaveChangesAsync(CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
            }
            else
            {
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
            }

            return quotation.ToDto();
        }
        catch (Exception exception)
        {
            await RecordFailureAsync(quotation, stage, sentBy);

            // Un error de dominio ya se explica solo: tiene código propio y un mensaje escrito
            // para el caso. Se relanza tal cual, para no esconder
            // `quotation.whatsapp.recipient_missing` detrás de un genérico.
            // Un servicio externo que falló (`qcode-pdf` caído: 502 `quotation.pdf.render_failed`) tampoco se envuelve: perdería su
            // status y su código (el frontend hoy lo trata con el mensaje genérico de servidor; el código se conserva por contrato).
            if (exception is QuotationsDomainException or UpstreamServiceException)
            {
                throw;
            }

            // Spec 2026-12-11 CA4: el mensaje ya le llegó al cliente y lo que falló fue guardarlo (la base caída, o el 412 de
            // concurrencia de una cotización que alguien editó en medio). Decir «no se pudo enviar» haría que la persona reenviara y el
            // cliente recibiera dos; este código dice que salió y no quedó registrado, igual que la línea de tiempo. La original
            // viaja como `InnerException`, con el 412 incluido: no se esconde.
            if (delivered)
            {
                throw new QuotationsDomainException(
                    "quotation.send.unrecorded",
                    "The quotation message was sent, but the send could not be recorded.",
                    exception);
            }

            // Todo lo demás salía como `500 server.unexpected`: la pantalla decía que algo falló
            // y no había forma de saber qué. Ahora sale con código propio y nombrando el paso.
            // La original viaja como `InnerException`, así que el log de fallas de la API la
            // guarda entera --con su traza-- cuando este error llegue al manejador.
            throw new QuotationsDomainException(
                "quotation.send.failed",
                $"The quotation could not be sent ({stage}).",
                exception);
        }
        finally
        {
            // `CancellationToken.None`: si el request se cortó, ese token ya está cancelado y el lease quedaría tomado hasta vencer.
            try
            {
                await sendLeases.ReleaseAsync(
                    command.TenantId, SendLeaseDocument.Quotation, command.QuotationId, leaseUntil, CancellationToken.None);
            }
            // Deliberadamente ancho y sin relanzar, como `QuotationSendFailureLog`: soltar el lease es el último paso de un camino que ya
            // tiene su resultado, y una excepción desde un `finally` lo reemplazaría (un 500 donde iba `unrecorded` o el éxito, y la
            // persona reenvía y el cliente recibe dos). No se traga: queda en el log. El lease no se pierde, vence solo a los cinco
            // minutos (`SendLeaseDuration`), que es el mecanismo previsto para un envío que muere a mitad de camino.
            catch (Exception exception)
            {
                LogReleaseFailed(logger, command.QuotationId, exception);
            }
        }
    }

    /// <summary>
    /// Anota el intento fallido en la línea de tiempo de la cotización, en español y sin detalle
    /// técnico. Fuera de la transacción del request, que se descarta — ver
    /// <see cref="IQuotationSendFailureLog"/>.
    ///
    /// La excepción entera no se guarda acá: la levanta el log de fallas de la API cuando el
    /// error termina de subir, junto con el método, la ruta y el código. Tener las dos mitades en
    /// un solo lugar era duplicar lo que ese log ya hace para todos los endpoints.
    /// </summary>
    private async Task RecordFailureAsync(
        Quotation quotation,
        QuotationSendStage stage,
        MemberId? attemptedBy)
    {
        var historyEntry = QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.SendFailed,
            attemptedBy,
            QuotationChangeSummary.SendFailed(stage),
            clock.UtcNow);

        // `CancellationToken.None` y no el del request: si la falla **fue** una cancelación —el
        // navegador cortó, se venció el timeout—, ese token ya está cancelado y pasarlo dejaría
        // sin anotación justo el caso más difícil de diagnosticar, que es el que motivó todo esto.
        await sendFailureLog.RecordAsync(historyEntry, CancellationToken.None);
    }
    /// <summary>
    /// El telefono y el nombre a los que va el mensaje.
    ///
    /// Sin eleccion, el cliente: es lo que hacia antes de que la opcion existiera, y lo que
    /// siguen mandando las pantallas que todavia no preguntan. Con <c>Billing</c>, los datos
    /// propios de facturacion de esta cotizacion — y si no los tiene, o los tiene sin telefono,
    /// se rechaza en vez de caer al cliente en silencio: la pantalla ofrecio una opcion que no
    /// existia, y mandarselo a otro sin avisar es peor que no mandarlo.
    /// </summary>
    private static (QuotationRecipient Recipient, string? ToPhone, string FullName, Guid? CustomerId, string? ContactName) ResolveRecipient(
        string? recipient,
        Quotation quotation,
        QuotationCustomerRef customer,
        QuotationClientContact? contact)
    {
        if (string.IsNullOrWhiteSpace(recipient))
        {
            return (QuotationRecipient.Customer, customer.Phone, customer.Name, customer.Id, null);
        }

        // Por nombre y no con Enum.TryParse, que también acepta "2" y lo leería como Contact.
        var name = Enum.GetNames<QuotationRecipient>()
            .FirstOrDefault(value => string.Equals(value, recipient.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name is null || !Enum.TryParse<QuotationRecipient>(name, out var parsed))
        {
            throw new QuotationsDomainException(
                "quotation.quotation.recipient_invalid",
                $"'{recipient}' is not a valid quotation recipient.");
        }

        if (parsed == QuotationRecipient.Customer)
        {
            return (QuotationRecipient.Customer, customer.Phone, customer.Name, customer.Id, null);
        }

        if (parsed == QuotationRecipient.Contact)
        {
            // Ya se resolvió contra el puerto antes del try; sin él es el mismo 422.
            var resolved = contact ?? throw new QuotationsDomainException(
                "quotation.quotation.contact_not_of_client", "The contact does not belong to the client of this document.");
            return (QuotationRecipient.Contact, resolved.Phone, resolved.Name, resolved.Id, resolved.Name);
        }

        var billing = quotation.Billing;
        if (billing is null || string.IsNullOrWhiteSpace(billing.Phone))
        {
            throw new QuotationsDomainException(
                "quotation.quotation.billing_phone_missing",
                "The quotation has no billing phone to send the document to.");
        }

        // El nombre cae al del cliente si la parte no lo tiene: un campo opcional vacio no
        // deberia mandar la plantilla sin a quien saludar.
        return (
            QuotationRecipient.Billing,
            billing.Phone,
            string.IsNullOrWhiteSpace(billing.Name) ? customer.Name : billing.Name,
            null,
            null);
    }

}
