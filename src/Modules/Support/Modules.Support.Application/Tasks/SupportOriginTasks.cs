using Modules.Support.Domain;

namespace Modules.Support.Application;

/// <summary>Lo que otro módulo pide para radicar una tarea que nace de una cosa suya (spec 2026-12-15). <paramref name="ClientRequestId"/> es
/// obligatoria: repetirla con el mismo origen devuelve la misma tarea. <paramref name="Label"/> es la foto del nombre del origen.
/// <paramref name="ActorMemberId"/> es la membresía que la radica (el líder que la pidió), <paramref name="ActorSubjectId"/> su usuario
/// (el que firma la auditoría: el contrato no lee el contexto HTTP, así que no depende de que lo haya) y <paramref name="AssigneeMemberId"/>
/// el responsable. <paramref name="FollowsOriginEvents"/> radica la tarea para seguir los eventos de su origen (la de estimación de una
/// cotización); Soporte lo recuerda (<see cref="SupportOriginTaskView.FollowsOriginEvents"/>).</summary>
public sealed record SupportOriginTaskDraft(
    Guid TenantId,
    Guid ClientRequestId,
    SupportTaskOriginKind Kind,
    Guid OriginId,
    string Label,
    string Subject,
    string Description,
    Guid AssigneeMemberId,
    DateOnly? DueOn,
    Guid ActorMemberId,
    Guid ActorSubjectId,
    bool FollowsOriginEvents = false);

/// <summary>Una tarea con origen tal como la ve quien la pidió. <paramref name="Number"/> es el radicado de pantalla
/// (<see cref="SupportTicket.DisplayNumber"/>) y <paramref name="AssigneeName"/> el nombre visible del responsable (null si ya no existe).</summary>
public sealed record SupportOriginTaskView(
    Guid Id,
    string Number,
    string Subject,
    Guid? AssigneeMemberId,
    string? AssigneeName,
    DateOnly? DueOn,
    SupportTicketStatus Status,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset? ClosedAt,
    DateTimeOffset CreatedAt,
    bool FollowsOriginEvents = false);

/// <summary><see cref="SupportOriginTaskOutcome.Created"/>: tarea nueva. <see cref="SupportOriginTaskOutcome.Repeated"/>: la clave ya la
/// había radicado con el mismo origen y <c>Task</c> es esa. <see cref="SupportOriginTaskOutcome.KeyTaken"/>: la clave es de un ticket con
/// otro origen (o sin origen) y no hay tarea.</summary>
public enum SupportOriginTaskOutcome
{
    Created,
    Repeated,
    KeyTaken,
}

public sealed record SupportOriginTaskResult(SupportOriginTaskOutcome Outcome, SupportOriginTaskView? Task);

/// <summary>
/// El contrato de servicio de Soporte para las tareas con origen (spec 2026-12-15, D-1 y D-2): otro módulo radica, lista y busca tareas
/// que nacen de una cosa suya sin tocar <c>support.tickets</c>. Es la única puerta: <c>POST /support/tasks</c> no acepta origen. No
/// autoriza: quien llama ya decidió quién puede pedirlo (la cotización exige <c>projects.manage</c>); todo método recibe el tenant.
/// </summary>
public interface ISupportOriginTasks
{
    /// <summary>Radica la tarea con el motor de siempre (radicado, auditoría, <c>task-assigned</c>, aviso en tiempo real). Un responsable
    /// que no puede recibir tareas es <c>support.ticket.assignee_invalid</c>.</summary>
    Task<SupportOriginTaskResult> CreateAsync(SupportOriginTaskDraft draft, CancellationToken cancellationToken);

    /// <summary>Las tareas de ese origen, por número ascendente.</summary>
    Task<IReadOnlyList<SupportOriginTaskView>> ListAsync(
        Guid tenantId, SupportTaskOriginKind kind, Guid originId, CancellationToken cancellationToken);

