using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>El cliente pide cambios desde el enlace del correo (spec 792, R1): la cotización sigue enviada y el enlace abierto.</summary>
public sealed record RequestPublicProjectQuotationChangesCommand(string? TenantSlug, string? Token, string? Comment)
    : ICommand<PublicProjectQuotationDto>;

/// <summary>El cliente rechaza desde el enlace del correo (spec 792, R2): el enlace se cierra.</summary>
public sealed record RejectPublicProjectQuotationCommand(string? TenantSlug, string? Token, string? Reason)
    : ICommand<PublicProjectQuotationDto>;

/// <summary>La regla del texto del cliente, una sola vez para los dos validadores: el tope se mide sin los espacios de los extremos
/// y se rechaza el carácter nulo, que Postgres no guarda ni en <c>text</c> ni en <c>jsonb</c> (saldría un 500). Los saltos de línea
/// valen.</summary>
internal static class ProjectClientTextRules
{
    public static IRuleBuilderOptions<T, string?> MustFitTheClientText<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .Must(text => text is null || text.Trim().Length <= ProjectClientResponse.CommentMaxLength)
            .WithMessage($"El texto admite hasta {ProjectClientResponse.CommentMaxLength} caracteres.")
            .Must(text => text is null || !text.Contains('\0', StringComparison.Ordinal))
            .WithMessage("El texto tiene un carácter no permitido.");
}

/// <summary>El texto es obligatorio (422 en <c>comment</c>). El token <b>no</b> se valida: mal formado es el 404 uniforme.</summary>
public sealed class RequestPublicProjectQuotationChangesValidator : AbstractValidator<RequestPublicProjectQuotationChangesCommand>
{
    public RequestPublicProjectQuotationChangesValidator() =>
        RuleFor(command => command.Comment)
            .NotEmpty().WithMessage("Escribe qué quieres cambiar.")
            .MustFitTheClientText();
}

/// <summary>El motivo es opcional (422 en <c>reason</c> si no cabe). El token <b>no</b> se valida.</summary>
public sealed class RejectPublicProjectQuotationValidator : AbstractValidator<RejectPublicProjectQuotationCommand>
{
    public RejectPublicProjectQuotationValidator() => RuleFor(command => command.Reason).MustFitTheClientText();
}

/// <summary>Lo que llega de la página con una respuesta del cliente, con la validación de su comando. <c>ToString</c> no lista los
/// campos: el generado por el record mostraría el token y el texto del cliente.</summary>
internal sealed record ProjectClientReply(
    string? TenantSlug,
    string? Token,
    ProjectClientAnswer Answer,
    string? Text,
    Func<CancellationToken, Task> Validate)
{
    public override string ToString() => nameof(ProjectClientReply);
}

