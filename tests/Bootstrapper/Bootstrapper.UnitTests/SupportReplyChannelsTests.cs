using Modules.Messaging.Application;
using Modules.Support.Application;

namespace Bootstrapper.UnitTests;

/// <summary>Tarjeta as2US1vM (spec 2026-12-03 § 4.3): el adaptador traduce el propósito del envío de Soporte al tipo automático de
/// Mensajería, que es lo que queda en <c>details</c> y saca el texto del reporte. La respuesta del asesor no lleva marca.</summary>
public sealed class SupportReplyChannelsTests
{
    [Theory]
    [InlineData(SupportThreadSendPurpose.Reply, null)]
    [InlineData(SupportThreadSendPurpose.Opening, OutboundAutomaticKind.SupportOpening)]
    [InlineData(SupportThreadSendPurpose.SurveyCommentPrompt, OutboundAutomaticKind.SupportSurveyPrompt)]
    public async Task ThePurposeOfAThreadSendBecomesItsAutomaticKind(SupportThreadSendPurpose purpose, OutboundAutomaticKind? expected)
    {
        var outbound = new CapturingOutbound();
        var channels = new SupportReplyChannels(outbound, null!, null!, null!, null!);
        var send = new SupportChannelThreadSend(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Hola", UploadId: null, Purpose: purpose);

        await channels.SendThreadAsync(send, CancellationToken.None);

        var sent = Assert.Single(outbound.ThreadSends);
        Assert.Equal(expected, sent.Automatic);
        Assert.Equal((send.TenantId, send.ConversationId, send.ClientId, send.AuthorMemberId, send.Text),
            (sent.TenantId, sent.ConversationId, sent.ClientId, sent.AuthorMemberId, sent.Text));
    }

    [Fact]
    public async Task AnUnknownPurposeThrows()
    {
        var channels = new SupportReplyChannels(new CapturingOutbound(), null!, null!, null!, null!);
        var send = new SupportChannelThreadSend(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Hola", UploadId: null,
            Purpose: (SupportThreadSendPurpose)99);

        await Assert.ThrowsAsync<InvalidOperationException>(() => channels.SendThreadAsync(send, CancellationToken.None));
    }

    private sealed class CapturingOutbound : ISupportReplyOutbound
    {
        public List<SupportThreadReplySend> ThreadSends { get; } = [];

        public Task<SupportReplySendResult> SendThreadAsync(SupportThreadReplySend send, CancellationToken ct)
        {
            ThreadSends.Add(send);
            return Task.FromResult<SupportReplySendResult>(new SupportReplySendResult.Sent(Guid.CreateVersion7(), send.ConversationId));
        }

        public Task<SupportThreadState?> FindThreadAsync(Guid tenantId, Guid conversationId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SupportReplySendResult> SendTemplateAsync(SupportTemplateReplySend send, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SupportReplySendResult> SendThreadDocumentAsync(SupportThreadDocumentSend send, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SupportReplySendResult> SendFormalTemplateAsync(SupportFormalTemplateSend send, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SupportReplySendResult> SendSurveyTemplateAsync(SupportSurveyTemplateSend send, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
