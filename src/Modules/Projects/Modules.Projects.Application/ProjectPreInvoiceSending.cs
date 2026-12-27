using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/pre-invoice/send</c> (tarjeta 659): la nota que va en el correo, opcional. No se guarda.</summary>
public sealed record SendProjectPreInvoiceRequest(string? Note);

public sealed record SendProjectPreInvoiceCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, SendProjectPreInvoiceRequest Request) : ICommand<ProjectChargeDto>;

/// <summary>Texto libre ⇒ validador (CLAUDE.md). La nota es opcional y de hasta <see cref="NoteMaxLength"/> caracteres, medida recortada; la
/// clave del 422 queda <c>note</c>.</summary>
public sealed class SendProjectPreInvoiceValidator : AbstractValidator<SendProjectPreInvoiceRequest>
{
    public const int NoteMaxLength = 500;

    public SendProjectPreInvoiceValidator()
    {
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= NoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {NoteMaxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");
    }
}

/// <summary>
/// Envía o reenvía la prefactura al correo del cliente (spec 2026-12-23, tarjeta 659). El endpoint exige <c>If-Match</c> (428) antes del
/// handler. Orden: permiso de cobros (403), validador (422 en <c>note</c>), proyecto 404 y lo de <see cref="ProjectPreInvoiceSender"/>. Responde
/// 200 con el cobro.
/// </summary>
public sealed class SendProjectPreInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectPreInvoiceSender sender,
    IValidator<SendProjectPreInvoiceRequest> validator)
    : ICommandHandler<SendProjectPreInvoiceCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(SendProjectPreInvoiceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        var note = string.IsNullOrWhiteSpace(command.Request.Note) ? null : command.Request.Note.Trim();
        return await sender.SendAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion), note, cancellationToken);
    }
}

