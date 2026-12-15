using Modules.Support.Domain;

namespace Modules.Support.Application;

/// <summary>Lo que hace falta para radicar una tarea. <paramref name="ActorMemberId"/> es la membresía que la radica y
/// <paramref name="AuditActorId"/> el usuario que firma la auditoría (<c>support.ticket.created</c>). <paramref name="Origin"/> y <paramref name="ClientRequestId"/> sólo los pone un
/// contrato de servicio (<see cref="ISupportOriginTasks"/>): <c>POST /tasks</c> no los acepta.</summary>
public sealed record SupportTaskFilingRequest(
    Guid TenantId,
    string Subject,
    string Description,
    SupportTicketPriority Priority,
    Guid AssigneeMemberId,
    DateOnly? DueOn,
    Guid ActorMemberId,
    Guid AuditActorId,
    SupportTaskOrigin? Origin = null,
    Guid? ClientRequestId = null,
    bool FollowsOriginEvents = false);

/// <summary>La tarea radicada y el contexto con que se compone su detalle. <paramref name="AlreadyFiled"/> es verdadero cuando otra
/// radicación con la misma clave ya estaba confirmada: <paramref name="Ticket"/> es esa y no se escribió ni se avisó nada.</summary>
public sealed record SupportFiledTask(SupportTicket Ticket, SupportReadContext Context, bool AlreadyFiled);

/// <summary>
/// El alta de una tarea interna, compartida por <see cref="CreateTaskHandler"/> y <see cref="SupportOriginTasks"/> (spec 2026-12-15): la
/// provisión y el tipo interno, la transacción con el radicado, <c>CreateInternal</c> (aquí se juzga la fecha), la auditoría
/// <c>support.ticket.created</c> y, si el responsable no es quien crea, <c>task-assigned</c>; después del commit, el aviso en tiempo
/// real. Quien llama ya autorizó y ya validó la forma y el responsable. Con <see cref="SupportTaskFilingRequest.ClientRequestId"/> la
/// clave se vuelve a buscar dentro de la transacción, ya bajo el candado del contador del radicado (como el formulario público): la
/// radicación que perdió la carrera no gasta número.
/// </summary>
public sealed class SupportTaskFiling(
    ISupportProvisioner provisioner,
    ISupportTicketTypeRepository types,
    ISupportTicketRepository tickets,
    ISupportTicketNumberGenerator numbers,
    ISupportUnitOfWork unitOfWork,
    ISupportAuditPublisher auditPublisher,
    ISupportIntegrationEvents integrationEvents,
    ISupportRealtime realtime,
    SupportTicketDtoComposer composer)
{
    private static readonly string[] CreatedFields = ["subject", "description", "assigneeMemberId", "priority", "dueOn"];

    public async Task<SupportFiledTask> FileAsync(SupportTaskFilingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Las dos provisiones abren su propia transacción: van antes de BeginTransactionAsync. El tipo interno se asegura ANTES de
        // buscarlo: un tenant aprovisionado entre la migración y hoy todavía no lo tiene. Se lee primero y sólo se siembra si falta:
        // lo normal es que ya exista, y así el alta no abre una transacción con un INSERT en cada llamada.
        await provisioner.EnsureAsync(request.TenantId, cancellationToken);
        var type = await types.FindInternalAsync(request.TenantId, cancellationToken);
        if (type is null)
        {
            await provisioner.EnsureInternalTypeAsync(request.TenantId, cancellationToken);
            type = await types.FindInternalAsync(request.TenantId, cancellationToken);
        }

        if (type is null)
        {
            throw new InvalidOperationException($"Tenant '{request.TenantId}' has no internal ticket type after provisioning it.");
        }

        SupportReadContext context;
        SupportTicket ticket;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            var number = await numbers.NextAsync(request.TenantId, cancellationToken);
            context = await composer.ReadContextAsync(request.TenantId, cancellationToken);
            if (request.ClientRequestId is { } key
                && await tickets.FindByClientRequestAsync(request.TenantId, key, cancellationToken) is { } earlier)
            {
                // Sin confirmar: al liberar la transacción el número se revierte.
                return new SupportFiledTask(earlier, context, AlreadyFiled: true);
            }

            var now = context.Now;
            ticket = SupportTicket.CreateInternal(
                SupportTicketId.New(),
                request.TenantId,
                number,
                type,
                request.Subject,
                request.Description,
                request.Priority,
                request.AssigneeMemberId,
                request.DueOn,
                request.ActorMemberId,
                now,
                context.Clock,
                request.Origin,
                request.ClientRequestId,
                request.FollowsOriginEvents);
            tickets.Add(ticket);
            auditPublisher.Publish(
                request.TenantId,
                request.AuditActorId,
                SupportAuditActions.TicketCreated,
                SupportAuditActions.Resources.Ticket,
                ticket.Id.ToString(),
                "success",
                CreatedFields,
                now);
            if (request.AssigneeMemberId != request.ActorMemberId)
            {
                integrationEvents.PublishTaskAssigned(ticket, request.ActorMemberId, now);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await SupportTicketNotices.ChangedAsync(realtime, ticket, formerAssigneeMemberId: null, CancellationToken.None);
        return new SupportFiledTask(ticket, context, AlreadyFiled: false);
    }
}
