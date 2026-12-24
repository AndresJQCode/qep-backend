using Microsoft.Extensions.Logging;
using Modules.Support.Domain;

namespace Modules.Support.Application;

/// <summary>
/// Aplica a su tarea lo que la cotización de proyecto le hizo (spec 2026-12-15, CA-2; calco de <c>WmsOrderPackedApplier</c>): carga la tarea
/// por <c>(tenantId, taskId)</c> y la mueve con <see cref="SupportOriginTaskTransitions"/>. Una tarea que no existe, no es de una cotización
/// o es de otra, o que el evento no mueve (una cerrada sigue cerrada), se deja como está. Cambia como el sistema: sin actor en la traza, con
/// la auditoría de sistema de un cambio de estado y, al resolver, soltando al responsable como un cambio manual
/// (<see cref="SupportTicketReleases"/>), o la campanita del responsable queda abierta. No guarda: guarda quien la llama, en su transacción
/// (el procesador, junto con la marca del inbox); un cambio que le ganó sale como <c>RequestConcurrencyException</c> y el mensaje vuelve.
/// <b>El orden (D-17):</b> cada evento trae la <c>version</c> de la cotización y la tarea guarda la última aplicada; un mensaje de versión
/// menor o igual se descarta (procesado, con un log), para que un reintento tardío no resuelva una tarea de una cotización ya devuelta.
/// </summary>
public sealed partial class SupportOriginTaskApplier(
    ISupportTicketRepository tickets,
    SupportTicketDtoComposer composer,
    ISupportIntegrationEvents integrationEvents,
    ISupportAuditPublisher auditPublisher,
    ILogger<SupportOriginTaskApplier> logger)
{
    private static readonly string[] ChangedFields = ["status"];

    [LoggerMessage(Level = LogLevel.Information, Message = "The event of version {Version} for task {TaskId} of tenant {TenantId} is not newer than the version {Applied} already applied; it is discarded.")]
    private static partial void LogStale(ILogger logger, Guid tenantId, Guid taskId, long version, long applied);

    /// <returns>El ticket cambiado, para avisar en tiempo real después del commit; null si no se movió nada.</returns>
    public async Task<SupportTicket?> ApplyAsync(
        SupportOriginEvent @event,
        Guid tenantId,
        Guid quotationId,
        Guid taskId,
        long version,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await tickets.FindAsync(tenantId, new SupportTicketId(taskId), cancellationToken) is not
            {
                IsInternal: true, Origin: { Kind: SupportTaskOriginKind.ProjectQuotation } origin,
            } ticket
            || origin.Id != quotationId)
        {
            return null;
        }

        // D-17: los eventos de la cotización llevan su versión; uno que no la supera ya se aplicó o llegó tarde. Se anota aunque el evento no
        // mueva la tarea (un «devuelta» sobre una abierta no hace nada, pero hace viejo al «pasó a precio» que se retrasó).
        var applied = ticket.OriginEventVersion;
        if (!ticket.TryRecordOriginEventVersion(version))
        {
            LogStale(logger, tenantId, taskId, version, applied!.Value);
            return null;
        }

        if (SupportOriginTaskTransitions.TargetFor(@event, ticket.Status) is not { } target)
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