/// <summary>
/// El orden del envío (tarjeta 659). Antes de cualquier efecto: cobro 404, versión 412, prefactura que no se puede enviar
/// (<c>pre_invoice.closed</c>, después <c>billing_account_required</c>), un envío en curso (409 <c>pre_invoice.send_in_progress</c>: se mira
/// después de la versión, así que quien trae una versión vieja recibe el 412) y el correo del cliente del proyecto
/// (<c>customer_email_required</c>). Después, el <b>guardado A</b> deja la prefactura enviada y el hash del token; el correo sale con eso ya
/// guardado (si el proceso muere ahí queda un enlace que abre y quizá sin correo, nunca al revés); aceptado, se cierra el envío; rechazado,
/// se deshace y es 502 <c>email_failed</c>. Cerrar y deshacer releen y repiten si otra petición cambió el cobro mientras salía el correo: su
/// cambio gana y esto se aplica encima. El token sólo existe en memoria entre A y el correo: no va a la base, a la auditoría, a la respuesta
/// ni a un log.
/// </summary>
public sealed partial class ProjectPreInvoiceSender(
    IClock clock,
    IExecutionContext executionContext,
    IProjectsUnitOfWork unitOfWork,
    IProjectChargeRepository charges,
    IProjectPreInvoiceLinkRepository links,
    IProjectsAuditPublisher auditPublisher,
    IProjectsCustomerLookup customers,
    ITenantDirectory tenantDirectory,
    IProjectPreInvoiceEmail email,
    IProjectPreInvoiceUrls urls,
    ProjectChargeComposer composer,
    ILogger<ProjectPreInvoiceSender> logger)
{
    private const int CloseAttempts = 3;

    // Sólo nombres de campos: ni la nota, ni el correo del cliente, ni la dirección viajan a la auditoría.
    private static readonly string[] SentFields = ["status", "sentAt"];

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Closing the pre-invoice send of charge {ChargeId} failed with {ExceptionType}; the email went out and the claim expires on its own.")]
    private static partial void LogFinishFailed(ILogger logger, Guid chargeId, string exceptionType);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Undoing the failed pre-invoice send of charge {ChargeId} failed with {ExceptionType}; it stays as sent and can be sent again.")]
    private static partial void LogUndoFailed(ILogger logger, Guid chargeId, string exceptionType);

    internal async Task<ProjectChargeDto> SendAsync(ProjectChargeReference reference, string? note, CancellationToken cancellationToken)
    {
        var (tenantId, project, _, _) = reference;
        var charge = await ProjectChargeWriter.FindExpectedAsync(charges, reference, cancellationToken);
        charge.EnsurePreInvoiceSendable();
        var now = clock.UtcNow;
        if (charge.IsPreInvoiceBeingSent(now))
        {
            throw new ResourceConflictException(
                ProjectsErrorCodes.PreInvoiceSendInProgress, "Another send of this pre-invoice is already in progress.");
        }

        var customer = await customers.FindAsync(tenantId, project.CustomerId, cancellationToken);
        if (customer?.DeliveryEmail is not { } customerEmail)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.PreInvoiceCustomerEmailRequired, "The customer of the project has no email.");
        }

        var tenant = new TenantId(tenantId);
        var slug = await tenantDirectory.GetSlugAsync(tenant, cancellationToken)
            ?? throw new InvalidOperationException("The tenant has no slug.");
        var tenantName = await tenantDirectory.GetDisplayNameAsync(tenant, cancellationToken) ?? slug;
        var regional = await tenantDirectory.GetRegionalSettingsAsync(tenant, cancellationToken);

        var sendId = Guid.CreateVersion7();
        string? token = null;
        var url = urls.Compose(slug, () => token = PublicLinkTokens.NewToken());

        // Guardado A: dos envíos con la misma versión se separan aquí, antes de mandar nada.
        var send = charge.SendPreInvoice(sendId, now);
        var preInvoice = charge.LatestPreInvoice!;
        // Sin página no hay token ni enlace que guardar.
        if (token is not null)
        {
            links.Add(ProjectPreInvoiceLink.Issue(sendId, tenantId, preInvoice.Id, PublicLinkTokens.HashOf(token), now));
        }

        Publish(
            tenantId,
            send.PreviousSendId is null ? ProjectsAuditActions.PreInvoiceSent : ProjectsAuditActions.PreInvoiceResent,
            preInvoice.Id,
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Con `None`: el estado ya está guardado y cortar la petición no puede dejar «enviada» sin saber si salió. El adaptador no lanza.
        var result = await email.SendAsync(
            new ProjectPreInvoiceEmail(
                customerEmail,
                tenantName,
                preInvoice.Number,
                project.Name,
                charge.Concept,
                charge.Total,
                charge.Currency,
                regional?.NumberFormat,
                preInvoice.BillingAccount!,
                // Tarjeta 668: sin nota propia, la del cobro.
                note ?? charge.ClientNote,
                url),
            CancellationToken.None);

        if (result == ProjectPreInvoiceEmailResult.Failed)
        {
            await UndoAsync(reference, charge, send, preInvoice.Id);
            throw new UpstreamServiceException(
                ProjectsErrorCodes.PreInvoiceEmailFailed, "The email provider rejected the pre-invoice email.");
        }

        await FinishAsync(reference, charge, sendId);
        return await composer.ComposeOneAsync(tenantId, project, charge.Id, cancellationToken);
    }

    private async Task FinishAsync(ProjectChargeReference reference, ProjectCharge charge, Guid sendId)
    {
        try
        {
            await SaveOverOthersAsync(reference, charge, current => current.FinishPreInvoiceSend(sendId, clock.UtcNow));
        }
        // Ancho a propósito: el correo salió y el envío ya está guardado; se responde igual y el reclamo vence solo.
        catch (Exception exception)
        {
            LogFinishFailed(logger, reference.ChargeId, exception.GetType().Name);
        }
    }

    private async Task UndoAsync(ProjectChargeReference reference, ProjectCharge charge, ProjectPreInvoiceSend send, Guid preInvoiceId)
    {
        try
        {
            await SaveOverOthersAsync(reference, charge, current =>
            {
                var now = clock.UtcNow;
                current.UndoPreInvoiceSend(send, now);
                // En cada intento: soltar lo rastreado también descarta la entrada del anterior.
                Publish(reference.TenantId, ProjectsAuditActions.PreInvoiceSendFailed, preInvoiceId, "failure", now);
                return true;
            });
        }
        // Ancho a propósito: el llamador lanza igual el 502 del correo.
        catch (Exception exception)
        {
            LogUndoFailed(logger, reference.ChargeId, exception.GetType().Name);
        }
    }

    /// <summary>Aplica <paramref name="apply"/> al cobro y lo guarda (con <c>false</c> no hay nada que guardar). Si otra petición cambió el
    /// cobro entretanto (anular, responder), suelta lo rastreado, lo relee y repite, hasta <see cref="CloseAttempts"/> veces: rendirse al primer
    /// choque dejaría la fecha de envío de un correo que no salió.</summary>
    private async Task SaveOverOthersAsync(ProjectChargeReference reference, ProjectCharge charge, Func<ProjectCharge, bool> apply)
    {
        var current = charge;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (apply(current))
                {
                    await unitOfWork.SaveChangesAsync(CancellationToken.None);
                }

                return;
            }
            catch (RequestConcurrencyException) when (attempt < CloseAttempts)
            {
                unitOfWork.DiscardPendingChanges();
                current = await charges.FindAsync(reference.TenantId, reference.Project.Id, reference.ChargeId, CancellationToken.None)
                    ?? throw ProjectsNotFound.Charge(reference.ChargeId);
            }
        }
    }

    private void Publish(Guid tenantId, string action, Guid preInvoiceId, string outcome, DateTimeOffset now) =>
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            action,
            ProjectsAuditActions.Resources.PreInvoice,
            preInvoiceId.ToString(),
            outcome,
            SentFields,
            now);
}

/// <summary>
/// Lo que sale hacia el cliente al enviarle una prefactura (spec 2026-12-23, tarjeta 659): su correo, la empresa, el número, el proyecto, el
/// concepto, el total del cobro con su moneda y el formato numérico de la empresa, la cuenta a la que se transfiere, la nota y la dirección de
/// la página, o <c>null</c> mientras no exista. La dirección lleva el token: nadie la guarda ni la registra.
/// </summary>
public sealed record ProjectPreInvoiceEmail(
    string ToAddress,
    string TenantName,
    long Number,
    string ProjectName,
    string Concept,
    decimal Total,
    string Currency,
    string? NumberFormat,
    ProjectBillingAccount Account,
    string? Note,
    Uri? Url);

/// <summary>Cómo terminó el envío. Un fallo del canal es dato, no excepción: quien envía decide qué deshacer.</summary>
public enum ProjectPreInvoiceEmailResult
{
    Sent,
    Failed,
}

/// <summary>El correo de la prefactura; adaptador en Bootstrapper sobre Notifications (Proyectos no la ve).</summary>
public interface IProjectPreInvoiceEmail
{
    Task<ProjectPreInvoiceEmailResult> SendAsync(ProjectPreInvoiceEmail email, CancellationToken cancellationToken);
}

/// <summary>La dirección de la página donde el cliente responde la prefactura; adaptador en Bootstrapper.</summary>
public interface IProjectPreInvoiceUrls
{
    /// <summary><c>null</c> mientras la página no exista: el correo sale sin enlace. El token se pide a <paramref name="newToken"/> sólo si hay
    /// página, así que sin ella no llega a existir.</summary>
    Uri? Compose(string tenantSlug, Func<string> newToken);
}
