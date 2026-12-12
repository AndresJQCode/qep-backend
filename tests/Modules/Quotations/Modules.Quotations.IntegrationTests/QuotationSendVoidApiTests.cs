using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Customers.Application;
using Modules.Quotations.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>US-12 (envío, reutilizando la carga de archivos que Storage ya expone -- sin motor
/// de PDF nuevo en el backend) y US-11 (anulación).</summary>
public sealed class QuotationSendVoidApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    // `PdfFileId` queda en null a proposito desde que el backend genera el documento: era el
    // `FileResource` que subia el navegador. El PDF ahora vive en `quotation_pdfs`.
    [Fact]
    public async Task SendMarksAsSentAndStampsSentAt()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = await response.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(sent);
        Assert.Equal("Sent", sent.Status);
        Assert.NotNull(sent.SentAt);
    }

    // El destinatario viaja en el cuerpo. Esta prueba cubre el cableado endpoint -> handler:
    // pedir el telefono de facturacion en una cotizacion que factura a los datos del cliente
    // tiene que llegar como 422 con codigo, y no mandarse al cliente en silencio.
    [Fact]
    public async Task SendToTheBillingPartyWithoutOneIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenantId, clientId, productId);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(Recipient: "Billing"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains(
            "quotation.quotation.billing_phone_missing", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// **El envio no lleva cuerpo**, que es como lo llama el frontend desde que el backend genera
    /// el PDF.
    ///
    /// Esta prueba existe por un defecto real: el endpoint seguia declarando un
    /// `SendQuotationRequest` requerido que no usaba, asi que un `POST` sin cuerpo moria con
    /// `BadHttpRequestException: Implicit body inferred for parameter "request"` y salia como 500.
    /// Ninguna prueba lo agarro porque **todas** mandaban cuerpo -- justo lo que el cliente real
    /// dejo de hacer.
    /// </summary>
    [Fact]
    public async Task SendWorksWithoutABody()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);

        var response = await client.PostAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = await response.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(sent);
        Assert.Equal("Sent", sent.Status);
    }

    // Sin vigencia la cotización nunca vencería (QuotationExpirationProcessor filtra por
    // ValidUntil != null) y quedaría convertible a pedido para siempre. El dominio lo corta al
    // salir de Draft; acá se verifica que ese código llega al cliente como 422 y no como 500.
    // Aca vivia `SendWithoutAValidityDateIsUnprocessable`. Se elimino en vez de arreglarse:
    // desde 23ae906 `CreateQuotation` le pone vigencia por defecto, asi que por la API no
    // existe una cotizacion sin `ValidUntil` y su 422 quedo inalcanzable. La invariante sigue
    // viva en `EnsureSendable` y cubierta por `QuotationTests` a nivel de dominio.
    //
    // Enviar exige estado, vigencia y, desde impuestos por tipo (spec §7.7), cuenta de cobro: sin empresa no hay país
    // y no se sabe qué retenciones aplican (QuotationWithholdingsApiTests.SendWithoutCompanyIs422). Productos y forma
    // de pago son de `EnsureConvertibleToOrder`, y se prueban contra ese endpoint.

    // Reemplaza a `SendWithAnUnknownFileIsUnprocessable`, que dejo de tener sentido: enviar ya
    // no recibe un archivo. Lo que esta prueba fija es la compatibilidad -- el frontend todavia
    // manda `pdfFileId` y el backend tiene que ignorarlo, no rechazarlo, o el envio se rompe en
    // cuanto esto se despliega y antes de que el frontend se actualice.
    [Fact]
    public async Task SendIgnoresAPdfFileIdSentByAnOlderFrontend()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(Guid.NewGuid()),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Antes afirmaba lo contrario ("solo Draft puede pasar a Sent"). `Quotation.Send` acepta
    // Sent a proposito --reenviar es el mismo hecho para el agregado, con `SentAt` nuevo-- y el
    // frontend ofrece "Reenviar" desde 0fe2426. Lo que distingue un reenvio de un primer envio
    // es la entrada de historial, no el estado.
    [Fact]
    public async Task SendingAnAlreadySentQuotationResendsIt()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenantId, clientId, productId);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var resent = await response.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(resent);
        Assert.Equal("Sent", resent.Status);
        Assert.NotNull(resent.SentAt);
    }

    // Spec 2026-12-11 CA1: el segundo «Enviar» llega mientras el primero está en curso (el freno del doble lo deja dentro del envío).
    // Antes salían dos mensajes y el segundo fallaba al guardar con un 422 que no explicaba nada.
    [Fact]
    public async Task TwoSendsAtOnceDeliverOneMessageAndTheSecondIs409()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);
        var url = $"{QuotationsUrl(tenantId)}/{quotation.Id}/send";
        var reached = factory.WhatsAppSender.HoldSends();
        Task<HttpResponseMessage>? first = null;

        try
        {
            first = client.PostAsync(url, content: null, TestContext.Current.CancellationToken);
            await reached.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

            var second = await client.PostAsync(url, content: null, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains(
                "quotation.send.in_progress", await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            factory.WhatsAppSender.ReleaseSends();
        }

        var firstResponse = await first;
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Single(factory.WhatsAppSender.Messages);
    }

    // CA3: un envío que falló no deja el lease: la persona reintenta y sale de inmediato.
    [Fact]
    public async Task AFailedSendDoesNotBlockTheNextOne()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);
        var url = $"{QuotationsUrl(tenantId)}/{quotation.Id}/send";
        factory.WhatsAppSender.Failure = new InvalidOperationException("The provider is down.");

        var failed = await client.PostAsync(url, content: null, TestContext.Current.CancellationToken);
        factory.WhatsAppSender.Failure = null;
        var retried = await client.PostAsync(url, content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.Single(factory.WhatsAppSender.Messages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VoidWorksFromDraftOrSent(bool sendFirst)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);
        if (sendFirst)
        {
            var pdfFileId = await CreateAvailablePdfFileAsync(client, factory, tenantId);
            await client.PostAsJsonAsync(
                $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
                new SendQuotationRequest(pdfFileId),
                TestContext.Current.CancellationToken);
        }

        var response = await client.PostAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/void",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var voided = await response.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(voided);
        Assert.Equal("Voided", voided.Status);
    }

    [Fact]
    public async Task VoidingAnAlreadyVoidedQuotationIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateQuotationAsync(client, tenantId, clientId);
        await client.PostAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/void",
            content: null,
            TestContext.Current.CancellationToken);

        var response = await client.PostAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/void",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    // US-11: una cotización anulada "queda de sólo lectura".
    [Fact]
    public async Task EditingAVoidedQuotationIsUnprocessable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var quotation = await CreateQuotationAsync(client, tenantId, clientId);
        await client.PostAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/void",
            content: null,
            TestContext.Current.CancellationToken);

        // Version arbitraria: QuotationEditable.Ensure corre antes que el chequeo de
        // concurrencia, asi que una cotizacion anulada se rechaza sin llegar a mirar el If-Match.
        using var request = new HttpRequestMessage(
            HttpMethod.Put, $"{QuotationsUrl(tenantId)}/{quotation.Id}")
        {
            Content = JsonContent.Create(new SaveQuotationRequest(null, "Efectivo", null, null, null, [])),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{quotation.Version}\"");
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    // US-10: editar en Sent sigue permitido -- sólo Voided/Expired bloquean.
    [Fact]
    public async Task AddingAnItemToASentQuotationIsAllowed()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, clientId);
        var pdfFileId = await CreateAvailablePdfFileAsync(client, factory, tenantId);
        await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(pdfFileId),
            TestContext.Current.CancellationToken);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/items",
            new AddQuotationItemRequest(productId, 1m),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task VoidForAnotherTenantIsForbidden()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, owner) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = owner;
        var clientId = await CreateActiveCustomerAsync(owner, tenantId);
        var quotation = await CreateQuotationAsync(owner, tenantId, clientId);

        var (_, _, otherOwner) = await RegisterTenantAsync(
            factory, QuotationsPermissions.QuotationManage);
        using var __ = otherOwner;

        var response = await otherOwner.PostAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/void",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Las extensiones de ProblemDetails llegan aplanadas en la raíz
    /// (ApiExceptionHandler).</summary>
    private sealed record ProblemPayload(string Code);

    // Spec 2026-11-10 §4.6: el destinatario Contact llega al contacto de la empresa, con su teléfono, su nombre y su ficha.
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
        var quotation = await CreateSendableQuotationAsync(client, tenantId, companyId);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(Recipient: "Contact", ContactId: contactId),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = Assert.Single(factory.WhatsAppSender.Messages);
        Assert.Equal(("311 555 0101", "Laura Gómez", (Guid?)contactId), (message.ToPhone, message.FullName, message.CustomerId));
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
        var quotation = await CreateSendableQuotationAsync(client, tenantId, companyId);

        foreach (var contactId in new Guid?[] { strangerId, companyId, Guid.CreateVersion7(), null })
        {
            var response = await client.PostAsJsonAsync(
                $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
                new SendQuotationRequest(Recipient: "Contact", ContactId: contactId),
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains(
                "quotation.quotation.contact_not_of_client",
                await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        Assert.Empty(factory.WhatsAppSender.Messages);
        // Rechazado antes de intentar el envío: tampoco deja una línea «SendFailed» en el historial.
        var history = await client.GetFromJsonAsync<QuotationHistoryResponse>(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/history", TestContext.Current.CancellationToken);
        Assert.NotNull(history);
        Assert.DoesNotContain(history.Items, entry => entry.EventType == "SendFailed");
    }

    [Fact]
    public async Task AMergedContactIs422ContactNotOfClientAndNothingIsSent()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, CustomersPermissions.CustomerMerge]);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var contactId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura Gómez");
        var survivorId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura G.");
        await LinkContactAsync(client, tenantId, contactId, companyId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, companyId);

        // El contacto se fusiona en otro cliente: queda marcado como fusionado y ya no es de la empresa.
        var customersUrl = $"/api/v1/tenants/{tenantId}/customers";
        var preview = await client.GetFromJsonAsync<JsonElement>(
            $"{customersUrl}/{survivorId}/merge-preview?mergedCustomerIds={contactId}", TestContext.Current.CancellationToken);
        var version = preview.GetProperty("survivor").GetProperty("version").GetInt64();
        using var merge = new HttpRequestMessage(HttpMethod.Post, $"{customersUrl}/{survivorId}/merge")
        {
            Content = JsonContent.Create(new { mergedCustomerIds = new[] { contactId } }),
        };
        merge.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var merged = await client.SendAsync(merge, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, merged.StatusCode);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(Recipient: "Contact", ContactId: contactId),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "quotation.quotation.contact_not_of_client",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(factory.WhatsAppSender.Messages);
    }

    [Fact]
    public async Task AContactWithoutPhoneIs422RecipientMissing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var contactId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura Gómez");
        await ClearCustomerPhoneAsync(database.GetConnectionString(), contactId);
        await LinkContactAsync(client, tenantId, contactId, companyId);
        var quotation = await CreateSendableQuotationAsync(client, tenantId, companyId);

        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(Recipient: "Contact", ContactId: contactId),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "quotation.whatsapp.recipient_missing",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(factory.WhatsAppSender.Messages);
    }

    // Spec 2026-11-10 §4.6: el detalle trae los contactos de la empresa para el diálogo de envío; sin contactos, una lista vacía.
    [Fact]
    public async Task TheQuotationDetailListsTheClientsContacts()
    {
        var database = sharedHost.Database;
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var companyId = await CreateActiveCustomerAsync(client, tenantId);
        var contactId = await CreateActiveCustomerAsync(client, tenantId, name: "Laura Gómez", phone: "311 555 0101");
        var withoutPhoneId = await CreateActiveCustomerAsync(client, tenantId, name: "Pedro Ríos");
        await ClearCustomerPhoneAsync(database.GetConnectionString(), withoutPhoneId);
        await LinkContactAsync(client, tenantId, contactId, companyId);
        await LinkContactAsync(client, tenantId, withoutPhoneId, companyId);
        var quotation = await CreateQuotationAsync(client, tenantId, companyId);
        var standalone = await CreateQuotationAsync(client, tenantId, await CreateActiveCustomerAsync(client, tenantId));

        var detail = await client.GetFromJsonAsync<QuotationResponse>(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}", TestContext.Current.CancellationToken);
        var none = await client.GetFromJsonAsync<QuotationResponse>(
            $"{QuotationsUrl(tenantId)}/{standalone.Id}", TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.Equal(
            [("Laura Gómez", "311 555 0101"), ("Pedro Ríos", null)],
            detail.ClientContacts.OrderBy(contact => contact.Name).Select(contact => (contact.Name, contact.Phone)));
        Assert.NotNull(none);
        Assert.Empty(none.ClientContacts);
    }
}