/// <summary>
/// El paso común de las respuestas del cliente sin aprobar (spec 792, §2.5; calco de <c>PublicProjectPreInvoices</c>). En cada intento:
/// el enlace (404) → si ya rechazó por aquí y rechaza otra vez, lo guardado → abierto y vigente (409) → el validador (422) → si repite
/// el mismo comentario, lo guardado → pedir cambios sin cupo en el enlace (409, spec 813) → la cotización registra la respuesta y, con
/// cambios pedidos, el enlace pasa a la versión nueva y cuenta uno →
/// historial, evento y auditoría de sistema, en el mismo guardado. Todo compite por la versión de la cotización: si el guardado choca se
/// decide de nuevo (<see cref="PublicProjectApprovals.RetryOnCollisionAsync"/>). El texto del cliente no va a la auditoría, al evento,
/// a un error ni a un log: ninguna clase de aquí registra nada.
/// </summary>
public sealed class PublicProjectClientResponses(
    PublicProjectApprovals approvals,
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationLifecycleEventPublisher lifecycleEvents)
{
    internal Task<PublicProjectQuotationDto> RespondAsync(ProjectClientReply reply, CancellationToken cancellationToken) =>
        approvals.RetryOnCollisionAsync(
            reply.TenantSlug, reply.Token, () => AttemptAsync(reply, cancellationToken), cancellationToken);

    private static ResourceConflictException ChangesLimitReached() =>
        new(ProjectErrors.ApprovalChangesLimitReached, "Este enlace ya recibió el máximo de pedidos de cambios. Escríbele a la empresa.");

    private async Task<PublicProjectQuotationDto> AttemptAsync(ProjectClientReply reply, CancellationToken cancellationToken)
    {
        var (tenant, link, quotation) =
            await approvals.FindSettledAsync(reply.TenantSlug, reply.Token, tracked: true, cancellationToken);

        // Rechazar otra vez por el enlace que rechazó: vale el primero (ComposeAsync conserva el 409 de la vigencia pasada).
        if (reply.Answer == ProjectClientAnswer.Rejected && link.Rejected(quotation))
        {
            return await approvals.ComposeAsync(tenant, link, quotation, cancellationToken);
        }

        var calendar = await approvals.EnsureOpenAsync(tenant, link, quotation, cancellationToken);
        await reply.Validate(cancellationToken);
        if (reply.Answer == ProjectClientAnswer.ChangesRequested
            && quotation.ActiveProjectClientResponse() is { Answer: ProjectClientAnswer.ChangesRequested } current
            && current.LinkId == link.Id
            && string.Equals(current.Comment, reply.Text?.Trim(), StringComparison.Ordinal))
        {
            return await approvals.ComposeAsync(tenant, link, quotation, cancellationToken);
        }

        // Antes de registrar: en el tope no queda nada pendiente en el contexto. Aquí dentro, para que el reintento lo vuelva a mirar.
        if (reply.Answer == ProjectClientAnswer.ChangesRequested && !link.HasRoomForChanges())
        {
            throw ChangesLimitReached();
        }

        var now = calendar.UtcNow;
        quotation.RecordProjectClientResponse(reply.Answer, reply.Text, link.Id, now);
        var comment = quotation.ProjectClientResponse!.Comment;
        var (eventType, details, action, keepsTheLinkOpen) = reply.Answer == ProjectClientAnswer.ChangesRequested
            ? (QuotationHistoryEventType.ClientChangesRequested,
                QuotationChangeSummary.ClientChangesRequested(comment!),
                "quotation.project.client_changes_requested",
                true)
            : (QuotationHistoryEventType.ClientRejected,
                QuotationChangeSummary.ClientRejected(comment),
                "quotation.project.client_rejected",
                false);
        if (keepsTheLinkOpen)
        {
            link.KeepOpenFor(quotation);
        }

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(), quotation.Id, eventType, memberId: null, details, now));
        lifecycleEvents.PublishProjectClientResponded(quotation, now);
        auditPublisher.PublishBySystem(tenant.TenantId, action, quotation.Id.ToString(), "success", now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await approvals.ComposeAsync(tenant, link, quotation, cancellationToken);
    }
}

public sealed class RequestPublicProjectQuotationChangesHandler(
    PublicProjectClientResponses responses,
    IValidator<RequestPublicProjectQuotationChangesCommand> validator)
    : ICommandHandler<RequestPublicProjectQuotationChangesCommand, PublicProjectQuotationDto>
{
    public Task<PublicProjectQuotationDto> HandleAsync(
        RequestPublicProjectQuotationChangesCommand command, CancellationToken cancellationToken) =>
        responses.RespondAsync(
            new ProjectClientReply(
                command.TenantSlug,
                command.Token,
                ProjectClientAnswer.ChangesRequested,
                command.Comment,
                token => validator.ValidateAndThrowAsync(command, token)),
            cancellationToken);
}

public sealed class RejectPublicProjectQuotationHandler(
    PublicProjectClientResponses responses,
    IValidator<RejectPublicProjectQuotationCommand> validator)
    : ICommandHandler<RejectPublicProjectQuotationCommand, PublicProjectQuotationDto>
{
    public Task<PublicProjectQuotationDto> HandleAsync(
        RejectPublicProjectQuotationCommand command, CancellationToken cancellationToken) =>
        responses.RespondAsync(
            new ProjectClientReply(
                command.TenantSlug,
                command.Token,
                ProjectClientAnswer.Rejected,
                command.Reason,
                token => validator.ValidateAndThrowAsync(command, token)),
            cancellationToken);
}
