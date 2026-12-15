using Modules.Support.Domain;

namespace Modules.Support.Application;

/// <summary>
/// Aplica a su tarea lo que la cotización de proyecto le hizo (spec 2026-12-15, CA-2; calco de <c>WmsOrderPackedApplier</c>): carga la tarea
/// por <c>(tenantId, taskId)</c> y la mueve con <see cref="SupportOriginTaskTransitions"/>. Una tarea que no existe, no es de una cotización
/// o es de otra, o que el evento no mueve (una cerrada sigue cerrada), se deja como está. Cambia como el sistema: sin actor en la traza, con
/// la auditoría de sistema de un cambio de estado y, al resolver, soltando al responsable como un cambio manual
/// (<see cref="SupportTicketReleases"/>), o la campanita del responsable queda abierta. No guarda: guarda quien la llama, en su transacción
/// (el procesador, junto con la marca del inbox); un cambio que le ganó sale como <c>RequestConcurrencyException</c> y el mensaje vuelve.
/// </summary>
public sealed class SupportOriginTaskApplier(
    ISupportTicketRepository tickets,
    SupportTicketDtoComposer composer,
    ISupportIntegrationEvents integrationEvents,
    ISupportAuditPublisher auditPublisher)
{
    private static readonly string[] ChangedFields = ["status"];

    /// <returns>El ticket cambiado, para avisar en tiempo real después del commit; null si no se movió nada.</returns>
    public async Task<SupportTicket?> ApplyAsync(
        SupportOriginEvent @event,
        Guid tenantId,
        Guid quotationId,
        Guid taskId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await tickets.FindAsync(tenantId, new SupportTicketId(taskId), cancellationToken) is not
            {
                IsInternal: true, Origin: { Kind: SupportTaskOriginKind.ProjectQuotation } origin,
            } ticket
            || origin.Id != quotationId
            || SupportOriginTaskTransitions.TargetFor(@event, ticket.Status) is not { } target)
        {
            return null;
        }

        var context = await composer.ReadContextAsync(tenantId, cancellationToken);
        var wasFinished = SupportTicketReleases.IsFinished(ticket.Status);
        ticket.ChangeStatus(target, null, now, context.Clock);
        SupportTicketReleases.OnFinished(ticket, wasFinished, target, integrationEvents, now);
        auditPublisher.PublishSystem(
            tenantId, SupportAuditActions.TicketStatusChanged, SupportAuditActions.Resources.Ticket, ticket.Id.ToString(), ChangedFields, now);
        return ticket;
    }
}