    /// <summary>Una tarea con origen por <c>(tenantId, taskId)</c>; null si no existe, es de otro tenant o no es una tarea con origen.</summary>
    Task<SupportOriginTaskView?> FindAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>La tarea que esa clave ya radicó con ese origen (el reintento del mismo pedido); null si la clave no se ha usado, es de otro
    /// origen o es de un ticket que no es una tarea. No radica nada.</summary>
    Task<SupportOriginTaskView?> FindByClientRequestAsync(
        Guid tenantId, SupportTaskOriginKind kind, Guid originId, Guid clientRequestId, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="ISupportOriginTasks"/> sobre <see cref="SupportTaskFiling"/>, el mismo alta que usa <c>POST /tasks</c>. Busca la clave antes
/// de radicar; la carrera de dos radicaciones con la misma clave la resuelve primero la búsqueda bajo el candado del radicado y, de
/// respaldo, el índice único (<see cref="SupportClientRequestTakenException"/>), y quien pierde contesta con la ganadora, como el
/// formulario público (<see cref="FilePublicTicketHandler"/>).
/// </summary>
public sealed class SupportOriginTasks(
    SupportTaskFiling filing,
    ISupportTicketRepository tickets,
    ISupportUnitOfWork unitOfWork,
    ISupportMemberDirectory members)
    : ISupportOriginTasks
{
    public async Task<SupportOriginTaskResult> CreateAsync(SupportOriginTaskDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var origin = SupportTaskOrigin.Create(draft.Kind, draft.OriginId, draft.Label);
        if (draft.ClientRequestId == Guid.Empty)
        {
            throw new ArgumentException("An origin task needs its client request id.", nameof(draft));
        }

        if (await tickets.FindByClientRequestAsync(draft.TenantId, draft.ClientRequestId, cancellationToken) is { } earlier)
        {
            return await AnswerForExistingAsync(earlier, origin, cancellationToken);
        }

        await SupportTicketRules.EnsureTaskAssigneeAsync(members, draft.TenantId, draft.AssigneeMemberId, cancellationToken);
        SupportFiledTask filed;
        try
        {
            filed = await filing.FileAsync(
                new SupportTaskFilingRequest(
                    draft.TenantId,
                    draft.Subject,
                    draft.Description,
                    SupportTicketPriority.Medium,
                    draft.AssigneeMemberId,
                    draft.DueOn,
                    draft.ActorMemberId,
                    draft.ActorSubjectId,
                    origin,
                    draft.ClientRequestId,
                    draft.FollowsOriginEvents),
                cancellationToken);
        }
        catch (SupportClientRequestTakenException)
        {
            // The backstop of the same race: the unique index, translated by name in SupportUnitOfWork.
            unitOfWork.DiscardChanges();
            var winner = await tickets.FindByClientRequestAsync(draft.TenantId, draft.ClientRequestId, cancellationToken)
                ?? throw new InvalidOperationException("The ticket that took the client request id was not found.");
            return await AnswerForExistingAsync(winner, origin, cancellationToken);
        }

        return filed.AlreadyFiled
            ? await AnswerForExistingAsync(filed.Ticket, origin, cancellationToken)
            : new SupportOriginTaskResult(
                SupportOriginTaskOutcome.Created, (await ToViewsAsync(draft.TenantId, [filed.Ticket], cancellationToken))[0]);
    }

    public async Task<IReadOnlyList<SupportOriginTaskView>> ListAsync(
        Guid tenantId, SupportTaskOriginKind kind, Guid originId, CancellationToken cancellationToken) =>
        await ToViewsAsync(tenantId, await tickets.ListByOriginAsync(tenantId, kind, originId, cancellationToken), cancellationToken);

    public async Task<SupportOriginTaskView?> FindAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        var ticket = await tickets.FindAsync(tenantId, new SupportTicketId(taskId), cancellationToken);
        return ticket is { IsInternal: true, Origin: not null }
            ? (await ToViewsAsync(tenantId, [ticket], cancellationToken))[0]
            : null;
    }

    public async Task<SupportOriginTaskView?> FindByClientRequestAsync(
        Guid tenantId, SupportTaskOriginKind kind, Guid originId, Guid clientRequestId, CancellationToken cancellationToken)
    {
        var ticket = await tickets.FindByClientRequestAsync(tenantId, clientRequestId, cancellationToken);
        return ticket is { IsInternal: true, Origin: { } found } && found.Kind == kind && found.Id == originId
            ? (await ToViewsAsync(tenantId, [ticket], cancellationToken))[0]
            : null;
    }

    // La misma clave con el mismo origen es un reintento; con otro origen, o la de un ticket sin origen, no es de esta tarea.
    private async Task<SupportOriginTaskResult> AnswerForExistingAsync(
        SupportTicket existing, SupportTaskOrigin origin, CancellationToken cancellationToken)
    {
        if (existing.IsInternal && existing.Origin is { } found && found.Kind == origin.Kind && found.Id == origin.Id)
        {
            return new SupportOriginTaskResult(
                SupportOriginTaskOutcome.Repeated, (await ToViewsAsync(existing.TenantId, [existing], cancellationToken))[0]);
        }

        return new SupportOriginTaskResult(SupportOriginTaskOutcome.KeyTaken, null);
    }

    private async Task<IReadOnlyList<SupportOriginTaskView>> ToViewsAsync(
        Guid tenantId, IReadOnlyList<SupportTicket> source, CancellationToken cancellationToken)
    {
        var assigneeIds = source.Select(ticket => ticket.AssigneeMemberId).OfType<Guid>().Distinct().ToList();
        var names = assigneeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.NamesAsync(tenantId, assigneeIds, cancellationToken);
        return source
            .Select(ticket => new SupportOriginTaskView(
                ticket.Id.Value,
                ticket.DisplayNumber,
                ticket.Subject,
                ticket.AssigneeMemberId,
                ticket.AssigneeMemberId is { } assignee && names.TryGetValue(assignee, out var name) ? name : null,
                ticket.DueOn,
                ticket.Status,
                ticket.ResolvedAt,
                ticket.ClosedAt,
                ticket.CreatedAt,
                ticket.FollowsOriginEvents))
            .ToList();
    }
}
