using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Support.Domain;

namespace Modules.Support.Application;

/// <summary>
/// El seguimiento del hilo (spec §8.2, plan E2 a E6): en cada pasada <c>SupportThreadFollowWorker</c> toma los entrantes en vivo que el feed le da y decide. Un solo
/// ticket abierto de la conversación cuya ventana cubre la hora del mensaje: lo vincula (<see cref="SupportTicketMessageState.Linked"/>,
/// sin evento ni versión) y, si el ticket esperaba al cliente, lo pasa a <see cref="SupportTicketStatus.Open"/> como sistema. Dos o
/// más: el entrante queda sin clasificar. Ninguno (el ticket se cerró entre el feed y la carga): nada. Después pasa sola cada fila sin
/// clasificar que el feed da como reasignable (hoy con un único candidato).
///
/// Cada entrante va en su propio scope y en su propio guardado. Es idempotente por índices, no por candados (plan E3): si otra réplica ya vinculó o registró
/// el mismo mensaje, el guardado choca con <c>IX_ticket_messages_ticket_message</c> o <c>PK_unclassified_messages</c> y se descarta; si
/// otra escritura cambió el ticket (versión), el entrante se queda para la siguiente pasada. Entre uno y otro se olvida lo cargado
/// (<see cref="ISupportUnitOfWork.DiscardChanges"/>), así un guardado fallido no se vuelve a mandar con el siguiente.
/// </summary>
public sealed partial class SupportThreadFollower(
    ISupportThreadFeed feed,
    ISupportTicketRepository tickets,
    ISupportTicketMessageRepository links,
    ISupportUnclassifiedRepository unclassified,
    ISupportUnitOfWork unitOfWork,
    ISupportAuditPublisher auditPublisher,
    ISupportIntegrationEvents integrationEvents,
    ISupportRealtime realtime,
    SupportTicketDtoComposer composer,
    SupportWorkGuard guard,
    ILogger<SupportThreadFollower> logger)
{
    /// <summary>Entrantes por pasada cuando quien llama no dice otro (<c>Support:Workers:BatchSize</c>).</summary>
    public const int DefaultBatchSize = 200;

    /// <summary>Los entrantes sin decidir de la pasada, sólo de empresas que pueden correr.</summary>
    public Task<IReadOnlyList<SupportPendingInbound>> ListPendingAsync(int take, CancellationToken cancellationToken) =>
        guard.ListRunnableAsync(
            take, excluded => feed.ListPendingAsync(take, excluded, cancellationToken), item => item.TenantId, cancellationToken);

    /// <summary>Las filas sin clasificar que ya pueden pasar solas, sólo de empresas que pueden correr. Se leen después de resolver los
    /// pendientes.</summary>
    public Task<IReadOnlyList<SupportPendingInbound>> ListReassignableAsync(int take, CancellationToken cancellationToken) =>
        guard.ListRunnableAsync(
            take, excluded => feed.ListReassignableUnclassifiedAsync(take, excluded, cancellationToken), item => item.TenantId,
            cancellationToken);

    /// <summary>Vincula el entrante o lo deja sin clasificar. Falso si no hizo nada.</summary>
    public Task<bool> FollowAsync(SupportPendingInbound inbound, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inbound);
        return TryAsync(inbound, () => DecideAsync(inbound, cancellationToken));
    }

    /// <summary>Pasa la fila sin clasificar a su único candidato. Falso si no hizo nada.</summary>
    public Task<bool> ReassignAsync(SupportPendingInbound row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        return TryAsync(row, () => AssignAsync(row.TenantId, row.MessageId, cancellationToken));
    }

    private async Task<bool> DecideAsync(SupportPendingInbound inbound, CancellationToken cancellationToken)
    {
        // Spec 2026-12-09 §2.6 (Q6) y tarjeta 623: el entrante de una empresa con la eliminación pedida o con Soporte apagado no se vincula,
        // no reabre el ticket ni queda sin clasificar. Cada entrante corre
        // en su propio scope (ITenantModules memoiza dentro de él), así que ve lo que cambió desde que se leyó el lote.
        if (!await guard.CanRunAsync(inbound.TenantId, cancellationToken))
        {
            return false;
        }

        var candidates = (await tickets.ListOpenByConversationAsync(inbound.TenantId, inbound.ConversationId, cancellationToken))
            .Where(ticket => ticket.CoversInbound(inbound.OccurredAt))
            .ToList();
        if (candidates.Count == 0)
        {
            return false;
        }

        var context = await composer.ReadContextAsync(inbound.TenantId, cancellationToken);
        if (candidates.Count == 1)
        {
            Link(candidates[0], inbound.ConversationId, inbound.MessageId, inbound.OccurredAt, context);
        }
        else
        {
            unclassified.Add(SupportUnclassifiedMessage.Create(
                inbound.TenantId, inbound.ConversationId, inbound.MessageId, inbound.OccurredAt, context.Now));
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        // Plan N13: the linked ticket (even without a version bump), or every candidate of the new unclassified row.
        await AnnounceAsync(candidates);
        return true;
    }

    // Plan E5: la fila pendiente pasa sola cuando queda exactamente un candidato (el otro se cerró o dejó de cubrirla).
    private async Task<bool> AssignAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken)
    {
        if (!await guard.CanRunAsync(tenantId, cancellationToken))
        {
            return false;
        }

        var row = await unclassified.FindAsync(tenantId, messageId, cancellationToken);
        if (row is not { IsPending: true })
        {
            return false;
        }

        var candidates = (await tickets.ListOpenByConversationAsync(tenantId, row.ConversationId, cancellationToken))
            .Where(ticket => ticket.CoversInbound(row.OccurredAt))
            .ToList();
        if (candidates.Count != 1)
        {
            return false;
        }

        var ticket = candidates[0];
        var context = await composer.ReadContextAsync(tenantId, cancellationToken);
        row.Assign(ticket.Id, null, context.Now);
        if (await links.FindAsync(tenantId, ticket.Id, messageId, cancellationToken) is null)
        {
            Link(ticket, row.ConversationId, messageId, row.OccurredAt, context);
        }
        else
        {
            SupportThreadRules.ReopenIfWaiting(ticket, context, auditPublisher, integrationEvents, actorMemberId: null);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AnnounceAsync([ticket]);
        return true;
    }

    // After the save, with no token: a notice is never worth failing the pass, and ISupportRealtime never throws.
    private async Task AnnounceAsync(IReadOnlyList<SupportTicket> changed)
    {
        foreach (var ticket in changed)
        {
            await realtime.TicketChangedAsync(ticket.TenantId, ticket.Id.Value, CancellationToken.None);
        }
    }

    private void Link(SupportTicket ticket, Guid conversationId, Guid messageId, DateTimeOffset occurredAt, SupportReadContext context)
    {
        links.Add(SupportTicketMessage.Link(
            ticket.TenantId, ticket.Id, conversationId, messageId, occurredAt, SupportTicketMessageState.Linked, context.Now));
        SupportThreadRules.ReopenIfWaiting(ticket, context, auditPublisher, integrationEvents, actorMemberId: null);
    }

    // Lo que otra réplica u otra escritura ya ganó no es una falla: se descarta, o se reintenta en la siguiente pasada. Cualquier otra
    // falla de un entrante se registra y se salta: un mensaje que siempre revienta no puede frenar el resto del lote.
    private async Task<bool> TryAsync(SupportPendingInbound inbound, Func<Task<bool>> step)
    {
        try
        {
            return await step();
        }
        catch (ResourceConflictException conflict) when (conflict.Code is SupportErrorCodes.MessageAlreadyLinked
            or SupportErrorCodes.UnclassifiedAlreadyRecorded)
        {
            return false;
        }
        catch (RequestConcurrencyException)
        {
            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogInboundFailed(logger, exception, inbound.TenantId, inbound.ConversationId, inbound.MessageId);
            return false;
        }
        finally
        {
            unitOfWork.DiscardChanges();
        }
    }

    // Sólo ids: ni el texto del mensaje ni datos del contacto.
    [LoggerMessage(Level = LogLevel.Error, Message = "Following message {MessageId} of conversation {ConversationId} of tenant {TenantId} failed; it is skipped in this pass.")]
    private static partial void LogInboundFailed(ILogger logger, Exception exception, Guid tenantId, Guid conversationId, Guid messageId);
}
