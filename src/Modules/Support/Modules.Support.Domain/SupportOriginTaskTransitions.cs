namespace Modules.Support.Domain;

/// <summary>Lo que le pasa a la cotización de proyecto y mueve a su tarea de estimación (spec 2026-12-15, CA-2).</summary>
public enum SupportOriginEvent
{
    EstimationStarted,
    ScopeSubmitted,
    ReturnedToEstimation,
}

/// <summary>
/// La regla de CA-2 en un solo lugar: qué estado toma una tarea con origen ante cada evento de su origen (D-13). Devuelve null cuando el
/// evento no la mueve: empezar sólo mueve <c>New</c>; pasar a precio resuelve <c>New</c>, <c>Open</c> y <c>WaitingInternal</c>; devolver
/// sólo reabre <c>Resolved</c>. Una tarea <c>Closed</c> sigue cerrada. Todo destino está en
/// <see cref="SupportTicketStatuses.AllowedFor"/> de una tarea.
/// </summary>
public static class SupportOriginTaskTransitions
{
    public static SupportTicketStatus? TargetFor(SupportOriginEvent @event, SupportTicketStatus current) =>
        @event switch
        {
            SupportOriginEvent.EstimationStarted => current is SupportTicketStatus.New ? SupportTicketStatus.Open : null,
            SupportOriginEvent.ScopeSubmitted => current is SupportTicketStatus.New or SupportTicketStatus.Open
                or SupportTicketStatus.WaitingInternal
                ? SupportTicketStatus.Resolved
                : null,
            SupportOriginEvent.ReturnedToEstimation => current is SupportTicketStatus.Resolved ? SupportTicketStatus.Open : null,
            _ => throw new ArgumentOutOfRangeException(nameof(@event), @event, "Unknown origin event."),
        };
}
