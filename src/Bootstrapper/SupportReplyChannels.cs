using BuildingBlocks.Application;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Support.Application;

namespace Bootstrapper;

/// <summary>
/// Soporte fase 2 (plan E12 a E14): traduce <see cref="ISupportReplyOutbound"/> y la disponibilidad de la plantilla «Aviso de respuesta» de
/// Mensajería a los tipos de Soporte, que no ve Mensajería. Las conexiones salen del mismo origen que usa el envío de cotizaciones por
/// WhatsApp (<see cref="IMessagingConnectionDirectory.ListActiveAsync"/>: activas, por nombre), filtradas a las de WhatsApp con la
/// plantilla aprobada (ruling R2). Los motivos viajan por nombre: <see cref="SupportChannelReasons"/> copia <see cref="SupportReplyReasons"/>.
/// Fase 4b (H10): la respuesta formal con su propia plantilla («Respuesta formal», otro tipo y otra aprobación) y el PDF; (H16) la encuesta
/// por la suya, a la conversación de WhatsApp del ticket.
/// </summary>
internal sealed class SupportReplyChannels(
    ISupportReplyOutbound outbound,
    IMessagingConnectionDirectory connections,
    ISupportReplyTemplateReadiness readiness,
    ISupportFormalReplyTemplateReadiness formalReadiness,
    ISupportSurveyTemplateReadiness surveyReadiness) : ISupportReplyChannels
{
    private const string ActiveStatus = "Active";

    // La conexión está operativa si existe en el tenant y está Active (el mismo estado que exige el envío para resolver el remitente).
    public async Task<SupportThreadStatus?> FindThreadAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken)
    {
        if (await outbound.FindThreadAsync(tenantId, conversationId, cancellationToken) is not { } thread)
        {
            return null;
        }

        var operational = (await connections.ListAllAsync(tenantId, cancellationToken))
            .Any(connection => connection.Id == thread.ConnectionId && connection.Status == ActiveStatus);
        return new SupportThreadStatus(
            thread.ConversationId, thread.Channel, thread.Blocked, thread.WindowClosesAt, thread.ConnectionId, operational);
    }

    public Task<IReadOnlyList<SupportConnectionOption>> ListTemplateConnectionsAsync(
        Guid tenantId, CancellationToken cancellationToken) =>
        ListApprovedAsync(tenantId, readiness.FindApprovedAsync, cancellationToken);

    public async Task<bool> IsTemplateApprovedAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        await readiness.FindApprovedAsync(tenantId, connectionId, cancellationToken) is not null;

    public Task<IReadOnlyList<SupportConnectionOption>> ListFormalTemplateConnectionsAsync(
        Guid tenantId, CancellationToken cancellationToken) =>
        ListApprovedAsync(tenantId, formalReadiness.FindApprovedAsync, cancellationToken);

    public async Task<bool> IsFormalTemplateApprovedAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        await formalReadiness.FindApprovedAsync(tenantId, connectionId, cancellationToken) is not null;

    public async Task<SupportChannelSendResult> SendThreadDocumentAsync(
        SupportChannelThreadDocumentSend send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(send);
        return Translate(await outbound.SendThreadDocumentAsync(
            new SupportThreadDocumentSend(
                send.TenantId, send.ConversationId, send.ClientId, send.DocumentClientId, send.AuthorMemberId, send.Text, send.Document,
                send.FileName),
            cancellationToken));
    }

    public async Task<SupportChannelSendResult> SendFormalTemplateAsync(
        SupportChannelFormalTemplateSend send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(send);
        try
        {
            return Translate(await outbound.SendFormalTemplateAsync(
                new SupportFormalTemplateSend(
                    send.TenantId, send.ConversationId, send.ConnectionId, send.WaId, send.CustomerId, send.RecipientName, send.ClientId,
                    send.AuthorMemberId, send.TicketNumber, send.Text, send.Document, send.FileName),
                cancellationToken));
        }
        // Como la plantilla de «Aviso de respuesta»: abrir la conversación chocó con un cliente borrado y no se envió nada.
        catch (ResourceNotFoundException exception) when (exception.Code == MessagingErrorCodes.CustomerNotFound)
        {
            return new SupportChannelSendResult.Rejected(SupportChannelReasons.CustomerNotFound);
        }
    }

    public async Task<bool> IsSurveyTemplateApprovedAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        await surveyReadiness.FindApprovedAsync(tenantId, connectionId, cancellationToken) is not null;

    public async Task<SupportChannelSendResult> SendSurveyTemplateAsync(
        SupportChannelSurveyTemplateSend send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(send);
        return Translate(await outbound.SendSurveyTemplateAsync(
            new SupportSurveyTemplateSend(
                send.TenantId, send.ConversationId, send.ClientId, send.AuthorMemberId, send.RecipientName, send.TicketNumber),
            cancellationToken));
    }

    // Las conexiones de WhatsApp activas del tenant con la plantilla de ese tipo aprobada, por nombre (el orden de ListActiveAsync).
    private async Task<IReadOnlyList<SupportConnectionOption>> ListApprovedAsync(
        Guid tenantId,
        Func<Guid, Guid, CancellationToken, Task<ApprovedTemplate?>> findApproved,
        CancellationToken cancellationToken)
    {
        var options = new List<SupportConnectionOption>();
        foreach (var connection in await connections.ListActiveAsync(tenantId, cancellationToken))
        {
            if (connection.Channel == nameof(ConversationChannel.WhatsApp)
                && await findApproved(tenantId, connection.Id, cancellationToken) is not null)
            {
                options.Add(new SupportConnectionOption(connection.Id, connection.Name));
            }
        }

        return options;
    }

    public async Task<SupportChannelSendResult> SendThreadAsync(SupportChannelThreadSend send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(send);
        return Translate(await outbound.SendThreadAsync(
            new SupportThreadReplySend(
                send.TenantId, send.ConversationId, send.ClientId, send.AuthorMemberId, send.Text, send.UploadId, send.FileName,
                AutomaticOf(send.Purpose)),
            cancellationToken));
    }

    // Tarjeta as2US1vM: el propósito de Soporte pasa a la marca que guarda Mensajería en details; la respuesta del asesor no lleva marca.
    private static OutboundAutomaticKind? AutomaticOf(SupportThreadSendPurpose purpose) => purpose switch
    {
        SupportThreadSendPurpose.Reply => null,
        SupportThreadSendPurpose.Opening => OutboundAutomaticKind.SupportOpening,
        SupportThreadSendPurpose.SurveyCommentPrompt => OutboundAutomaticKind.SupportSurveyPrompt,
        _ => throw new InvalidOperationException($"Unknown support thread send purpose '{purpose}'."),
    };

    public async Task<SupportChannelSendResult> SendTemplateAsync(SupportChannelTemplateSend send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(send);
        try
        {
            return Translate(await outbound.SendTemplateAsync(
                new SupportTemplateReplySend(
                    send.TenantId, send.ConversationId, send.ConnectionId, send.WaId, send.CustomerId, send.RecipientName, send.ClientId,
                    send.AuthorMemberId, send.TicketNumber, send.Text),
                cancellationToken));
        }
        // Abrir la conversación de un número con el cliente del ticket ya borrado (ConversationOpener): no se envió nada.
        catch (ResourceNotFoundException exception) when (exception.Code == MessagingErrorCodes.CustomerNotFound)
        {
            return new SupportChannelSendResult.Rejected(SupportChannelReasons.CustomerNotFound);
        }
    }

    private static SupportChannelSendResult Translate(SupportReplySendResult result) => result switch
    {
        SupportReplySendResult.Sent sent => new SupportChannelSendResult.Sent(sent.MessageId, sent.ConversationId, sent.DocumentMessageId),
        SupportReplySendResult.Rejected rejected => new SupportChannelSendResult.Rejected(rejected.Reason),
        SupportReplySendResult.Failed failed => new SupportChannelSendResult.Failed(failed.MessageId, failed.Code),
        _ => throw new InvalidOperationException($"Unknown support reply result '{result.GetType().Name}'."),
    };
}
