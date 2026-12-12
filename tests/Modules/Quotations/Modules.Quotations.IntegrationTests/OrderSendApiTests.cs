using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>POST /orders/{orderId}/send</c>: «Enviar el pedido por WhatsApp». El host de pruebas no llama a
/// Zenvia: el canal y el sender son dobles del harness (<see cref="RecordingWhatsAppChannelDirectory"/>,
/// <see cref="RecordingWhatsAppSender"/>, plan 2026-10-21); el PDF lo dibuja el doble del harness
/// (<see cref="StubPdfRenderer"/>) y la copia pública la publica <c>StubPdfStorage</c>, como en el
/// envío de la cotización.
/// </summary>
public sealed class OrderSendApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static string SendUrl(Guid tenantId, Guid orderId) =>
        $"/api/v1/tenants/{tenantId}/orders/{orderId}/send";

    private static string ConvertUrl(Guid tenantId, Guid quotationId) =>
        $"{QuotationsUrl(tenantId)}/{quotationId}/order";

    private static readonly string[] CancellerPermissions =
        [.. ManagerPermissions, OrdersPermissions.OrderCancel];

    // La pantalla repinta el historial con la respuesta: el detalle entero, con la entrada nueva. El
    // nombre del evento viaja tal cual (`Sent`), como el resto del historial.
    [Fact]
    public async Task SendAnswersTheDetailWithASentHistoryEntry()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest("Customer"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using (var json = JsonDocument.Parse(body))
        {
            var sent = json.RootElement.GetProperty("history").EnumerateArray()
                .Single(entry => entry.GetProperty("eventType").GetString() == "Sent");
            Assert.Equal("Enviado por WhatsApp al cliente.", sent.GetProperty("details").GetString());
            Assert.Equal(JsonValueKind.String, sent.GetProperty("memberName").ValueKind);
            Assert.Equal(order.Id, json.RootElement.GetProperty("order").GetProperty("id").GetGuid());
        }

        // El documento que salió es el del pedido, del mismo layout que la cotización.
        var document = factory.PdfRenderer.LastDocument;
        Assert.NotNull(document);
        Assert.Equal((QuotationPdfKind.Order, order.OrderNumber), (document.Kind, document.QuotationNumber));
        Assert.Null(document.ValidUntil);

        // Enviar no toca el pedido: misma versión, mismo estado.
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"/api/v1/tenants/{tenantId}/orders/{order.Id}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Equal((order.Version, order.Status), (detail.Order.Version, detail.Order.Status));
        Assert.Contains(detail.History, entry => entry.EventType == "Sent");

        var actions = (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1")).Select(ActionOf);
        Assert.Contains("quotation.order.sent", actions);
    }

    // Spec 2026-12-11 CA2: el segundo «Enviar» llega mientras el primero está en curso. Enviar no sube la versión del pedido, así que
    // antes no chocaba al guardar: salían dos mensajes y quedaban dos entradas `Sent`.
    [Fact]
    public async Task TwoSendsAtOnceDeliverOneMessageAndTheSecondIs409()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        var reached = factory.WhatsAppSender.HoldSends();
        Task<HttpResponseMessage>? first = null;

        try
        {
            first = client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);
            await reached.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

            var second = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains(
                "order.send.in_progress", await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            factory.WhatsAppSender.ReleaseSends();
        }

        var firstResponse = await first;
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        // El pedido nació de una cotización enviada: ese primer mensaje es de la cotización, no del pedido.
        Assert.Single(factory.WhatsAppSender.Messages, message => message.DocumentNumber == order.OrderNumber);
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"/api/v1/tenants/{tenantId}/orders/{order.Id}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Single(detail.History, entry => entry.EventType == "Sent");
    }

    // CA3: un envío que falló no deja el lease: la persona reintenta y sale de inmediato.
    [Fact]
    public async Task AFailedSendDoesNotBlockTheNextOne()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        factory.WhatsAppSender.Failure = new InvalidOperationException("The provider is down.");

        var failed = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);
        factory.WhatsAppSender.Failure = null;
        var retried = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.Single(factory.WhatsAppSender.Messages, message => message.DocumentNumber == order.OrderNumber);
    }

    // Spec 2026-10-23 D-R3: el documento y el mensaje de WhatsApp salen con el formato numérico del tenant.
    [Fact]
    public async Task TheOrderDocumentAndMessageUseTheTenantSeparators()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        await SetTenantRegionalFormatAsync(factory, tenantId, numberFormat: "1,234.56");

        var response = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest("Customer"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = factory.PdfRenderer.LastDocument;
        Assert.NotNull(document);
        Assert.Equal((",", "."), (document.ThousandsSeparator, document.DecimalSeparator));
        Assert.Equal("1,234.56", factory.WhatsAppSender.LastNumberFormat);
    }

    // Spec 2026-12-11 criterios 2, 4 y 5: con `qcode-pdf` inalcanzable (adaptador y cliente reales, sólo el borde falso) el envío
    // es un 502 con el código del PDF —no `order.send.failed`—, sin el host interno, y no sale nada por WhatsApp.
    [Fact]
    public async Task AnUnreachableQCodePdfIs502RenderFailedNotSendFailed()
    {
        // Host propio, fuera del pool: la prueba deriva el host y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var seeding = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var handler = QCodePdfStubHandler.Throwing(new HttpRequestException(
            "No connection could be made because the target machine actively refused it. (pdf.internal.svc:8080)"));
        using var host = QuotationPdfExportApiTests.WithRealQCodePdf(seeding, handler);
        var (tenantId, ownerUserId, seedClient) = await RegisterTenantAsync(seeding, ManagerPermissions);
        using var _ = seedClient;
        var order = await CreateOrderAsync(seedClient, seeding, tenantId);
        var messagesBefore = seeding.WhatsAppSender.Messages.Count;
        using var client = QuotationPdfExportApiTests.ClientFor(host, ownerUserId, tenantId, ManagerPermissions);
        var body = new SendOrderRequest("Customer");
        using var request = new HttpRequestMessage(HttpMethod.Post, SendUrl(tenantId, order.Id))
        {
            Content = JsonContent.Create(body),
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Pedidos_envio_qcode_caido_502.json", request, body, response);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var problem = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("quotation.pdf.render_failed", problem.GetProperty("code").GetString());
        Assert.Equal("qcode-pdf could not be reached.", problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("pdf.internal.svc", text, StringComparison.Ordinal);
        Assert.Equal(messagesBefore, seeding.WhatsAppSender.Messages.Count);
    }

    // La lección de `SendWorksWithoutABody` en la cotización: un cuerpo inferido como requerido mata el
    // envío con 500. Sin cuerpo va al cliente.
    [Fact]
    public async Task SendWorksWithoutABody()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);

        var response = await client.PostAsync(
            SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Contains(detail.History, entry => entry.EventType == "Sent");
    }

    [Fact]
    public async Task SendingACancelledOrderIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, CancellerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        (await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders/{order.Id}/cancel",
            new CancelOrderRequest("El cliente desistió"),
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var response = await client.PostAsync(
            SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);

        await AssertDomainRejectionAsync(response, "order.order.already_cancelled");
    }

    [Fact]
    public async Task SendingToBillingWithoutABillingPartyIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);

        var billing = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest("Billing"), TestContext.Current.CancellationToken);
        var invalid = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest("Whoever"), TestContext.Current.CancellationToken);

        await AssertDomainRejectionAsync(billing, "order.order.billing_phone_missing");
        await AssertDomainRejectionAsync(invalid, "order.order.recipient_invalid");
    }

    // La política del endpoint: sin `quotations.order.manage` no se envía, aunque se pueda leer el pedido.
    [Fact]
    public async Task SendingWithoutTheManagePermissionIsForbidden()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        using var reader = CreateClient(
            factory,
            ownerUserId.ToString(),
            tenantId.ToString(),
            [.. ManagerPermissions.Where(permission => permission != OrdersPermissions.OrderManage)]);

        var response = await reader.PostAsync(
            SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"/api/v1/tenants/{tenantId}/orders/{order.Id}", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.DoesNotContain(detail.History, entry => entry.EventType == "Sent");
    }

    [Fact]
    public async Task SendingAnUnknownOrderIsNotFound()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;

        var response = await client.PostAsync(
            SendUrl(tenantId, Guid.CreateVersion7()), content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("order.order.not_found", body, StringComparison.Ordinal);
    }

    // Plan 2026-10-21 (Zenvia por tenant): sin canal el pedido no sale y su historial no cambia.
    [Fact]
    public async Task OrderSendWithoutChannelResponds422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        // El pedido nace de una cotización enviada: ese envío ya quedó en el sender.
        var order = await CreateOrderAsync(client, factory, tenantId);
        var sentBefore = factory.WhatsAppSender.Sent.Count;
        factory.WhatsAppChannels.Channels.Clear();

        var response = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest("Customer"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("order.whatsapp.no_channel", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(sentBefore, factory.WhatsAppSender.Sent.Count);
    }

    // Spec 2026-11-09 D6 y D7: una Zenvia sin orderTemplateId no está disponible para pedidos; sin otra es no_channel (ya no
    // not_configured), y una Meta sola sale por Meta sin publicar copia pública.
    [Fact]
    public async Task OrderSendWithoutAnOrderTemplateIsNoChannelAndAMetaChannelAloneSends()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        factory.WhatsAppChannels.Channels.Clear();
        factory.WhatsAppChannels.Channels.Add((ZenviaWhatsAppChannel)RecordingWhatsAppChannelDirectory.Default with { OrderTemplateId = null });

        var noChannel = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);
        await AssertDomainRejectionAsync(noChannel, "order.whatsapp.no_channel");

        factory.WhatsAppChannels.Channels.Add(RecordingWhatsAppChannelDirectory.Meta);
        var sentBefore = factory.WhatsAppSender.Sent.Count;
        var response = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = factory.WhatsAppSender.Sent.Skip(sentBefore).Single();
        Assert.Equal((RecordingWhatsAppChannelDirectory.Meta.ConnectionId, order.OrderNumber), (sent.Channel.ConnectionId, sent.DocumentNumber));
    }

    // Spec 2026-11-09 D7 y D8: con dos canales hace falta connectionId (channel_required); uno que no está es channel_unavailable; el
    // elegido se guarda con el envío y el siguiente no pregunta; otro id después es channel_already_set.
    [Fact]
    public async Task OrderSendWithSeveralChannelsAsksRemembersAndThenRefusesAnotherChoice()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        factory.WhatsAppChannels.Channels.Add(RecordingWhatsAppChannelDirectory.Meta);

        var required = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);
        await AssertDomainRejectionAsync(required, "order.whatsapp.channel_required");

        var unavailable = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest(null, Guid.CreateVersion7()), TestContext.Current.CancellationToken);
        await AssertDomainRejectionAsync(unavailable, "order.whatsapp.channel_unavailable");

        var chosen = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest(null, RecordingWhatsAppChannelDirectory.Meta.ConnectionId), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.Equal(RecordingWhatsAppChannelDirectory.Meta.ConnectionId, factory.WhatsAppSender.Sent[^1].Channel.ConnectionId);
        var actions = (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1")).Select(ActionOf);
        Assert.Contains(ChooseWhatsAppChannelHandler.AuditAction, actions);

        // La elección es la misma que la de la cotización: la pantalla de canales ya la reporta.
        var channels = await client.GetFromJsonAsync<JsonElement>(
            $"{QuotationsUrl(tenantId)}/whatsapp-channels?document=order", TestContext.Current.CancellationToken);
        Assert.Equal(RecordingWhatsAppChannelDirectory.Meta.ConnectionId, channels.GetProperty("selectedConnectionId").GetGuid());

        var again = await client.PostAsync(SendUrl(tenantId, order.Id), content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(RecordingWhatsAppChannelDirectory.Meta.ConnectionId, factory.WhatsAppSender.Sent[^1].Channel.ConnectionId);

        var alreadySet = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id), new SendOrderRequest(null, RecordingWhatsAppChannelDirectory.Default.ConnectionId), TestContext.Current.CancellationToken);
        await AssertDomainRejectionAsync(alreadySet, "order.whatsapp.channel_already_set");
    }

    private static async Task<OrderResponse> CreateOrderAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId, Guid? existingClientId = null)
    {
        var clientId = existingClientId ?? await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var response = await client.PostAsJsonAsync(
            ConvertUrl(tenantId, quotation.Id),
            new ConvertQuotationToOrderRequest(null, []),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var detail = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail.Order;
    }

    private static async Task AssertDomainRejectionAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private static string ActionOf(QuotationsOutboxMessage message)
    {
        using var payload = JsonDocument.Parse(message.PayloadJson);
        return payload.RootElement.GetProperty("action").GetString()!;
    }

    // Spec 2026-11-10 §4.6: el destinatario Contact llega al contacto de la empresa del pedido, con su ficha.
    [Fact]
    public async Task SendingToAContactDeliversToThatContact()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var contactId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura Gómez", phone: "311 555 0101");
        await LinkContactAsync(client, tenantId, contactId, companyId);
        var order = await CreateOrderAsync(client, factory, tenantId, companyId);

        var response = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id),
            new SendOrderRequest("Contact", ContactId: contactId),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = factory.WhatsAppSender.Messages[^1];
        Assert.Equal(("311 555 0101", "Laura Gómez", (Guid?)contactId), (message.ToPhone, message.FullName, message.CustomerId));
        var detail = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(TestContext.Current.CancellationToken);
        Assert.Contains(detail!.History, entry => entry.Details == "Enviado por WhatsApp a Laura Gómez.");
    }

    [Fact]
    public async Task AContactOfAnotherClientIs422AndNothingIsSent()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var otherCompanyId = await CreateActiveCustomerAsync(client, tenantId);
        var strangerId = await CreateActiveCustomerAsync(client, tenantId, name: "Pedro Ríos");
        await LinkContactAsync(client, tenantId, strangerId, otherCompanyId);
        var order = await CreateOrderAsync(client, factory, tenantId, companyId);
        var sentBefore = factory.WhatsAppSender.Messages.Count;

        foreach (var contactId in new Guid?[] { strangerId, companyId, Guid.CreateVersion7(), null })
        {
            var response = await client.PostAsJsonAsync(
                SendUrl(tenantId, order.Id),
                new SendOrderRequest("Contact", ContactId: contactId),
                TestContext.Current.CancellationToken);

            await AssertDomainRejectionAsync(response, "order.order.contact_not_of_client");
        }

        Assert.Equal(sentBefore, factory.WhatsAppSender.Messages.Count);
    }

    [Fact]
    public async Task AContactWithoutPhoneIs422RecipientMissing()
    {
        var database = sharedHost.Database;
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var contactId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura Gómez");
        await ClearCustomerPhoneAsync(database.GetConnectionString(), contactId);
        await LinkContactAsync(client, tenantId, contactId, companyId);
        var order = await CreateOrderAsync(client, factory, tenantId, companyId);

        var response = await client.PostAsJsonAsync(
            SendUrl(tenantId, order.Id),
            new SendOrderRequest("Contact", ContactId: contactId),
            TestContext.Current.CancellationToken);

        await AssertDomainRejectionAsync(response, "order.whatsapp.recipient_missing");
    }

    [Fact]
    public async Task TheOrderDetailListsTheClientsContacts()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var contactId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura Gómez", phone: "311 555 0101");
        await LinkContactAsync(client, tenantId, contactId, companyId);
        var order = await CreateOrderAsync(client, factory, tenantId, companyId);

        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"/api/v1/tenants/{tenantId}/orders/{order.Id}", TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        var contact = Assert.Single(detail.ClientContacts);
        Assert.Equal((contactId, "Laura Gómez", "311 555 0101"), (contact.Id, contact.Name, contact.Phone));
    }
}
