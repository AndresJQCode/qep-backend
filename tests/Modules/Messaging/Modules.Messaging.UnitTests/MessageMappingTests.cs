using Modules.Messaging.Application;
using Modules.Messaging.Domain;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-10-10 §5.1: un evento sale System/Event/Delivered con <c>event</c> lleno y lo demás en null; sus
/// miembros con nombre o «Miembro eliminado»; <c>replyTo.preview</c> es el texto o la leyenda recortado a 200, y
/// <c>replyTo</c> es null si QEP no tiene el citado.</summary>
public sealed class MessageMappingTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid Andres = Guid.CreateVersion7();
    private static readonly Guid Gone = Guid.CreateVersion7();
    private static readonly IReadOnlyDictionary<Guid, string> Names = new Dictionary<Guid, string> { [Andres] = "Andrés" };
    private static readonly IReadOnlyDictionary<Guid, ReplyTargetRow> NoTargets = new Dictionary<Guid, ReplyTargetRow>();

    private static MessageRow Row(MessageDirection direction, MessageKind kind, string? text = null, string? details = null, Guid? replyTo = null, bool imported = false) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), direction, kind, text, null, details, MessageStatus.Delivered, null,
            DateTimeOffset.UnixEpoch, null, null, null, replyTo, Imported: imported);

    [Fact]
    public void RetryDisabledTravelsInTheDto()
    {
        var row = Row(MessageDirection.Outbound, MessageKind.Text, "hola") with { Status = MessageStatus.Failed, RetryDisabled = true };

        Assert.True(MessageMapping.ToDto(row, TenantId, Names, NoTargets).RetryDisabled);
        Assert.False(MessageMapping.ToDto(row with { RetryDisabled = false }, TenantId, Names, NoTargets).RetryDisabled);
    }

    [Fact]
    public void AMediaCarriesItsStoredSizeAndNullWhenUnknown()
    {
        var row = Row(MessageDirection.Inbound, MessageKind.Document) with
        {
            Caption = "Factura de mayo",
            Media = new MessageMediaRow("application/pdf", "Factura_10233.pdf", null, 225280),
        };

        var known = MessageMapping.ToDto(row, TenantId, Names, NoTargets).Media!;
        var unknown = MessageMapping.ToDto(row with { Media = row.Media! with { SizeBytes = null } }, TenantId, Names, NoTargets).Media!;

        Assert.Equal(225280L, known.SizeBytes);
        Assert.Null(unknown.SizeBytes);
        foreach (var media in new[] { known, unknown })
        {
            Assert.Equal(MessageMapping.MediaUrl(TenantId, row.Id), media.Url);
            Assert.Equal(("application/pdf", "Factura_10233.pdf", "Factura de mayo"), (media.MimeType, media.FileName, media.Caption));
        }
    }

    [Fact]
    public void AnEventCarriesItsMembersAndNothingElse()
    {
        var details = ConversationEventJson.Serialize(new ConversationEvent(ConversationEventType.Transferred, Actor: Andres, Target: Gone));

        var dto = MessageMapping.ToDto(Row(MessageDirection.System, MessageKind.Event, details: details), TenantId, Names, NoTargets);

        Assert.Equal(("System", "Event", "Delivered"), (dto.Direction, dto.Kind, dto.Status));
        Assert.Equal(new MessageEventDto("Transferred", new MemberRefDto(Andres, "Andrés"), new MemberRefDto(Gone, MessageMapping.DeletedMemberName), null), dto.Event);
        Assert.Null(dto.Text);
        Assert.Null(dto.Media);
        Assert.Null(dto.Location);
        Assert.Null(dto.SentBy);
        Assert.Null(dto.ReplyTo);
    }

    [Fact]
    public void AMessageThatIsNotAnEventHasNoEvent() =>
        Assert.Null(MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Text, "hola"), TenantId, Names, NoTargets).Event);

    [Fact]
    public void TheMemberIdsOfAPageIncludeEventMembers()
    {
        var details = ConversationEventJson.Serialize(new ConversationEvent(ConversationEventType.Taken, Actor: Andres, Previous: Gone));

        var ids = MessageMapping.MemberIdsOf([Row(MessageDirection.System, MessageKind.Event, details: details)]);

        Assert.Equal(new[] { Andres, Gone }.Order(), ids.Order());
    }

    [Fact]
    public void TheReplyPreviewIsTheTextOrCaptionCutTo200()
    {
        var quoted = Guid.CreateVersion7();
        var targets = new Dictionary<Guid, ReplyTargetRow>
        {
            [quoted] = new(quoted, Guid.CreateVersion7(), MessageDirection.Outbound, MessageKind.Image, null, new string('a', 300), "wamid.q"),
        };

        var dto = MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Text, "sí", replyTo: quoted), TenantId, Names, targets);

        Assert.Equal(new ReplyToDto(quoted, "Outbound", "Image", new string('a', 200)), dto.ReplyTo);
    }

    [Fact]
    public void AReplyToAMessageQepDoesNotHaveIsNull() =>
        Assert.Null(MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Text, "sí", replyTo: Guid.CreateVersion7()), TenantId, Names, NoTargets).ReplyTo);

    // Los details de un Unsupported son los que escribe la ingesta: el type de Meta y sus errors tal cual.
    private static string UnsupportedDetails(int code) =>
        $$$"""{"type":"unsupported","errors":[{"code":{{{code}}},"title":"x","message":"x","error_data":{"details":"x"}}]}""";

    [Theory]
    [InlineData(131060, "WhatsApp no entregó el contenido de este mensaje. Pídele a la persona que lo envíe de nuevo.")]
    [InlineData(131051, "WhatsApp no admite este tipo de mensaje. Pídele a la persona que lo envíe como texto, imagen o documento.")]
    public void AnUnsupportedMessageWithAKnownMetaCodeCarriesItsReason(int code, string expected) =>
        Assert.Equal(expected, MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Unsupported, details: UnsupportedDetails(code)), TenantId, Names, NoTargets).UnsupportedReason);

    [Theory]
    [InlineData(131051, true, "Este mensaje no se pudo importar del historial: WhatsApp no entrega este tipo. Puedes verlo en el celular.")]
    [InlineData(131051, false, "WhatsApp no admite este tipo de mensaje. Pídele a la persona que lo envíe como texto, imagen o documento.")]
    [InlineData(131060, true, "WhatsApp no entregó el contenido de este mensaje. Pídele a la persona que lo envíe de nuevo.")]
    public void AnImportedUnsupportedMessageDoesNotAskThePersonToResend(int code, bool imported, string expected) =>
        Assert.Equal(expected, MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Unsupported, details: UnsupportedDetails(code), imported: imported), TenantId, Names, NoTargets).UnsupportedReason);

    // Así quedó en messaging.messages el borrado del contacto (type "revoke" de Meta, 2026-11-23): sin errors.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMessageTheContactDeletedSaysSo(bool imported) =>
        Assert.Equal(
            "Se eliminó este mensaje.",
            MessageMapping.ToDto(
                Row(MessageDirection.Inbound, MessageKind.Unsupported, details: """{"type": "revoke", "errors": null}""", imported: imported),
                TenantId, Names, NoTargets).UnsupportedReason);

    // Sin motivo conocido la burbuja dibuja la etiqueta del kind, que ya existe en el frontend.
    [Theory]
    [InlineData("""{"type":"unsupported","errors":[{"code":999999}]}""")]
    [InlineData("""{"type":"order","errors":null}""")]
    [InlineData("""{"type":"unsupported","errors":[{"code":"131060"}]}""")]
    [InlineData("no es json")]
    [InlineData(null)]
    public void AnUnsupportedMessageWithoutAKnownCodeHasNoReason(string? details) =>
        Assert.Null(MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Unsupported, details: details), TenantId, Names, NoTargets).UnsupportedReason);

    [Fact]
    public void OnlyAnUnsupportedMessageHasAReason() =>
        Assert.Null(MessageMapping.ToDto(Row(MessageDirection.Inbound, MessageKind.Location, details: UnsupportedDetails(131060)), TenantId, Names, NoTargets).UnsupportedReason);

    private static readonly Guid CustomerA = Guid.CreateVersion7();
    private static readonly Guid CustomerB = Guid.CreateVersion7();
    private static readonly Dictionary<Guid, CustomerRefDto> CustomerRefs = new()
    {
        [CustomerA] = new(CustomerA, "LUIS ALBERTO MARULANDA GONZALEZ", true),
        [CustomerB] = new(CustomerB, "ZIBA TIENDA MULTIMARCA S.A.S.", true),
    };

    private static MessageRow CustomerChangedRow() =>
        Row(MessageDirection.System, MessageKind.Event, details: ConversationEventJson.Serialize(
            new ConversationEvent(ConversationEventType.CustomerChanged, Actor: Andres, CustomerId: CustomerB, PreviousCustomerId: CustomerA)));

    [Fact]
    public void CustomerChangedCarriesBothCustomerNamesAndNoMemberInPreviousOrTarget()
    {
        var dto = MessageMapping.ToDto(CustomerChangedRow(), TenantId, Names, NoTargets, customerRefs: CustomerRefs);

        Assert.Equal(
            new MessageEventDto(
                "CustomerChanged", new MemberRefDto(Andres, "Andrés"), null, null,
                TargetCustomer: new EventCustomerRefDto(CustomerB, "ZIBA TIENDA MULTIMARCA S.A.S."),
                PreviousCustomer: new EventCustomerRefDto(CustomerA, "LUIS ALBERTO MARULANDA GONZALEZ")),
            dto.Event);
    }

    [Fact]
    public void AnUnknownCustomerLeavesTheRefNull()
    {
        var refs = new Dictionary<Guid, CustomerRefDto> { [CustomerB] = CustomerRefs[CustomerB] };

        var dto = MessageMapping.ToDto(CustomerChangedRow(), TenantId, Names, NoTargets, customerRefs: refs);

        Assert.Null(dto.Event!.PreviousCustomer);
        Assert.Equal(CustomerB, dto.Event.TargetCustomer!.Id);
        Assert.Null(MessageMapping.ToDto(CustomerChangedRow(), TenantId, Names, NoTargets).Event!.TargetCustomer);
    }

    [Fact]
    public void TheWireShapeIsTheContract()
    {
        var dto = MessageMapping.ToDto(CustomerChangedRow(), TenantId, Names, NoTargets, customerRefs: CustomerRefs);

        using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(dto.Event, System.Text.Json.JsonSerializerOptions.Web));
        var root = json.RootElement;

        Assert.Equal("ZIBA TIENDA MULTIMARCA S.A.S.", root.GetProperty("targetCustomer").GetProperty("name").GetString());
        Assert.Equal(CustomerB, root.GetProperty("targetCustomer").GetProperty("id").GetGuid());
        Assert.Equal(CustomerA, root.GetProperty("previousCustomer").GetProperty("id").GetGuid());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, root.GetProperty("target").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, root.GetProperty("previous").ValueKind);
        Assert.Equal("Andrés", root.GetProperty("actor").GetProperty("displayName").GetString());
    }

    private static readonly Guid Bot = Guid.CreateVersion7();
    private static readonly Dictionary<Guid, string> ChatbotNames = new() { [Bot] = "Ventas" };

    private static MessageRow BotResolvedRow() =>
        Row(MessageDirection.System, MessageKind.Event, details: ConversationEventJson.Serialize(
            new ConversationEvent(ConversationEventType.Resolved, Actor: null, ChatbotId: Bot)));

    // El bloque «Resolver» del chatbot: sin actor (no es una membresía), con el chatbot nombrado como SentByChatbot.
    [Fact]
    public void AResolvedByTheBotCarriesTheChatbotAndNoActor()
    {
        var dto = MessageMapping.ToDto(BotResolvedRow(), TenantId, Names, NoTargets, chatbotNames: ChatbotNames);

        Assert.Equal(new MessageEventDto("Resolved", null, null, null, Chatbot: new ChatbotRefDto(Bot, "Ventas")), dto.Event);
    }

    [Fact]
    public void AChatbotThatNoLongerExistsSignsWithTheDeletedName() =>
        Assert.Equal(
            new ChatbotRefDto(Bot, MessageMapping.DeletedChatbotName),
            MessageMapping.ToDto(BotResolvedRow(), TenantId, Names, NoTargets).Event!.Chatbot);

    // Spec 2026-11-17 adenda D-5: la foto del nombre gana sobre el de hoy; sin foto, el de hoy o el de borrado.
    [Fact]
    public void AReturnFromTheAgentCarriesChatbotAgentAndOutput()
    {
        var agent = Guid.CreateVersion7();
        var row = Row(MessageDirection.System, MessageKind.Event, details: ConversationEventJson.Serialize(new ConversationEvent(
            ConversationEventType.AutomationReturned, ChatbotId: Bot, ChatbotName: "Ventas (antes)", AgentId: agent, AgentName: "Asesor IA",
            Output: "human")));
        var withoutSnapshot = Row(MessageDirection.System, MessageKind.Event, details: ConversationEventJson.Serialize(new ConversationEvent(
            ConversationEventType.AutomationDelegated, ChatbotId: Bot, AgentId: agent)));

        var returned = MessageMapping.ToDto(row, TenantId, Names, NoTargets, chatbotNames: ChatbotNames).Event!;
        var delegated = MessageMapping.ToDto(withoutSnapshot, TenantId, Names, NoTargets, chatbotNames: ChatbotNames).Event!;

        Assert.Equal(
            new MessageEventDto(
                "AutomationReturned", null, null, null, Chatbot: new ChatbotRefDto(Bot, "Ventas (antes)"), Agent: new AgentRefDto(agent, "Asesor IA"),
                Output: "human"),
            returned);
        Assert.Equal(new ChatbotRefDto(Bot, "Ventas"), delegated.Chatbot);
        Assert.Equal(new AgentRefDto(agent, MessageMapping.DeletedAgentName), delegated.Agent);
        Assert.Null(delegated.Output);
    }

    [Fact]
    public void AResolvedByAMemberHasNoChatbot()
    {
        var row = Row(MessageDirection.System, MessageKind.Event, details: ConversationEventJson.Serialize(
            new ConversationEvent(ConversationEventType.Resolved, Actor: Andres)));

        Assert.Null(MessageMapping.ToDto(row, TenantId, Names, NoTargets, chatbotNames: ChatbotNames).Event!.Chatbot);
    }

    // Sin esto la página nunca resuelve el nombre: ChatbotIdsOf sólo miraba a los autores de mensajes.
    [Fact]
    public void TheChatbotIdsOfAPageIncludeEventChatbots()
    {
        var author = Guid.CreateVersion7();
        var sent = Row(MessageDirection.Outbound, MessageKind.Text, "hola") with { SentByChatbotId = author };

        Assert.Equal(new[] { author, Bot }.Order(), MessageMapping.ChatbotIdsOf([sent, BotResolvedRow(), BotResolvedRow()]).Order());
    }

    [Fact]
    public void CustomerIdsAreNeverAskedAsMembers()
    {
        Assert.Equal([Andres], MessageMapping.MemberIdsOf([CustomerChangedRow()]));
        Assert.Equal(new[] { CustomerA, CustomerB }.Order(), MessageMapping.CustomerIdsOf([CustomerChangedRow()]).Order());
    }

    // Spec 2026-10-29 §4.4: un mensaje de agente de IA (sent_by_kind = 3) no tiene miembro; un join al miembro lo perdería en silencio.
    [Fact]
    public void AnAgentMessageIsSignedByTheAgentAndNeverByAMember()
    {
        var agent = Guid.CreateVersion7();
        var row = Row(MessageDirection.Outbound, MessageKind.Text, "hola") with { SentByAgentId = agent };

        var dto = MessageMapping.ToDto(row, TenantId, Names, NoTargets, chatbotNames: new Dictionary<Guid, string> { [agent] = "Sofía" });

        Assert.Equal(new AgentRefDto(agent, "Sofía"), dto.SentByAgent);
        Assert.Null(dto.SentBy);
        Assert.Null(dto.SentByChatbot);
        Assert.Contains(agent, MessageMapping.ChatbotIdsOf([row]));
        Assert.Empty(MessageMapping.MemberIdsOf([row]));
    }

    [Fact]
    public void ADeletedAgentSignsAsAgenteIa()
    {
        var row = Row(MessageDirection.Outbound, MessageKind.Text, "hola") with { SentByAgentId = Guid.CreateVersion7() };

        Assert.Equal(MessageMapping.DeletedAgentName, MessageMapping.ToDto(row, TenantId, Names, NoTargets).SentByAgent!.Name);
    }
}
