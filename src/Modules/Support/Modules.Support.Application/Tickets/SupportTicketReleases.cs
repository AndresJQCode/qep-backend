using Modules.Support.Domain;

namespace Modules.Support.Application;

/// <summary>
/// La liberación del responsable al terminar un ticket, en un solo lugar: <see cref="ChangeTicketStatusHandler"/> (un cambio manual) y
/// <see cref="SupportOriginTaskApplier"/> (la cotización resuelve su tarea) la usan, para que un cambio de estado del sistema suelte al
/// responsable igual que uno manual: <c>SupportInAppConsumer</c> (Notifications) cierra con <c>assignee-released</c> la entrada y el
/// escalamiento de la campanita, y un cambio que se la salte la deja abierta.
/// </summary>
public static class SupportTicketReleases
{
    /// <summary>Si el ticket pasó a <see cref="SupportTicketStatus.Resolved"/> o <see cref="SupportTicketStatus.Closed"/> desde un estado
    /// que no estaba terminado y tiene responsable, publica <c>support.ticket.assignee-released.v1</c> con la razón que corresponde. Se llama
    /// después de <see cref="SupportTicket.ChangeStatus"/> y antes de guardar, para que el evento viaje en la misma transacción.</summary>
    /// <param name="wasFinished">Si el ticket ya estaba <c>Resolved</c> o <c>Closed</c> antes del cambio (resuelto → cerrado no libera otra vez).</param>
    public static void OnFinished(
        SupportTicket ticket,
        bool wasFinished,
        SupportTicketStatus target,
        ISupportIntegrationEvents integrationEvents,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(integrationEvents);
        if (wasFinished || target is not (SupportTicketStatus.Resolved or SupportTicketStatus.Closed) || ticket.AssigneeMemberId is not { } assignee)
        {
            return;
        }

        var reason = target is SupportTicketStatus.Resolved
            ? SupportAssigneeReleaseReasons.Resolved
            : SupportAssigneeReleaseReasons.Closed;
        integrationEvents.PublishAssigneeReleased(ticket, assignee, reason, now);
    }

    /// <summary>Si un estado ya está terminado (<c>Resolved</c> o <c>Closed</c>).</summary>
    public static bool IsFinished(SupportTicketStatus status) => status is SupportTicketStatus.Resolved or SupportTicketStatus.Closed;
}
