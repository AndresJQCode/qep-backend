using System.Globalization;
using BuildingBlocks.Application;
using BuildingBlocks.Domain.Localization;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <param name="ExpectedVersion">El <c>If-Match</c>: la <c>Version</c> que la pantalla cargó.</param>
public sealed record SendProjectQuotationCommand(Guid TenantId, Guid QuotationId, long ExpectedVersion)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Enviar (o reenviar) la cotización de proyecto al correo del cliente con su enlace de aprobación (spec 2026-12-15 de envío, D-4).
/// El orden importa: lo que va antes del lease es «un envío que nunca empezó» y no deja falla en la línea de tiempo; después, el
/// <b>guardado A</b> deja la cotización enviada y el enlace emitido (con el token del request); el correo sale con el estado ya guardado
/// (si el proceso muere ahí, queda un enlace que abre y quizá sin correo: se reenvía, nunca al revés); aceptado, el <b>guardado B</b>
/// publica <c>sent.v1</c> (sólo con el envío aceptado: uno rechazado no deja un negocio en el embudo); rechazado, el <b>guardado C</b>
/// devuelve la cotización a como estaba y revoca el enlace, y el llamador reintenta. El token sólo existe en memoria entre A y el correo:
/// no va a la base, al outbox, a la auditoría, al historial ni a un log.
/// </summary>
public sealed partial class SendProjectQuotationHandler(
    IQuotationRepository repository,
    IProjectApprovalLinkRepository links,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IQuotationCustomerLookup customerLookup,
    IProjectQuotationEmail email,
    IProjectApprovalUrls approvalUrls,
    ITenantDirectory tenantDirectory,
    IMembershipDirectory membershipDirectory,
    IQuotationSendFailureLog sendFailureLog,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IDocumentSendLeases sendLeases,
    ProjectQuotationComposer composer,
    ILogger<SendProjectQuotationHandler> logger)
    : ICommandHandler<SendProjectQuotationCommand, ProjectQuotationDto>
{
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Could not release the send lease of project quotation {QuotationId}. The send already has its result; the lease expires on its own.")]
    private static partial void LogReleaseFailed(ILogger logger, Guid quotationId, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Undoing the failed send of project quotation {QuotationId} failed with {ExceptionType}; its link was revoked on its own.")]
    private static partial void LogUndoFailed(ILogger logger, Guid quotationId, string exceptionType);

    public async Task<ProjectQuotationDto> HandleAsync(
        SendProjectQuotationCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The quotation changed after it was loaded.");
        }

        // Antes de cualquier efecto: un correo que ya salió no se deshace, y una cotización que no se puede enviar no puede haberle
        // llegado al cliente. Fuera del try y del lease, como todo lo que significa «este envío nunca empezó».
        quotation.EnsureProjectSendable();

        var customer = await customerLookup.FindAsync(command.TenantId, quotation.ClientId, cancellationToken);
        if (customer is null || string.IsNullOrWhiteSpace(customer.Email))
        {
            throw new QuotationsDomainException(
                ProjectErrors.CustomerEmailRequired,
                "El cliente no tiene correo: agrégalo en su ficha para enviarle la cotización.");
        }

        var tenantId = new TenantId(command.TenantId);
        var slug = await tenantDirectory.GetSlugAsync(tenantId, cancellationToken)
            ?? throw new InvalidOperationException("The tenant has no slug.");
        var tenantName = await tenantDirectory.GetDisplayNameAsync(tenantId, cancellationToken) ?? slug;
        var regional = await tenantDirectory.GetRegionalSettingsAsync(tenantId, cancellationToken);
        var validUntil = quotation.ValidUntil!.Value.ToString(
            RegionalDateFormat.Pattern(regional?.DateFormat), CultureInfo.InvariantCulture);
        var language = SupportedLanguages.OrDefault(regional?.Language);

        // Sólo un envío por cotización a la vez, tomado antes de cualquier efecto. `CancellationToken.None`: es una sola sentencia
        // corta y, con el request cancelado después del INSERT, el lease quedaría tomado sin que ningún `finally` lo suelte.
        var leaseUntil = await sendLeases.TryAcquireAsync(
            command.TenantId, SendLeaseDocument.Quotation, command.QuotationId, SendQuotationHandler.SendLeaseDuration, CancellationToken.None)
            ?? throw new ResourceConflictException(
                "quotation.send.in_progress", "Another send of this quotation is already in progress.");

        try
        {
            // Guardado A: la cotización enviada y el enlace emitido, con el token del request.
            var sentBy = await QuotationAdvisorResolver.ResolveAsync(
                membershipDirectory, executionContext, command.TenantId, cancellationToken);
            var token = ProjectApprovalTokens.NewToken();
            var isResend = quotation.Status == QuotationStatus.Sent;
            var now = clock.UtcNow;
            var undo = quotation.SendProject(sentBy, now);
            foreach (var previous in await links.ListUnrevokedAsync(command.TenantId, quotation.Id, cancellationToken))
            {
                previous.Revoke(now);
            }

            var link = ProjectApprovalLink.Issue(
                command.TenantId, quotation.Id, ProjectApprovalTokens.HashOf(token), quotation.Version, now);
            links.Add(link);
            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(),
                quotation.Id,
                isResend ? QuotationHistoryEventType.Resent : QuotationHistoryEventType.Sent,
                sentBy,
                isResend ? QuotationChangeSummary.ProjectResent() : QuotationChangeSummary.ProjectSent(),
                now));
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                isResend ? "quotation.project.resent" : "quotation.project.sent",
                quotation.Id.ToString(),
                "success",
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            // El correo, con `CancellationToken.None`: el estado ya está guardado, y cortar el request ahora no puede dejar «enviada» sin
            // saber si salió el correo. El adaptador nunca lanza: `Sent` o `Failed`.
            var result = await email.SendAsync(
                new ProjectQuotationEmail(
                    customer.Email,
                    tenantName,
                    quotation.QuotationNumber,
                    quotation.ProjectPlan!.Name,
                    validUntil,
                    approvalUrls.Compose(slug, token),
                    language),
                CancellationToken.None);

            // Un timeout del proveedor también llega como rechazo, aunque el correo pudo salir: se prefiere cerrar el enlace y que el
            // líder reenvíe a dejar abierto uno que quizá nadie recibió.
            if (result == ProjectQuotationEmailResult.Failed)
            {
                await UndoAsync(quotation, link, undo, sentBy);
                throw new UpstreamServiceException(
                    ProjectErrors.EmailFailed, "The email provider rejected the quotation email.");
            }

            // Guardado B, con `None` por lo mismo: el correo ya salió. El evento va sólo con el envío aceptado.
            try
            {
                lifecycleEvents.PublishSent(quotation, now);
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                // Lo escrito en este guardado se descarta; la línea de tiempo lo anota por fuera, como `SendQuotationHandler`.
                await sendFailureLog.RecordAsync(
                    SendFailedEntry(quotation, sentBy, QuotationChangeSummary.SendFailed(QuotationSendStage.Persistence), clock.UtcNow),
                    CancellationToken.None);
                throw new QuotationsDomainException(
                    "quotation.send.unrecorded",
                    "The quotation email was sent, but the send could not be recorded.",
                    exception);
            }

            return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
        }
        finally
        {
            // `CancellationToken.None`: con el request cortado ese token ya está cancelado y el lease quedaría tomado hasta vencer.
            try
            {
                await sendLeases.ReleaseAsync(
                    command.TenantId, SendLeaseDocument.Quotation, command.QuotationId, leaseUntil, CancellationToken.None);
            }
            // Deliberadamente ancho y sin relanzar, como `SendQuotationHandler`: soltar el lease es el último paso de un camino que ya
            // tiene su resultado y una excepción desde un `finally` lo reemplazaría. Queda en el log; el lease vence solo.
            catch (Exception exception)
            {
                LogReleaseFailed(logger, command.QuotationId, exception);
            }
        }
    }

    /// <summary>
    /// Guardado C: el proveedor rechazó el correo. La cotización vuelve a su estado y a su <c>SentAt</c>, el enlace se revoca y la
    /// línea de tiempo anota el intento. Si el guardado cae (otro cambió la cotización entre A y C: su cambio gana, o la base), el
    /// enlace se revoca igual en su propia sentencia y el intento se anota por el registro de fallas. Con `None`: el request no puede
    /// cortar el deshacer.
    /// </summary>
    private async Task UndoAsync(Quotation quotation, ProjectApprovalLink link, ProjectSendUndo undo, MemberId sentBy)
    {
        var now = clock.UtcNow;
        try
        {
            quotation.RevertProjectSend(undo, now);
            link.Revoke(now);
            repository.AddHistoryEntry(
                SendFailedEntry(quotation, sentBy, QuotationChangeSummary.SendFailed(QuotationSendStage.Email), now));
            auditPublisher.Publish(
                quotation.TenantId,
                executionContext.SubjectId,
                "quotation.project.send_failed",
                quotation.Id.ToString(),
                "failure",
                now);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        // Ancho a propósito: sea la concurrencia (el caso esperado) o la base, el enlace tiene que quedar cerrado y la falla anotada;
        // el llamador lanza igual el 502 del correo.
        catch (Exception exception)
        {
            // Si el cambio que ganó fue la aprobación del cliente por este enlace (le llegó antes de que volviera el proveedor), la
            // revocación marca un enlace ya aprobado: la aprobación se mantiene y la página la sigue mostrando (`Approved` no mira la
            // revocación).
            await links.RevokeAsync(quotation.TenantId, link.Id, now, CancellationToken.None);
            await sendFailureLog.RecordAsync(
                SendFailedEntry(quotation, sentBy, QuotationChangeSummary.ProjectSendNotRestored(), now), CancellationToken.None);
            LogUndoFailed(logger, quotation.Id.Value, exception.GetType().Name);
        }
    }

    private static QuotationHistoryEntry SendFailedEntry(
        Quotation quotation, MemberId sentBy, string details, DateTimeOffset occurredAt) =>
        QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(), quotation.Id, QuotationHistoryEventType.SendFailed, sentBy, details, occurredAt);
}
