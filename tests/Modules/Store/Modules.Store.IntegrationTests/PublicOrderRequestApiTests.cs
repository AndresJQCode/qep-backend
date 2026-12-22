using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Modules.Quotations.Application;
using Modules.Store.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Store.IntegrationTests.PublicStoreFixture;

namespace Modules.Store.IntegrationTests;

/// <summary>El verificador de Turnstile controlable por prueba: nunca sale a Cloudflare.</summary>
internal sealed class FakeCaptchaVerifier : ICaptchaVerifier
{
    private int _calls;

    public bool Passes { get; set; } = true;

    public int Calls => _calls;

    public string? LastHostname { get; private set; }

    public Task<bool> VerifyAsync(string token, string remoteIp, string expectedHostname, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        LastHostname = expectedHostname;
        return Task.FromResult(Passes);
    }
}

/// <summary>
/// El checkout de punta a punta (crea el pedido en Quotations), con la API real, Postgres y las rutas públicas en su orden de middleware real (limitador,
/// después la clave). Necesitan Docker; se corren una vez en la tanda final.
/// </summary>
public sealed class PublicOrderRequestApiTests
{
    private static readonly string[] ColombiaAndSpain = ["CO", "ES"];

    private static int _ipCounter;

    private sealed record Rig(
        PublicStoreFixture Fixture, FakeCaptchaVerifier Captcha, Guid Variant, Guid Department, string DepartmentName, Guid City, string CityName)
        : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Fixture.DisposeAsync();
    }

    private static string NextIp() => $"203.0.113.{(Interlocked.Increment(ref _ipCounter) % 250) + 1}";

    private static async Task<Rig> OpenRigAsync(
        Action<StoreSettingsFixture, Dictionary<string, object?>>? tweak = null,
        Action<IServiceCollection>? configure = null,
        bool eurPrice = false,
        FakeCaptchaVerifier? captcha = null)
    {
        captcha ??= new FakeCaptchaVerifier();
        var fixture = await OpenAsync(
            tweak,
            configureServices: services =>
            {
                services.RemoveAll<ICaptchaVerifier>();
                services.AddSingleton<ICaptchaVerifier>(captcha);
                configure?.Invoke(services);
            });
        var (_, variant) = await fixture.CreateProductAsync("Camiseta", "CAM-S", Prices(10_000m, eurPrice ? 4m : null));

        var departments = await fixture.GetJsonAsync("/geography/departments");
        foreach (var department in departments["items"]!.AsArray())
        {
            var departmentId = (Guid)department!["id"]!;
            var cities = await fixture.GetJsonAsync($"/geography/departments/{departmentId}/cities");
            var first = cities["items"]!.AsArray().FirstOrDefault();
            if (first is not null)
            {
                return new Rig(fixture, captcha, variant, departmentId, (string)department["name"]!, (Guid)first["id"]!, (string)first["name"]!);
            }
        }

        throw new InvalidOperationException("The geography seed has no city.");
    }

    private static Dictionary<string, object?> Billing(Rig rig, Action<Dictionary<string, object?>>? tweak = null)
    {
        var billing = new Dictionary<string, object?>
        {
            ["name"] = "Ana Pérez",
            ["identificationType"] = "CC",
            ["identificationNumber"] = "123456",
            ["phone"] = "3001234567",
            ["email"] = "ana@test.co",
            ["address"] = "Calle 1 # 2-3",
            ["country"] = "CO",
            ["departmentId"] = rig.Department,
            ["cityId"] = rig.City,
            ["cityName"] = null,
        };
        tweak?.Invoke(billing);
        return billing;
    }

    private static Dictionary<string, object?> Shipping(Rig rig) => new()
    {
        ["recipientName"] = "Luis Gómez",
        ["phone"] = "3007654321",
        ["address"] = "Carrera 9 # 8-7",
        ["country"] = "CO",
        ["departmentId"] = rig.Department,
        ["cityId"] = rig.City,
        ["cityName"] = null,
    };

    private static Dictionary<string, object?> Body(Rig rig, Action<Dictionary<string, object?>>? tweak = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["clientRequestId"] = Guid.CreateVersion7(),
            ["turnstileToken"] = "token",
            ["currency"] = "COP",
            ["paymentMethod"] = "CashOnDelivery",
            ["billing"] = Billing(rig),
            ["shipping"] = null,
            ["note"] = "Entregar en portería",
            ["acceptsDataPolicy"] = true,
            ["lines"] = new[] { new { variantId = rig.Variant, quantity = 2 } },
        };
        tweak?.Invoke(body);
        return body;
    }

    // Async a propósito: con el using, devolver la tarea sin esperarla liberaba el request (y su contenido) antes de que el servidor de
    // pruebas terminara de leerlo, y salía ObjectDisposedException.
    private static async Task<HttpResponseMessage> SubmitAsync(
        Rig rig, object body, string? visitorIp = "", HttpClient? client = null, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/order-requests")) { Content = JsonContent.Create(body) };
        var ip = visitorIp == string.Empty ? NextIp() : visitorIp;
        if (ip is not null)
        {
            request.Headers.Add("X-Qep-Visitor-Ip", ip);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await (client ?? rig.Fixture.Storefront).SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (string)(await PublicStoreFixture.JsonAsync(response))["code"]!;

    private static async Task AssertRejectedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    private static Task<long> OrdersAsync(Rig rig) => rig.Fixture.OrderRowsAsync();

    private static Task<Modules.Quotations.Domain.Order> LoadOrderAsync(Rig rig, Guid orderId) => rig.Fixture.LoadOrderAsync(orderId);

    private static async Task<JsonNode> CreatedAsync(HttpResponseMessage response)
    {
        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.Created, json.ToJsonString());
        return json;
    }

    private static async Task AssertNextNumberIsFirstAsync(Rig rig)
    {
        rig.Captcha.Passes = true;
        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));
        Assert.EndsWith("0001", (string)receipt["number"]!, StringComparison.Ordinal);
    }

    // La fusión confirma entre que la tienda resuelve al cliente y Quotations guarda el pedido: el comprador no eligió cliente, así que se
    // vuelve a resolver y el pedido entra. El exclusivo a mano hace de fusión; el segundo pedido queda en cola detrás.
    [Fact]
    public async Task AnOrderWhoseCustomerIsMergedMidwayGoesOutOnAnotherCustomer()
    {
        await using var rig = await OpenRigAsync();
        var first = await CreatedAsync(await SubmitAsync(rig, Body(rig)));
        var mergedId = (await LoadOrderAsync(rig, (Guid)first["id"]!)).ClientId;
        var survivor = await CreatedAsync(await SubmitAsync(rig, Body(rig, body => body["billing"] = Billing(rig, billing =>
        {
            billing["identificationNumber"] = "654321";
            billing["email"] = "otra@test.co";
            billing["phone"] = "3009998877";
        }))));
        var survivorId = (await LoadOrderAsync(rig, (Guid)survivor["id"]!)).ClientId;
        var connectionString = rig.Fixture.Settings.Factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var key = CustomerReferenceLock.KeyFor(PublicStoreFixture.Tenant, mergedId);
        await using (var hold = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            hold.Parameters.AddWithValue("key", key);
            await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var post = SubmitAsync(rig, Body(rig));
        await WaitForQueueAsync(connectionString, key, post);
        await using (var merge = new NpgsqlCommand(
            "UPDATE customers.customers SET is_active = false, merged_into_id = @survivor, merged_at = now() WHERE id = @id",
            connection,
            transaction))
        {
            merge.Parameters.AddWithValue("id", mergedId);
            merge.Parameters.AddWithValue("survivor", survivorId);
            await merge.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        var receipt = await CreatedAsync(await post);
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.NotEqual(mergedId, order.ClientId);
        Assert.Equal(3, await OrdersAsync(rig));
    }

    // Espera a que el pedido esté en cola por el candado del cliente. Si contesta antes de encolarse, la prueba falla con su respuesta.
    private static async Task WaitForQueueAsync(string connectionString, string key, Task<HttpResponseMessage> request)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
             WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1
               AND ((classid::bigint << 32) | objid::bigint) = hashtextextended(@key, 0)
            """,
            connection);
        command.Parameters.AddWithValue("key", key);
        var clock = Stopwatch.StartNew();
        while ((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))! == 0)
        {
            if (request.IsCompleted)
            {
                var early = await request;
                Assert.Fail($"The request answered before queueing: {(int)early.StatusCode} " +
                    await early.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The request never queued on the customer lock.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ASubmissionCreatesAStoreOrderWithAdvisorCustomerAndConsent()
    {
        await using var rig = await OpenRigAsync();
        var body = Body(rig);
        var visitorIp = "198.51.100.23";

        var receipt = await CreatedAsync(await SubmitAsync(rig, body, visitorIp));

        var orderId = (Guid)receipt["id"]!;
        Assert.EndsWith("0001", (string)receipt["number"]!, StringComparison.Ordinal);
        Assert.Equal("COP", (string)receipt["currency"]!);
        var order = await LoadOrderAsync(rig, orderId);
        Assert.Equal((decimal)receipt["total"]!, order.Total);
        Assert.Equal((string)receipt["number"]!, order.OrderNumber);
        Assert.Equal(Modules.Quotations.Domain.OrderSource.Store, order.Source);
        Assert.Equal(Modules.Quotations.Domain.OrderPaymentStatus.PaymentPending, order.PaymentStatus);
        Assert.Equal(rig.Fixture.OwnerMembershipId, order.AdvisorId.Value);
        Assert.Equal($"store-checkout:{(Guid)body["clientRequestId"]!}", order.ExternalKey);
        Assert.Null(order.ExternalReference);
        Assert.Equal("Entregar en portería", order.Notes);

        Assert.Equal(1L, await rig.Fixture.ScalarAsync(
            "SELECT count(*) FROM customers.customers WHERE identification_number = '123456' AND id = @id", order.ClientId));

        var consent = await rig.Fixture.ConsentAsync(orderId);
        Assert.NotNull(consent);
        Assert.Equal(visitorIp, consent.Consent.Ip);
        Assert.Equal("https://demo.test/politica", consent.Consent.PolicyUrl);
        Assert.NotNull(consent.Consent.PolicySetAt);
        Assert.Equal(1, await StoreApiHarness.CountAuditEntriesAsync(rig.Fixture.Settings.Factory, "store.order.created", orderId.ToString()));
    }

    [Fact]
    public async Task AStoreWithoutPolicyRecordsTheConsentWithoutPolicy()
    {
        await using var rig = await OpenRigAsync((_, settings) => settings["dataPolicyUrl"] = null);
        var visitorIp = "198.51.100.24";

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig), visitorIp));

        var consent = await rig.Fixture.ConsentAsync((Guid)receipt["id"]!);
        Assert.NotNull(consent);
        Assert.Equal(visitorIp, consent.Consent.Ip);
        Assert.Null(consent.Consent.PolicyUrl);
        Assert.Null(consent.Consent.PolicySetAt);
    }

    [Fact]
    public async Task AConfiguredAdvisorReceivesTheOrder()
    {
        Guid advisor = default;
        await using var rig = await OpenRigAsync((fixture, settings) =>
        {
            // El tweak es síncrono: la siembra se espera acá, antes del PUT que guarda el asesor.
            advisor = StoreApiHarness.SeedMemberAsync(fixture.Factory, "asesora@test.co", "Asesora", "advisor").GetAwaiter().GetResult();
            settings["advisorMembershipId"] = advisor;
        });

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal(advisor, (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).AdvisorId.Value);
    }

    [Fact]
    public async Task AnAdvisorRemovedAfterBeingConfiguredFallsBackToTheOwner()
    {
        Guid advisor = default;
        await using var rig = await OpenRigAsync((fixture, settings) =>
        {
            advisor = StoreApiHarness.SeedMemberAsync(fixture.Factory, "asesora@test.co", "Asesora", "advisor").GetAwaiter().GetResult();
            settings["advisorMembershipId"] = advisor;
        });
        await RemoveMembershipAsync(rig, advisor);

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal(rig.Fixture.OwnerMembershipId, (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).AdvisorId.Value);
    }

    private static async Task RemoveMembershipAsync(Rig rig, Guid membershipId)
    {
        await using var scope = rig.Fixture.Settings.Factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
        var ct = TestContext.Current.CancellationToken;
        var tenant = await tenancy.Tenants.FindAsync([new Modules.Tenancy.Domain.TenantId(Tenant)], ct);
        var membership = await tenancy.Memberships.FindAsync([new Modules.Tenancy.Domain.MembershipId(membershipId)], ct);
        membership!.Remove(tenant!, DateTimeOffset.UtcNow);
        await tenancy.SaveChangesAsync(ct);
    }

    [Fact]
    public async Task AnExistingCompleteCustomerIsReusedAndNotModified()
    {
        await using var rig = await OpenRigAsync();
        var customerId = await StoreApiHarness.SeedCustomerAsync(
            rig.Fixture.Settings.Factory, Tenant, "Lucía Gómez", identificationType: "CC", identificationNumber: "123456");
        var before = await rig.Fixture.CustomerRowsAsync();

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal(customerId, (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).ClientId);
        Assert.Equal("Lucía Gómez", await rig.Fixture.ScalarAsync("SELECT name FROM customers.customers WHERE id = @id", customerId));
        Assert.Equal(before, await rig.Fixture.CustomerRowsAsync());
    }

    [Fact]
    public async Task ADocumentOfAnInactiveCustomerCreatesANewIncompleteCustomerWithoutDocument()
    {
        await using var rig = await OpenRigAsync();
        var inactive = await StoreApiHarness.SeedCustomerAsync(
            rig.Fixture.Settings.Factory, Tenant, "Lucía Gómez", identificationType: "CC", identificationNumber: "123456");
        await StoreApiHarness.DeactivateCustomerAsync(rig.Fixture.Settings.Factory, inactive);
        var before = await rig.Fixture.CustomerRowsAsync();

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal(before + 1, await rig.Fixture.CustomerRowsAsync());
        var clientId = (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).ClientId;
        Assert.NotEqual(inactive, clientId);
        Assert.Null(await rig.Fixture.ScalarAsync("SELECT identification_number FROM customers.customers WHERE id = @id", clientId));
        Assert.Equal("Incomplete", await rig.Fixture.ScalarAsync("SELECT completeness FROM customers.customers WHERE id = @id", clientId));
        Assert.Equal("Lucía Gómez", await rig.Fixture.ScalarAsync("SELECT name FROM customers.customers WHERE id = @id", inactive));
        Assert.Equal(false, await rig.Fixture.ScalarAsync("SELECT is_active FROM customers.customers WHERE id = @id", inactive));
        Assert.Equal("123456", await rig.Fixture.ScalarAsync("SELECT identification_number FROM customers.customers WHERE id = @id", inactive));
    }

    // Spec customer-field-policy 2026-11-09 §6.5 y §10.2: completar desde la tienda no pasa por la política de campos del cliente. Un
    // incompleto con el documento del visitante se completa con sus datos tanto si el tenant relaja el documento y la ciudad como si los
    // exige. Antes lo cubría «Tomar» (StoreTakeApiTests); sin bandeja, el checkout llega al mismo CompleteFromStoreAsync por documento.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnIncompleteCustomerWithTheDocumentIsCompletedUnderAnyFieldPolicy(bool strict)
    {
        await using var rig = await OpenRigAsync();
        var required = strict ? "true" : "false";
        await rig.Fixture.ExecuteAsync(
            $"""
            UPDATE tenancy.tenants SET
                customer_document_required_on_save = {required}, customer_document_required_on_billing = {required},
                customer_city_required_on_save = {required}, customer_city_required_on_billing = {required}
            WHERE id = @id
            """,
            Tenant);
        var customerId = await StoreApiHarness.SeedCustomerAsync(
            rig.Fixture.Settings.Factory, Tenant, "Pedro WhatsApp", phoneE164: "+573101112233");
        await rig.Fixture.ExecuteAsync(
            "UPDATE customers.customers SET identification_type = 'Cc', identification_number = '123456' WHERE id = @id", customerId);

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal(customerId, (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).ClientId);
        Assert.Equal("Complete", await rig.Fixture.ScalarAsync("SELECT completeness FROM customers.customers WHERE id = @id", customerId));
    }

    [Fact]
    public async Task ABillingAndShippingAddressGoToTheCustomerBook()
    {
        await using var rig = await OpenRigAsync();

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig, body => body["shipping"] = Shipping(rig))));

        var clientId = (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).ClientId;
        Assert.Equal(2L, await rig.Fixture.ScalarAsync("SELECT count(*) FROM customers.customer_addresses WHERE customer_id = @id", clientId));
    }

    [Fact]
    public async Task CreateAccountEmitsTheSignupWithTheOrderId()
    {
        await using var rig = await OpenRigAsync();

        var receipt = await CreatedAsync(await SubmitAsync(
            rig, Body(rig, body => body["createAccount"] = new { password = "una-contrasena-larga", acceptsDataPolicy = true })));

        Assert.Equal(1L, await rig.Fixture.ScalarAsync(
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'store.buyer-signup-requested.v1' AND (payload->>'orderId')::uuid = @id",
            (Guid)receipt["id"]!));
    }

    [Fact]
    public async Task WithoutPolicyTheConsentIsStillRequired()
    {
        await using var rig = await OpenRigAsync((_, settings) => settings["dataPolicyUrl"] = null);

        var response = await SubmitAsync(rig, Body(rig, body => body["acceptsDataPolicy"] = false));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.consent_required");
        Assert.Equal(0, await OrdersAsync(rig));
    }

    private static Task<Rig> OpenRigWithTransferAsync() =>
        OpenRigAsync(tweak: (_, body) => body["paymentMethods"] = new { cashOnDelivery = true, transfer = true });

    private static async Task<HttpResponseMessage> SubmitWithEvidenceAsync(Rig rig, string evidence, Dictionary<string, object?> body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/order-requests")) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Visitor-Ip", NextIp());
        var response = await rig.Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(evidence, request, body, response);
        return response;
    }

    private static void AssertTransfer(JsonNode receipt)
    {
        var transfer = Assert.IsType<JsonObject>(receipt["transfer"]);
        Assert.Equal(
            ("Bancolombia", "A-COP-1", "Origen Botánico SAS", "COP"),
            ((string)transfer["bankName"]!, (string)transfer["accountNumber"]!, (string)transfer["holderName"]!,
                (string)transfer["currency"]!));
        Assert.Equal((decimal)receipt["total"]!, (decimal)transfer["amount"]!);
    }

    // CA-4.
    [Fact]
    public async Task ACashOnDeliverySubmissionCreatesACashOnDeliveryOrder()
    {
        await using var rig = await OpenRigAsync();

        var receipt = await CreatedAsync(await SubmitWithEvidenceAsync(rig, "order_request_cash_on_delivery_receipt.json", Body(rig)));

        Assert.Equal("CashOnDelivery", (string)receipt["paymentMethod"]!);
        Assert.True(receipt.AsObject().ContainsKey("transfer"));
        Assert.Null(receipt["transfer"]);
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Equal((Modules.Quotations.Domain.PaymentMode.CashOnDelivery, (string?)null), (order.PaymentMode, order.PaymentMethod));
    }

    // CA-4.
    [Fact]
    public async Task ATransferSubmissionCreatesAPrepaidTransferenciaOrderAndTheReceiptCarriesTheAccount()
    {
        await using var rig = await OpenRigWithTransferAsync();
        var body = Body(rig, b => b["paymentMethod"] = "Transfer");

        var receipt = await CreatedAsync(await SubmitWithEvidenceAsync(rig, "order_request_transfer_receipt.json", body));

        Assert.Equal("Transfer", (string)receipt["paymentMethod"]!);
        AssertTransfer(receipt);
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Equal((Modules.Quotations.Domain.PaymentMode.Prepaid, "Transferencia"), (order.PaymentMode, order.PaymentMethod));
    }

    // CA-5.
    [Fact]
    public async Task ADisabledOrMissingPaymentMethodIs422AndWritesNothing()
    {
        await using var rig = await OpenRigAsync();

        var disabled = await SubmitWithEvidenceAsync(
            rig, "order_request_payment_method_unavailable.json", Body(rig, b => b["paymentMethod"] = "Transfer"));
        var missing = await SubmitAsync(rig, Body(rig, b => b.Remove("paymentMethod")));

        foreach (var response in new[] { disabled, missing })
        {
            var problem = await PublicStoreFixture.JsonAsync(response);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("store.order.payment_method_unavailable", (string)problem["code"]!);
            Assert.NotNull(problem["errors"]!["paymentMethod"]);
        }

        Assert.Equal(0, await OrdersAsync(rig));
    }

    private static Action<StoreSettingsFixture, Dictionary<string, object?>> ShippingPrice(decimal price) =>
        (settings, body) => body["currencies"] = new[]
        {
            new
            {
                currency = "COP",
                billingAccount = new
                {
                    companyId = settings.Company.Id,
                    bankName = "Bancolombia",
                    accountNumber = "A-COP-1",
                    currency = "COP",
                },
                shippingPrice = price,
            },
        };

    // Cinco camisetas de 10.000: 50.000 de productos.
    private static Dictionary<string, object?> FiveShirts(Rig rig) =>
        Body(rig, b => b["lines"] = new[] { new { variantId = rig.Variant, quantity = 5 } });

    private static async Task<object> FreightTaxRateIdAsync(Rig rig) =>
        (await rig.Fixture.ScalarAsync(
            "SELECT freight_tax_rate_id FROM quotations.tenant_quotation_settings WHERE tenant_id = @id", Tenant))!;

    // Spec 2026-12-13 (precio fijo del envío), CA-4: el pedido lleva el flete cobrado con la tasa del tenant, sin transportadora,
    // y el total del recibo lo incluye.
    [Fact]
    public async Task AHomeDeliveryOrderCarriesTheChargedFreightAndTheReceiptTotalIncludesIt()
    {
        await using var rig = await OpenRigAsync(tweak: ShippingPrice(12_000m));
        var percentage = (decimal)(await rig.Fixture.ScalarAsync(
            "SELECT percentage FROM catalog.tax_rates WHERE id = @id", (Guid)await FreightTaxRateIdAsync(rig)))!;

        var receipt = await CreatedAsync(await SubmitWithEvidenceAsync(
            rig, "order_request_charged_freight_receipt.json", FiveShirts(rig)));

        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Equal(
            (Modules.Quotations.Domain.FreightChargeMode.Charged, 12_000m, (int)percentage, (Guid?)null),
            (order.FreightChargeMode, order.FreightAmount, order.FreightTaxPercentage, order.CarrierId));
        Assert.Equal((62_000m, 62_000m), ((decimal)receipt["total"]!, order.Total));
    }

    // CA-4.
    [Fact]
    public async Task AZeroShippingPriceOrderIsFree()
    {
        await using var rig = await OpenRigAsync(tweak: ShippingPrice(0m));

        var receipt = await CreatedAsync(await SubmitAsync(rig, FiveShirts(rig)));

        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Equal((Modules.Quotations.Domain.FreightChargeMode.Free, 0m), (order.FreightChargeMode, order.FreightAmount));
        Assert.Equal(50_000m, (decimal)receipt["total"]!);
    }

    // CA-5: la tasa se desactivó después de guardar los ajustes.
    [Fact]
    public async Task ADeactivatedFreightTaxRateIs422ShippingUnavailableAndWritesNothing()
    {
        await using var rig = await OpenRigAsync(tweak: ShippingPrice(12_000m));
        var rateId = await FreightTaxRateIdAsync(rig);
        var deactivated = await rig.Fixture.Settings.Admin.PostAsync(
            $"/api/v1/tenants/{Tenant}/catalog/tax-rates/{rateId}/deactivate", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        var rows = (await OrdersAsync(rig), await rig.Fixture.CustomerRowsAsync());

        var response = await SubmitWithEvidenceAsync(rig, "order_request_shipping_unavailable.json", FiveShirts(rig));

        var problem = await PublicStoreFixture.JsonAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.order.shipping_unavailable", (string)problem["code"]!);
        Assert.False(problem.AsObject().ContainsKey("errors"));
        Assert.Equal(rows, (await OrdersAsync(rig), await rig.Fixture.CustomerRowsAsync()));
    }

    [Fact]
    public async Task ATransferRetryReturnsTheSameReceipt()
    {
        await using var rig = await OpenRigWithTransferAsync();
        var body = Body(rig, b => b["paymentMethod"] = "Transfer");

        var first = await CreatedAsync(await SubmitAsync(rig, body));
        var retry = await SubmitAsync(rig, body);
        var second = await PublicStoreFixture.JsonAsync(retry);

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(((Guid)first["id"]!, "Transfer"), ((Guid)second["id"]!, (string)second["paymentMethod"]!));
        AssertTransfer(second);
        Assert.Equal(1, await OrdersAsync(rig));
    }

    [Fact]
    public async Task TheSameClientRequestIdReturnsTheSameOrder()
    {
        await using var rig = await OpenRigAsync();
        var body = Body(rig);

        var first = await PublicStoreFixture.JsonAsync(await SubmitAsync(rig, body));
        var retry = await SubmitAsync(rig, body);

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var second = await PublicStoreFixture.JsonAsync(retry);
        Assert.Equal((string)first["number"]!, (string)second["number"]!);
        Assert.Equal((Guid)first["id"]!, (Guid)second["id"]!);
        Assert.Equal(1, await OrdersAsync(rig));
    }

    [Fact]
    public async Task TwoSimultaneousSubmissionsOfTheSameIdCreateOneOrder()
    {
        await using var rig = await OpenRigAsync();
        var body = Body(rig);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SubmitAsync(rig, body)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var numbers = new List<string>();
        foreach (var response in responses)
        {
            numbers.Add((string)(await PublicStoreFixture.JsonAsync(response))["number"]!);
        }

        Assert.Single(numbers.Distinct());
        Assert.Equal(1, await OrdersAsync(rig));
        Assert.Equal(1L, await rig.Fixture.ScalarAsync("SELECT count(*) FROM store.order_consents"));
    }

    [Fact]
    public async Task AFailedCaptchaWritesNothingAndConsumesNoNumber()
    {
        await using var rig = await OpenRigAsync();
        rig.Captcha.Passes = false;

        await AssertRejectedAsync(await SubmitAsync(rig, Body(rig)), HttpStatusCode.UnprocessableEntity, "store.order_request.captcha_invalid");

        Assert.Equal(0, await OrdersAsync(rig));
        Assert.Equal("tienda-demo.lulocrm.com", rig.Captcha.LastHostname);
        await AssertNextNumberIsFirstAsync(rig);
    }

    [Fact]
    public async Task TurnstileEnabledWithoutAKeyFailsClosed()
    {
        // El verificador real, sin llave: el envío público no pasa y no sale ninguna llamada a Cloudflare.
        await using var rig = await OpenRigAsync(
            configure: services =>
            {
                services.RemoveAll<ICaptchaVerifier>();
                services.AddScoped<ICaptchaVerifier>(provider => new Infrastructure.Captcha.CloudflareTurnstileVerifier(
                    provider.GetRequiredService<IHttpClientFactory>(),
                    new StoreOptions { Turnstile = new TurnstileOptions { Enabled = true, SecretKey = "   " } },
                    enforceHostname: true,
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Infrastructure.Captcha.CloudflareTurnstileVerifier>>()));
            });

        await AssertRejectedAsync(await SubmitAsync(rig, Body(rig)), HttpStatusCode.ServiceUnavailable, "store.captcha.unavailable");

        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task WithoutConsentIs422()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(rig, Body(rig, body => body["acceptsDataPolicy"] = false));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.consent_required");
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task APhoneWithoutCountryCodeThatDoesNotNormalizeIs422()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(rig, Body(rig, body => body["billing"] = Billing(rig, b => b["phone"] = "12345")));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.phone_invalid");
        Assert.Equal(0, rig.Captcha.Calls);
    }

    [Fact]
    public async Task ASubmissionWithAStaleLineIs422AndCreatesNoCustomer()
    {
        await using var rig = await OpenRigAsync();
        var (_, hidden) = await rig.Fixture.CreateProductAsync("Oculto", "OCU-1", Prices(5_000m), visible: false);
        var customers = await rig.Fixture.CustomerRowsAsync();

        var response = await SubmitAsync(
            rig, Body(rig, body => body["lines"] = new[] { new { variantId = hidden, quantity = 1 } }));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.line_unavailable");
        Assert.Equal(0, await OrdersAsync(rig));
        Assert.Equal(customers, await rig.Fixture.CustomerRowsAsync());
        await AssertNextNumberIsFirstAsync(rig);
    }

    [Fact]
    public async Task TheDailyCapCountsCancelledOrders()
    {
        await using var rig = await OpenRigAsync(configure: services => services.PostConfigure<StoreOptions>(options => options.DailyRequestCap = 2));
        await StoreApiHarness.SeedCallerMembershipAsync(rig.Fixture.Settings.Factory, "Quien anula");
        using var canceller = rig.Fixture.Settings.ClientFor(StoreApiHarness.TenantId, "quotations.order.read", "quotations.order.cancel");

        var first = await CreatedAsync(await SubmitAsync(rig, Body(rig)));
        var cancelled = await canceller.PostAsJsonAsync(
            $"/api/v1/tenants/{Tenant}/orders/{(Guid)first["id"]!}/cancel", new { reason = "Pedido basura" }, TestContext.Current.CancellationToken);
        Assert.True(cancelled.IsSuccessStatusCode, await StoreApiHarness.BodyAsync(cancelled));

        Assert.Equal(HttpStatusCode.Created, (await SubmitAsync(rig, Body(rig))).StatusCode);
        await AssertRejectedAsync(await SubmitAsync(rig, Body(rig)), HttpStatusCode.TooManyRequests, "store.order_request.daily_cap");
        Assert.Equal(2, await OrdersAsync(rig));
    }

    [Fact]
    public async Task ABodyOver64KbIs413()
    {
        await using var rig = await OpenRigAsync();

        // El resto del cuerpo es válido (una propiedad desconocida no la mira el validador): lo único que falla es el tamaño, así que
        // sin el tope el envío saldría 201. No depende de que el servidor de pruebas implemente el límite de Kestrel.
        var response = await SubmitAsync(rig, Body(rig, body => body["padding"] = new string('a', 70_000)));

        await AssertRejectedAsync(response, HttpStatusCode.RequestEntityTooLarge, "store.public.body_too_large");
        Assert.Equal(0, await OrdersAsync(rig));
        Assert.Equal(0, rig.Captcha.Calls);
    }

    [Fact]
    public async Task AnEurSubmissionCreatesAnEurOrder()
    {
        await using var rig = await OpenRigAsync(PublicStoreFixture.TwoCurrencies, eurPrice: true);

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig, b => b["currency"] = "eur")));

        Assert.Equal("EUR", (string)receipt["currency"]!);
        Assert.Equal("EUR", (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).Currency);
    }

    [Fact]
    public async Task ARetryNamingAnotherCurrencyGetsTheFirstOrderInItsOwnCurrency()
    {
        await using var rig = await OpenRigAsync(PublicStoreFixture.TwoCurrencies, eurPrice: true);
        var body = Body(rig, b => b["currency"] = "EUR");
        await SubmitAsync(rig, body);

        body["currency"] = "COP";
        var retry = await PublicStoreFixture.JsonAsync(await SubmitAsync(rig, body));

        Assert.Equal("EUR", (string)retry["currency"]!);
        Assert.Equal(1, await OrdersAsync(rig));
    }

    [Fact]
    public async Task ASubmissionInACurrencyOutsideTheStoreWritesNothing()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(rig, Body(rig, body => body["currency"] = "USD"));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.public.currency_invalid");
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Equal(0, await OrdersAsync(rig));
        await AssertNextNumberIsFirstAsync(rig);
    }

    [Fact]
    public async Task AMissingCurrencyIs422WithTheStoreCode()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(rig, Body(rig, body => body.Remove("currency")));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.public.currency_invalid");
    }

    [Fact]
    public async Task TheOrderCarriesTheShippingRecipient()
    {
        await using var rig = await OpenRigAsync();

        var withShipping = await CreatedAsync(await SubmitAsync(rig, Body(rig, body => body["shipping"] = Shipping(rig))));
        var sameData = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        var order = await LoadOrderAsync(rig, (Guid)withShipping["id"]!);
        Assert.Equal("Luis Gómez", order.Shipping!.Name);
        Assert.Equal(rig.City, order.Shipping.CityId);
        Assert.Equal("ana@test.co", order.Shipping.Email);
        Assert.Null(order.Shipping.IdentificationNumber);
        Assert.Equal("Ana Pérez", (await LoadOrderAsync(rig, (Guid)sameData["id"]!)).Shipping!.Name);
    }

    [Fact]
    public async Task ABillingCountryTheStoreDoesNotSellToIs422()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(
            rig, Body(rig, body => body["billing"] = Billing(rig, b => { b["identificationType"] = "PASAPORTE"; b["country"] = "ES"; b["departmentId"] = null; b["cityId"] = null; b["cityName"] = "Madrid"; })));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.country_not_sold");
        Assert.Equal(0, rig.Captcha.Calls);
    }

    [Fact]
    public async Task AShippingCountryTheStoreDoesNotSellToIs422()
    {
        await using var rig = await OpenRigAsync();
        var shipping = Shipping(rig);
        shipping["country"] = "ES";
        shipping["departmentId"] = null;
        shipping["cityId"] = null;
        shipping["cityName"] = "Madrid";

        var response = await SubmitAsync(rig, Body(rig, body => body["shipping"] = shipping));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.country_not_sold");
        Assert.Equal(0, rig.Captcha.Calls);
    }

    [Fact]
    public async Task ACityOfAnotherDepartmentIs422()
    {
        await using var rig = await OpenRigAsync();
        var departments = await rig.Fixture.GetJsonAsync("/geography/departments");
        var other = departments["items"]!.AsArray().Select(item => (Guid)item!["id"]!).First(id => id != rig.Department);

        var response = await SubmitAsync(
            rig, Body(rig, body => body["billing"] = Billing(rig, b => b["departmentId"] = other)));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.city_invalid");
        Assert.Equal(0, rig.Captcha.Calls);
    }

    [Fact]
    public async Task AnUnknownCityIs422()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(
            rig, Body(rig, body => body["billing"] = Billing(rig, b => b["cityId"] = Guid.CreateVersion7())));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.city_invalid");
    }

    [Fact]
    public async Task AForeignBlockWithDivipolaIdsIs422()
    {
        await using var rig = await OpenRigAsync((_, body) => body["salesCountries"] = ColombiaAndSpain);

        var response = await SubmitAsync(
            rig, Body(rig, body => body["billing"] = Billing(rig, b => { b["identificationType"] = "PASAPORTE"; b["country"] = "ES"; b["phone"] = "612345678"; })));

        await AssertRejectedAsync(response, HttpStatusCode.UnprocessableEntity, "store.order_request.city_invalid");
        Assert.Equal(0, rig.Captcha.Calls);
    }

    [Fact]
    public async Task AForeignBillingWithACityTextIsAccepted()
    {
        await using var rig = await OpenRigAsync((_, body) => body["salesCountries"] = ColombiaAndSpain);
        var body = Body(rig, b => b["billing"] = Billing(
            rig, billing => { billing["identificationType"] = "PASAPORTE"; billing["country"] = "ES"; billing["departmentId"] = null; billing["cityId"] = null; billing["cityName"] = "Madrid"; billing["phone"] = "612345678"; }));

        var response = await SubmitAsync(rig, body);

        var order = await LoadOrderAsync(rig, (Guid)(await CreatedAsync(response))["id"]!);
        Assert.Equal("ES", order.Billing!.Country);
        Assert.Equal("Madrid", order.Billing.CityName);
        Assert.Null(order.Billing.CityId);
        Assert.Null(order.Billing.DepartmentId);
    }

    [Fact]
    public async Task ASpanishNifIsAccepted()
    {
        await using var rig = await OpenRigAsync((_, body) => body["salesCountries"] = ColombiaAndSpain);
        var body = Body(rig, b => b["billing"] = Billing(
            rig, billing => { billing["identificationType"] = "NIF"; billing["country"] = "ES"; billing["departmentId"] = null; billing["cityId"] = null; billing["cityName"] = "Madrid"; billing["phone"] = "612345678"; }));

        var response = await SubmitAsync(rig, body);

        var order = await LoadOrderAsync(rig, (Guid)(await CreatedAsync(response))["id"]!);
        Assert.Equal(Modules.Quotations.Domain.PartyIdentificationType.Nif, order.Billing!.IdentificationType);
    }

    [Fact]
    public async Task AColombianTypeForSpainIs422AndWritesNothing()
    {
        await using var rig = await OpenRigAsync((_, body) => body["salesCountries"] = ColombiaAndSpain);

        var response = await SubmitAsync(
            rig, Body(rig, body => body["billing"] = Billing(
                rig, billing => { billing["identificationType"] = "CC"; billing["country"] = "ES"; billing["departmentId"] = null; billing["cityId"] = null; billing["cityName"] = "Madrid"; billing["phone"] = "612345678"; })));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.Equal("validation.failed", (string)json["code"]!);
        Assert.NotNull(json["errors"]!["billing.identificationType"]);
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Equal(0, await OrdersAsync(rig));
        await AssertNextNumberIsFirstAsync(rig);
    }

    [Fact]
    public async Task ASubmissionWithoutEmailIs422WithTheField()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(rig, Body(rig, body => body["billing"] = Billing(rig, b => b.Remove("email"))));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var json = await PublicStoreFixture.JsonAsync(response);
        Assert.Equal("validation.failed", (string)json["code"]!);
        Assert.NotNull(json["errors"]!["billing.email"]);
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task AMissingVisitorIpIs422AndDoesNotDrainOtherVisitors()
    {
        await using var rig = await OpenRigAsync();

        // Sin cabecera todos caen en la cubeta del par directo (el servidor del storefront), que ningún visitante real usa: se agota
        // con 5 y el sexto es 429. El cupo es 5 cada 10 minutos, así que con menos de 6 el test no distinguiría una cubeta compartida.
        for (var i = 0; i < 5; i++)
        {
            await AssertRejectedAsync(
                await SubmitAsync(rig, Body(rig), visitorIp: null), HttpStatusCode.UnprocessableEntity, "store.public.visitor_ip_required");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SubmitAsync(rig, Body(rig), visitorIp: null)).StatusCode);

        // Un visitante que sí declara su IP tiene cubeta propia y sigue pudiendo enviar.
        Assert.Equal(HttpStatusCode.Created, (await SubmitAsync(rig, Body(rig))).StatusCode);
        Assert.Equal(1, rig.Captcha.Calls);
    }

    [Fact]
    public async Task ASubmissionWithoutTheKeyIs401()
    {
        await using var rig = await OpenRigAsync();
        using var anonymous = rig.Fixture.Settings.Factory.CreateClient();

        var response = await SubmitAsync(rig, Body(rig), client: anonymous);

        await AssertRejectedAsync(response, HttpStatusCode.Unauthorized, "store.public.client_unauthorized");
        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task TheSubmitLimiterAnswers429WithRetryAfterAndBucketsAreIsolatedPerVisitor()
    {
        await using var rig = await OpenRigAsync();
        const string visitor = "198.51.100.77";

        // Un cuerpo vacío es un 422, pero gasta el cupo igual: la cuenta es por visitante, antes de cualquier validación.
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SubmitAsync(rig, new { }, visitor)).StatusCode);
        }

        var limited = await SubmitAsync(rig, new { }, visitor);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);

        // Otro visitante, por el mismo servidor del storefront, tiene su propia cubeta.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SubmitAsync(rig, new { }, "198.51.100.78")).StatusCode);
    }

    [Fact]
    public async Task TheVisitorIpHeaderIsIgnoredWithoutTheKey()
    {
        await using var rig = await OpenRigAsync();
        using var anonymous = rig.Fixture.Settings.Factory.CreateClient();

        // Sin clave el header no se cree: cada intento cae en la cubeta del par directo, así que rotar la IP declarada no la evita.
        // El limitador corre antes del filtro de la clave: 401 hasta agotar el cupo y 429 después.
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SubmitAsync(rig, new { }, NextIp(), anonymous)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SubmitAsync(rig, new { }, NextIp(), anonymous)).StatusCode);
    }

    [Fact]
    public async Task ThePublicRoutesIgnoreTheSessionCookie()
    {
        await using var rig = await OpenRigAsync();
        using var withCookie = new HttpRequestMessage(HttpMethod.Get, Url("/"));
        withCookie.Headers.Add("Cookie", "qep_session=not-a-real-session");

        var plain = await rig.Fixture.GetAsync("/");
        var response = await rig.Fixture.Storefront.SendAsync(withCookie, TestContext.Current.CancellationToken);

        // El resultado es el mismo con o sin cookie: la ruta pública no la lee. La autenticación global sí valida una cookie presente,
        // y por eso se afirma el resultado y no la ausencia de esa validación.
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(plain.StatusCode, response.StatusCode);
        Assert.Equal(await plain.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // El envío también lleva la cookie: la ruta no la lee, y el recibo es el de siempre.
        var submit = await SubmitAsync(rig, Body(rig), cookie: "qep_session=not-a-real-session");
        Assert.Equal(HttpStatusCode.Created, submit.StatusCode);
        Assert.EndsWith("0001", (string)(await PublicStoreFixture.JsonAsync(submit))["number"]!, StringComparison.Ordinal);
    }

    // ----- Empresa sin cuenta y sin IVA (spec 2026-11-17 §4.3 y §5)

    /// <summary>La tienda cobra COP con una empresa sin cuentas bancarias; <paramref name="chargesVat"/> dice si cobra IVA.</summary>
    private static Task<Rig> OpenRigWithoutAccountAsync(bool chargesVat) =>
        OpenRigAsync((fixture, settings) =>
        {
            // El tweak es síncrono: la empresa se crea acá, antes del PUT que la guarda en la moneda.
            var company = StoreApiHarness.CreateCompanyWithoutAccountAsync(
                fixture.Admin, Tenant, "Sin Cuenta SAS", chargesVat).GetAwaiter().GetResult();
            settings["currencies"] = new[] { fixture.CurrencyEntry("COP", null, null, companyId: company) };
        });

    [Fact]
    public async Task ACheckoutWithoutAccountCreatesTheOrderInTheStoreCurrency()
    {
        await using var rig = await OpenRigWithoutAccountAsync(chargesVat: true);

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal("COP", (string)receipt["currency"]!);
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Equal("COP", order.Currency);
        Assert.NotNull(order.BillingAccount);
        Assert.Null(order.BillingAccount.BankName);
        Assert.Null(order.BillingAccount.AccountNumber);
        Assert.Equal("COP", order.BillingAccount.Currency);
    }

    [Fact]
    public async Task ACheckoutOfACompanyWithoutVatChargesTheListPrice()
    {
        await using var rig = await OpenRigWithoutAccountAsync(chargesVat: false);
        var tax = await StoreApiHarness.CreateTaxRateAsync(rig.Fixture.Settings.Admin, Tenant, "IVA 19", 19);
        var (_, taxed) = await rig.Fixture.CreateProductAsync("Gorra", "GOR-1", Prices(11_900m), taxRateId: tax);

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig, body =>
            body["lines"] = new[] { new { variantId = taxed, quantity = 2 } })));

        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.False(order.BillingAccount!.ChargesVat);
        Assert.Equal(0m, order.TaxAmount);
        Assert.Equal(23_800m, order.Total);
        Assert.All(order.Items, item => Assert.Equal(0, item.TaxPercentage));
    }

    // ---- Recoger en tienda (spec 2026-12-13) ----------------------------------------------------------------------------------

    private static Dictionary<string, object?> PickupPointBody(string name, bool isActive = true, Guid? id = null) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["address"] = "100 Biscayne Blvd",
        ["country"] = "US",
        ["departmentId"] = null,
        ["cityId"] = null,
        ["cityName"] = "Miami",
        ["schedule"] = "Lunes a viernes 8:00 a 17:00",
        ["isActive"] = isActive,
    };

    /// <summary>Los dos métodos de envío y los tres de pago prendidos, con envío a 12.000 y los puntos dados.</summary>
    private static Action<StoreSettingsFixture, Dictionary<string, object?>> PickupSettings(
        params Dictionary<string, object?>[] points) =>
        (settings, body) =>
        {
            ShippingPrice(12_000m)(settings, body);
            body["deliveryMethods"] = new { homeDelivery = true, storePickup = true };
            body["paymentMethods"] = new { cashOnDelivery = true, transfer = true, payInStore = true };
            body["pickupPoints"] = points;
        };

    private static async Task<(JsonNode Settings, string Version)> ReadSettingsAsync(Rig rig)
    {
        var response = await rig.Fixture.Settings.GetAsync();
        var version = response.Headers.ETag!.Tag.Trim('"');
        return (await PublicStoreFixture.JsonAsync(response), version);
    }

    private static async Task<Guid> PointIdAsync(Rig rig, string name) =>
        (Guid)(await ReadSettingsAsync(rig)).Settings["pickupPoints"]!.AsArray()
            .Single(point => (string)point!["name"]! == name)!["id"]!;

    private static Dictionary<string, object?> PickupOrderBody(Rig rig, Guid pointId, string paymentMethod = "PayInStore") =>
        Body(rig, body =>
        {
            body["deliveryMethod"] = "StorePickup";
            body["pickupPointId"] = pointId;
            body["paymentMethod"] = paymentMethod;
            body["lines"] = new[] { new { variantId = rig.Variant, quantity = 5 } };
        });

    private static async Task AssertProblemAsync(HttpResponseMessage response, string code, string field)
    {
        var problem = await PublicStoreFixture.JsonAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, (string)problem["code"]!);
        Assert.Equal([field], problem["errors"]!.AsObject().Select(pair => pair.Key));
    }

    // CA-4: el pedido queda como recogida, sin flete, con pago en tienda y la copia del punto; cambiar el punto después no lo toca.
    [Fact]
    public async Task AStorePickupPayInStoreOrderIsPrepaidPagoEnTiendaWithoutFreightAndKeepsTheCopy()
    {
        await using var rig = await OpenRigAsync(tweak: PickupSettings(PickupPointBody("Bodega Centro")));
        var pointId = await PointIdAsync(rig, "Bodega Centro");
        var copy = new Modules.Quotations.Domain.OrderPickupPoint(
            "Bodega Centro", "100 Biscayne Blvd", "Miami", "Lunes a viernes 8:00 a 17:00");

        var receipt = await CreatedAsync(await SubmitWithEvidenceAsync(
            rig, "order_request_store_pickup_pay_in_store_receipt.json", PickupOrderBody(rig, pointId)));

        Assert.Equal(50_000m, (decimal)receipt["total"]!);
        Assert.Equal("PayInStore", (string)receipt["paymentMethod"]!);
        Assert.True(receipt.AsObject().ContainsKey("transfer"));
        Assert.Null(receipt["transfer"]);
        Assert.Equal(
            (copy.Name, copy.Address, copy.CityName, copy.Schedule),
            ((string)receipt["pickupPoint"]!["name"]!, (string)receipt["pickupPoint"]!["address"]!,
                (string)receipt["pickupPoint"]!["cityName"]!, (string)receipt["pickupPoint"]!["schedule"]!));
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.True(order.IsStorePickup);
        Assert.Equal(Modules.Quotations.Domain.ShippingDetails.None, order.ShippingDetails);
        Assert.Equal(
            (Modules.Quotations.Domain.PaymentMode.Prepaid, "Pago en tienda"), (order.PaymentMode, order.PaymentMethod));
        Assert.Equal(copy, order.PickupPoint);

        var (_, version) = await ReadSettingsAsync(rig);
        var renamed = PickupPointBody("Bodega Centro renombrada", isActive: false, id: pointId);
        await rig.Fixture.Settings.SaveAsync(
            rig.Fixture.Settings.Body(body => PickupSettings(renamed, PickupPointBody("Bodega Norte"))(rig.Fixture.Settings, body)),
            ifMatch: version);

        Assert.Equal(copy, (await LoadOrderAsync(rig, (Guid)receipt["id"]!)).PickupPoint);
    }

    // CA-5.
    [Fact]
    public async Task APaymentThatDoesNotFitTheDeliveryIs422AndWritesNothing()
    {
        await using var rig = await OpenRigAsync(tweak: PickupSettings(PickupPointBody("Bodega Centro")));
        var pointId = await PointIdAsync(rig, "Bodega Centro");

        var cashOnPickup = await SubmitWithEvidenceAsync(
            rig, "order_request_payment_method_not_allowed.json", PickupOrderBody(rig, pointId, "CashOnDelivery"));
        var payInStoreAtHome = await SubmitAsync(rig, Body(rig, body => body["paymentMethod"] = "PayInStore"));

        await AssertProblemAsync(cashOnPickup, "store.order.payment_method_not_allowed", "paymentMethod");
        await AssertProblemAsync(payInStoreAtHome, "store.order.payment_method_not_allowed", "paymentMethod");
        Assert.Equal(0, await OrdersAsync(rig));
    }

    // CA-5.
    [Fact]
    public async Task AnInactivePickupPointIs422PickupPointUnavailableAndWritesNothing()
    {
        await using var rig = await OpenRigAsync(tweak: PickupSettings(
            PickupPointBody("Bodega Centro"), PickupPointBody("Bodega Sur", isActive: false)));
        var inactive = await PointIdAsync(rig, "Bodega Sur");
        var customers = await rig.Fixture.CustomerRowsAsync();

        var response = await SubmitWithEvidenceAsync(
            rig, "order_request_pickup_point_unavailable.json", PickupOrderBody(rig, inactive));

        await AssertProblemAsync(response, "store.order.pickup_point_unavailable", "pickupPointId");
        Assert.Equal(0, await OrdersAsync(rig));
        Assert.Equal(customers, await rig.Fixture.CustomerRowsAsync());
    }

    // Un método de envío apagado no se crea: ni la recogida apagada ni el envío apagado.
    [Fact]
    public async Task ADisabledDeliveryMethodIs422DeliveryMethodUnavailable()
    {
        await using var rig = await OpenRigAsync();

        var pickupOff = await SubmitWithEvidenceAsync(
            rig, "order_request_delivery_method_unavailable.json", PickupOrderBody(rig, Guid.CreateVersion7(), "CashOnDelivery"));

        await AssertProblemAsync(pickupOff, "store.order.delivery_method_unavailable", "deliveryMethod");
        Assert.Equal(0, await OrdersAsync(rig));

        await using var homeOff = await OpenRigAsync(tweak: (settings, body) =>
        {
            PickupSettings(PickupPointBody("Bodega Centro"))(settings, body);
            body["deliveryMethods"] = new { homeDelivery = false, storePickup = true };
        });

        var shipped = await SubmitAsync(homeOff, Body(homeOff));

        await AssertProblemAsync(shipped, "store.order.delivery_method_unavailable", "deliveryMethod");
        Assert.Equal(0, await OrdersAsync(homeOff));
    }

    // Spec 2026-12-14 (correo opcional en el checkout): el tenant lo apaga en los ajustes de la tienda.
    private static Task<Rig> OpenRigWithOptionalEmailAsync() =>
        OpenRigAsync((_, body) => body["checkoutFields"] = new { emailRequired = false });

    private static Dictionary<string, object?> BodyWithEmail(Rig rig, string? email) =>
        Body(rig, body => body["billing"] = Billing(rig, billing => billing["email"] = email));

    [Fact]
    public async Task AnOrderWithoutEmailEntersWhenTheStoreMakesItOptional()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();

        var response = await SubmitWithEvidenceAsync(
            rig, "order_request_without_email_when_optional.json", BodyWithEmail(rig, null));

        var receipt = await CreatedAsync(response);
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Null(order.Billing!.Email);
        Assert.Equal("Complete", await rig.Fixture.ScalarAsync("SELECT completeness FROM customers.customers WHERE id = @id", order.ClientId));
        Assert.Equal("123456", await rig.Fixture.ScalarAsync("SELECT identification_number FROM customers.customers WHERE id = @id", order.ClientId));
        Assert.Null(await rig.Fixture.ScalarAsync("SELECT email FROM customers.customers WHERE id = @id", order.ClientId));
    }

    [Fact]
    public async Task AnEmptyEmailAlsoEntersWhenOptional()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();

        var receipt = await CreatedAsync(await SubmitAsync(rig, BodyWithEmail(rig, "")));

        Assert.Null((await LoadOrderAsync(rig, (Guid)receipt["id"]!)).Billing!.Email);
    }

    [Fact]
    public async Task AMalformedEmailIs422EvenWhenOptional()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();

        var response = await SubmitWithEvidenceAsync(
            rig, "order_request_malformed_email_when_optional.json", BodyWithEmail(rig, "no-es-un-correo"));

        await AssertProblemAsync(response, "validation.failed", "billing.email");
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task CreateAccountWithoutEmailIs422OnTheEmail()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();
        var body = BodyWithEmail(rig, null);
        body["createAccount"] = new { password = "una-contrasena-larga", acceptsDataPolicy = true };

        var response = await SubmitWithEvidenceAsync(rig, "order_request_create_account_without_email.json", body);

        await AssertProblemAsync(response, "validation.failed", "billing.email");
        Assert.Equal(0, await OrdersAsync(rig));
        Assert.Equal(0L, await rig.Fixture.ScalarAsync(
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'store.buyer-signup-requested.v1'"));
    }

    // D1: el pedido de la tienda sin correo se edita, se marca pagado y se factura; el asesor no inventa un correo.
    [Fact]
    public async Task AStoreOrderWithoutEmailIsEditedMarkedPaidAndInvoiced()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();
        var receipt = await CreatedAsync(await SubmitAsync(rig, BodyWithEmail(rig, null)));
        var orderId = (Guid)receipt["id"]!;
        await StoreApiHarness.SeedCallerMembershipAsync(rig.Fixture.Settings.Factory, "Quien atiende");
        using var advisor = rig.Fixture.Settings.ClientFor(
            StoreApiHarness.TenantId,
            OrdersPermissions.OrderRead,
            OrdersPermissions.OrderManage,
            OrdersPermissions.OrderApprove,
            OrdersPermissions.OrderInvoice);
        var url = $"/api/v1/tenants/{Tenant}/orders/{orderId}";
        var ct = TestContext.Current.CancellationToken;
        var detail = await PublicStoreFixture.JsonAsync(await advisor.GetAsync(url, ct));
        using var edit = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new
            {
                // El guardado exige las líneas: van las mismas que ya tiene.
                items = new[] { new { variantId = rig.Variant, quantity = 2 } },
                notes = (string?)detail["order"]!["notes"],
                billing = new
                {
                    party = new
                    {
                        name = "Ana Pérez",
                        identificationType = "CC",
                        identificationNumber = "1020304050",
                        phone = "+573001234567",
                        email = (string?)null,
                        address = "Calle 1 # 2-3",
                        country = "CO",
                        departmentId = rig.Department,
                        cityId = rig.City,
                    },
                    billingVatSurplus = false,
                },
            }),
        };
        edit.Headers.TryAddWithoutValidation("If-Match", $"\"{(long)detail["order"]!["version"]!}\"");

        var edited = await advisor.SendAsync(edit, ct);

        var editedBody = await PublicStoreFixture.JsonAsync(edited);
        Assert.True(edited.StatusCode == HttpStatusCode.OK, editedBody.ToJsonString());
        var billing = editedBody["order"]!["parties"]!.AsArray().Single(party => (string)party!["role"]! == "Billing")!;
        Assert.Equal("1020304050", (string)billing["identificationNumber"]!);
        Assert.Null(billing["email"]);
        var paid = await advisor.PostAsync($"{url}/mark-paid", content: null, ct);
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(paid));
        var invoiced = await advisor.PostAsync($"{url}/invoice", content: null, ct);
        Assert.True(invoiced.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(invoiced));
    }

    // Spec 2026-12-14 (documento opcional en el checkout): el tenant lo apaga en los ajustes de la tienda.
    private static Task<Rig> OpenRigWithOptionalDocumentAsync() =>
        OpenRigAsync((_, body) => body["checkoutFields"] = new { documentRequired = false });

    private static Dictionary<string, object?> BodyWithDocument(Rig rig, string? type, string? number) =>
        Body(rig, body => body["billing"] = Billing(rig, billing =>
        {
            billing["identificationType"] = type;
            billing["identificationNumber"] = number;
        }));

    private static async Task<object?> CustomerColumnAsync(Rig rig, string column, Guid customerId) =>
        await rig.Fixture.ScalarAsync($"SELECT {column} FROM customers.customers WHERE id = @id", customerId);

    [Fact]
    public async Task AnOrderWithoutDocumentEntersAsAnIncompleteCustomer()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();
        var seeded = await StoreApiHarness.SeedCustomerAsync(
            rig.Fixture.Settings.Factory, Tenant, "Ana Pérez", phoneE164: "+573001234567", email: "ana@test.co");
        var customersBefore = await rig.Fixture.CustomerRowsAsync();

        var response = await SubmitWithEvidenceAsync(
            rig, "order_request_without_document_when_optional.json", BodyWithDocument(rig, null, null));

        var receipt = await CreatedAsync(response);
        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Null(order.Billing!.IdentificationNumber);
        Assert.NotEqual(seeded, order.ClientId);
        Assert.Equal(customersBefore + 1, await rig.Fixture.CustomerRowsAsync());
        Assert.Equal("Incomplete", await CustomerColumnAsync(rig, "completeness", order.ClientId));
        Assert.Null(await CustomerColumnAsync(rig, "identification_number", order.ClientId));
    }

    [Fact]
    public async Task AnOrderWithoutEmailNorDocumentEntersAsAnIncompleteCustomerWithoutEmail()
    {
        await using var rig = await OpenRigAsync(
            (_, body) => body["checkoutFields"] = new { emailRequired = false, documentRequired = false });
        var body = Body(rig, body => body["billing"] = Billing(rig, billing =>
        {
            billing["email"] = null;
            billing["identificationType"] = null;
            billing["identificationNumber"] = null;
        }));

        var receipt = await CreatedAsync(await SubmitAsync(rig, body));

        var order = await LoadOrderAsync(rig, (Guid)receipt["id"]!);
        Assert.Null(await CustomerColumnAsync(rig, "email", order.ClientId));
        Assert.Null(await CustomerColumnAsync(rig, "identification_number", order.ClientId));
    }

    [Fact]
    public async Task ADocumentTypeWithoutNumberIs422OnTheNumber()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();

        var response = await SubmitWithEvidenceAsync(
            rig, "order_request_document_type_without_number.json", BodyWithDocument(rig, "CC", null));

        await AssertProblemAsync(response, "validation.failed", "billing.identificationNumber");
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task ADocumentNumberWithoutTypeIs422OnTheType()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();

        var response = await SubmitWithEvidenceAsync(
            rig, "order_request_document_number_without_type.json", BodyWithDocument(rig, null, "123456"));

        await AssertProblemAsync(response, "validation.failed", "billing.identificationType");
        Assert.Equal(0, await OrdersAsync(rig));
    }

    [Fact]
    public async Task AnOrderWithoutDocumentIs422WhenTheStoreRequiresIt()
    {
        await using var rig = await OpenRigAsync();

        var response = await SubmitAsync(rig, BodyWithDocument(rig, null, null));

        var problem = await PublicStoreFixture.JsonAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            ["billing.identificationNumber", "billing.identificationType"],
            problem["errors"]!.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal));
        Assert.Equal(0, await OrdersAsync(rig));
    }

    private static Task RequireDocumentOnBillingAsync(Rig rig, bool required) =>
        rig.Fixture.ExecuteAsync(
            $"UPDATE tenancy.tenants SET customer_document_required_on_billing = {(required ? "true" : "false")} WHERE id = @id",
            Tenant);

    private static async Task<(HttpClient Advisor, string Url)> SubmitWithoutDocumentAsync(Rig rig)
    {
        var receipt = await CreatedAsync(await SubmitAsync(rig, BodyWithDocument(rig, null, null)));
        var orderId = (Guid)receipt["id"]!;
        await StoreApiHarness.SeedCallerMembershipAsync(rig.Fixture.Settings.Factory, "Quien atiende");
        var advisor = rig.Fixture.Settings.ClientFor(
            StoreApiHarness.TenantId,
            OrdersPermissions.OrderRead,
            OrdersPermissions.OrderManage,
            OrdersPermissions.OrderApprove,
            OrdersPermissions.OrderInvoice);
        return (advisor, $"/api/v1/tenants/{Tenant}/orders/{orderId}");
    }

    private static async Task<HttpResponseMessage> PostWithEvidenceAsync(HttpClient client, string url, string evidence)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(evidence, request, null, response);
        return response;
    }

    private static async Task AssertBilledDocumentRequiredAsync(HttpResponseMessage response)
    {
        var problem = await PublicStoreFixture.JsonAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("order.order.billed_document_required", (string)problem["code"]!);
        Assert.Equal("BillingParty", (string)problem["missingOn"]!);
    }

    // CA-3: el documento se completa en la facturación del pedido.
    [Fact]
    public async Task AStoreOrderWithoutDocumentIsNotMarkedPaidUntilTheDocumentIsCompleted()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();
        await RequireDocumentOnBillingAsync(rig, true);
        var (client, url) = await SubmitWithoutDocumentAsync(rig);
        using var advisor = client;
        var ct = TestContext.Current.CancellationToken;

        await AssertBilledDocumentRequiredAsync(
            await PostWithEvidenceAsync(advisor, $"{url}/mark-paid", "order_mark_paid_store_order_without_document.json"));

        var detail = await PublicStoreFixture.JsonAsync(await advisor.GetAsync(url, ct));
        using var edit = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new
            {
                items = new[] { new { variantId = rig.Variant, quantity = 2 } },
                notes = (string?)detail["order"]!["notes"],
                billing = new
                {
                    party = new
                    {
                        name = "Ana Pérez",
                        identificationType = "CC",
                        identificationNumber = "1020304050",
                        phone = "+573001234567",
                        email = "ana@test.co",
                        address = "Calle 1 # 2-3",
                        country = "CO",
                        departmentId = rig.Department,
                        cityId = rig.City,
                    },
                    billingVatSurplus = false,
                },
            }),
        };
        edit.Headers.TryAddWithoutValidation("If-Match", $"\"{(long)detail["order"]!["version"]!}\"");
        var edited = await advisor.SendAsync(edit, ct);
        Assert.True(edited.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(edited));

        var paid = await advisor.PostAsync($"{url}/mark-paid", content: null, ct);
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(paid));
        var invoiced = await advisor.PostAsync($"{url}/invoice", content: null, ct);
        Assert.True(invoiced.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(invoiced));
    }

    [Fact]
    public async Task AStoreOrderPaidWithoutDocumentIsNotInvoicedWhileTheTenantRequiresIt()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();
        await RequireDocumentOnBillingAsync(rig, false);
        var (client, url) = await SubmitWithoutDocumentAsync(rig);
        using var advisor = client;
        var paid = await advisor.PostAsync($"{url}/mark-paid", content: null, TestContext.Current.CancellationToken);
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(paid));
        await RequireDocumentOnBillingAsync(rig, true);

        await AssertBilledDocumentRequiredAsync(
            await PostWithEvidenceAsync(advisor, $"{url}/invoice", "order_invoice_store_order_without_document.json"));
    }

    [Fact]
    public async Task AStoreOrderWithoutDocumentIsMarkedPaidWhenTheTenantDoesNotRequireIt()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();
        await RequireDocumentOnBillingAsync(rig, false);
        var (client, url) = await SubmitWithoutDocumentAsync(rig);
        using var advisor = client;

        var paid = await advisor.PostAsync($"{url}/mark-paid", content: null, TestContext.Current.CancellationToken);

        Assert.True(paid.StatusCode == HttpStatusCode.OK, await StoreApiHarness.BodyAsync(paid));
    }
}
