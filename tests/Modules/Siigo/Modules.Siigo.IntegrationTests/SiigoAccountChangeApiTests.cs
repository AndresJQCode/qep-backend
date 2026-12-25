using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Modules.Integrations.Application;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Tarjeta 0pQhlDt5: editar la conexión de Siigo con las credenciales de otra cuenta, de punta a punta con el host entero y Postgres
/// (<c>PUT /integrations/connections/{id}</c>). Siigo es el doble <see cref="FakeSiigoApi"/> como handler del cliente real: la comparación
/// lee las listas con las credenciales nuevas, no con la caché de la cuenta anterior.
/// </summary>
public sealed class SiigoAccountChangeApiTests
{
    private const string SeedInvoicePath = "/v1/invoices/seed-invoice";
    private const string OtherAccountDocumentTypes = """[{"id":99999,"code":"1","name":"Factura de otra cuenta","type":"FV","active":true}]""";
    private const string OtherAccountPaymentTypes = """[{"id":7777,"name":"Otra forma de pago","type":"Cash","active":true}]""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ConnectionRoute(Guid tenantId, Guid connectionId) =>
        $"/api/v1/tenants/{tenantId}/integrations/connections/{connectionId}";

    private static string SettingsRoute(Guid tenantId, Guid connectionId, string step = "settings") =>
        $"/api/v1/tenants/{tenantId}/siigo/connections/{connectionId}/{step}";

    private static HttpClient Manager(WebApplicationFactory<Program> factory, RegisteredTenant tenant) =>
        CreateClient(
            factory,
            tenant.OwnerUserId,
            tenant.TenantId,
            [InvoicingPermissions.SettingsManage, IntegrationsPermissions.ConnectionManage, IntegrationsPermissions.ConnectionRead, .. SeedPermissions]);

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string route, object body, string ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, route) { Content = JsonContent.Create(body) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue(ifMatch));
        return await client.SendAsync(request, Ct);
    }

    private sealed record World(
        WebApplicationFactory<Program> Factory, HttpClient Client, RegisteredTenant Tenant, Guid ConnectionId, FakeSiigoApi Siigo, string ConnectionString)
    {
        public Guid TenantId => Tenant.TenantId;

        public async Task<HttpResponseMessage> EditCredentialsAsync(string accessKey, bool? confirm = null, string? evidence = null)
        {
            // La versión de la conexión viaja en el cuerpo; el If-Match es esa versión entre comillas.
            var current = (await Client.GetFromJsonAsync<JsonObject>(ConnectionRoute(TenantId, ConnectionId), Ct))!;
            var etag = $"\"{current["version"]!.GetValue<long>()}\"";
            var body = confirm is { } value
                ? new { name = "Siigo principal", secrets = new Dictionary<string, string> { ["accessKey"] = accessKey }, confirmSiigoAccountChange = value }
                : (object)new { name = "Siigo principal", secrets = new Dictionary<string, string> { ["accessKey"] = accessKey } };
            var response = await PutAsync(Client, ConnectionRoute(TenantId, ConnectionId), body, etag);
            if (evidence is not null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, ConnectionRoute(TenantId, ConnectionId));
                await ApiEvidence.WriteAsync(evidence, request, body, response);
            }

            return response;
        }

        public Task<long> ConnectionVersionAsync() =>
            ScalarAsync<long>(ConnectionString, "SELECT version FROM integrations.connections WHERE id = @id", ("id", ConnectionId));

        // DBNull no se lee como texto: un comprobante borrado sale como null.
        public async Task<string?> SavedDocumentTypeAsync() =>
            await ScalarAsync<object>(ConnectionString, "SELECT document_type_id FROM siigo.settings WHERE connection_id = @id", ("id", ConnectionId)) is string id
                ? id
                : null;

        public Task<long> SettingsVersionAsync() =>
            ScalarAsync<long>(ConnectionString, "SELECT version FROM siigo.settings WHERE connection_id = @id", ("id", ConnectionId));
    }

    /// <summary>Una conexión con la fila de configuración creada pero sin comprobante ni formas de pago guardados.</summary>
    private static async Task<World> ArrangeConnectionWithoutSavedIdsAsync(TestDatabase database)
    {
        var siigo = new FakeSiigoApi();
        var connectionString = database.GetConnectionString();
        var factory = FactoryFor(connectionString, siigo);
        var tenant = await RegisterTenantAsync(factory);
        await EnableSiigoAsync(connectionString, tenant.TenantId);
        var connectionId = await LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo principal");
        var client = Manager(factory, tenant);
        (await client.GetAsync(SettingsRoute(tenant.TenantId, connectionId), Ct)).EnsureSuccessStatusCode();
        return new World(factory, client, tenant, connectionId, siigo, connectionString);
    }

    /// <summary>Una conexión con la configuración guardada: comprobante 24446 y la forma de pago 5101 de la cuenta de las pruebas.</summary>
    private static async Task<World> ArrangeConfiguredAsync(TestDatabase database)
    {
        var world = await ArrangeConnectionWithoutSavedIdsAsync(database);
        var (client, tenant, connectionId) = (world.Client, world.Tenant, world.ConnectionId);
        (await PutAsync(
            client,
            SettingsRoute(tenant.TenantId, connectionId, "document"),
            new { documentTypeId = "24446", costCenterId = "11", warehouseId = "3", sendToDian = true, sendMail = true, freightSeparateInvoice = true, freightProductCode = "FLETE" },
            "\"0\"")).EnsureSuccessStatusCode();
        (await PutAsync(
            client,
            SettingsRoute(tenant.TenantId, connectionId, "payments"),
            new { accounts = Array.Empty<object>(), creditPaymentTypeId = "5101", creditDays = 30, cashOnDeliveryPaymentTypeId = "5101", defaultPaymentTypeId = "5101" },
            "\"1\"")).EnsureSuccessStatusCode();
        return world;
    }

    private static void SwitchToAnotherAccount(FakeSiigoApi siigo)
    {
        siigo.On("/v1/document-types", HttpStatusCode.OK, OtherAccountDocumentTypes);
        siigo.On("/v1/payment-types", HttpStatusCode.OK, OtherAccountPaymentTypes);
    }

    [Fact]
    public async Task AnotherAccountWithoutConfirmationIs409WithTheMismatchesAndSavesNothing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var world = await ArrangeConfiguredAsync(database);
        using var factory = world.Factory;
        using var client = world.Client;
        SwitchToAnotherAccount(world.Siigo);
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync("clave-otra-cuenta-SENTINEL");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("clave-otra-cuenta-SENTINEL", raw, StringComparison.Ordinal);
        var problem = JsonNode.Parse(raw)!.AsObject();
        Assert.Equal("siigo.connection.account_changed", problem["code"]!.GetValue<string>());
        var mismatches = problem["mismatches"]!.AsArray().Select(item => item!.AsObject()).ToList();
        Assert.Equal(
            [("documentType", "24446"), ("paymentType", "5101")],
            mismatches.Select(item => (item["kind"]!.GetValue<string>(), item["id"]!.GetValue<string>())));
        Assert.All(mismatches, item => Assert.Equal(["kind", "id"], item.Select(pair => pair.Key)));
        Assert.Equal(connectionVersion, await world.ConnectionVersionAsync());
        Assert.Equal(settingsVersion, await world.SettingsVersionAsync());
        Assert.Equal("24446", await world.SavedDocumentTypeAsync());
    }

    [Fact]
    public async Task AnotherAccountWithConfirmationSavesTheCredentialsAndResetsTheConfigurationAtomically()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var world = await ArrangeConfiguredAsync(database);
        using var factory = world.Factory;
        using var client = world.Client;
        SwitchToAnotherAccount(world.Siigo);
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync("clave-otra-cuenta-SENTINEL", confirm: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(connectionVersion + 1, await world.ConnectionVersionAsync());
        Assert.Equal(settingsVersion + 1, await world.SettingsVersionAsync());
        Assert.Null(await world.SavedDocumentTypeAsync());
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM siigo.settings WHERE connection_id = @id AND (credit_payment_type_id IS NOT NULL OR default_payment_type_id IS NOT NULL OR cash_on_delivery_payment_type_id IS NOT NULL OR credit_days IS NOT NULL OR freight_product_code IS NOT NULL)",
                ("id", world.ConnectionId)));
        // Lo que no es de la cuenta se conserva.
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM siigo.settings WHERE connection_id = @id AND send_to_dian AND send_mail AND freight_separate_invoice",
                ("id", world.ConnectionId)));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM audit.entries WHERE action = 'siigo.settings.account_reset' AND resource_id = @id",
                ("id", world.ConnectionId.ToString())));

        var settings = (await world.Client.GetFromJsonAsync<JsonObject>(SettingsRoute(world.TenantId, world.ConnectionId), Ct))!;
        var steps = settings["readiness"]!.AsArray().Select(step => step!.AsObject()).ToDictionary(
            step => step["step"]!.GetValue<string>(), step => step["complete"]!.GetValue<bool>());
        Assert.False(steps["Document"]);
        Assert.False(steps["Taxes"]);
        Assert.False(steps["Payments"]);
        Assert.False(steps["Sellers"]);
    }

    [Fact]
    public async Task TheSameAccountWithANewKeyKeepsTheConfigurationEvenWithTheConfirmationFlag()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var world = await ArrangeConfiguredAsync(database);
        using var factory = world.Factory;
        using var client = world.Client;
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync("clave-rotada-SENTINEL", confirm: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("24446", await world.SavedDocumentTypeAsync());
        Assert.Equal(settingsVersion, await world.SettingsVersionAsync());
        Assert.Equal(
            0L,
            await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM audit.entries WHERE action = 'siigo.settings.account_reset'"));
    }

    [Fact]
    public async Task AnAccountChangeOnAConnectionWithInvoicesIsRefusedAndKeepsEverything()
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConfiguredAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        SwitchToAnotherAccount(world.Siigo);
        world.Siigo.On(SeedInvoicePath, HttpStatusCode.NotFound, "{}");
        await ExecuteAsync(world.ConnectionString, InsertCreatedInvoiceSql, InvoiceParameters(world));
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync(
            "clave-otra-cuenta-SENTINEL", confirm: true, evidence: "siigo_account_change_with_invoices.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal("integrations.connection.has_invoices", problem["code"]!.GetValue<string>());
        await AssertNothingChangedAsync(world, connectionVersion, settingsVersion);
    }

    [Fact]
    public async Task RotatingTheKeyOfTheSameAccountWithADeactivatedPaymentTypeSavesIt()
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConfiguredAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        // La 5101 se desactivó en Siigo: la lista sólo trae las activas.
        world.Siigo.On("/v1/payment-types", HttpStatusCode.OK, "[]");
        world.Siigo.On(SeedInvoicePath, HttpStatusCode.OK, """{"id":"seed-invoice","annulled":false}""");
        await ExecuteAsync(world.ConnectionString, InsertCreatedInvoiceSql, InvoiceParameters(world));
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync(
            "clave-rotada-SENTINEL", evidence: "siigo_same_account_key_rotation_with_invoices.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(connectionVersion + 1, await world.ConnectionVersionAsync());
        await AssertConfigurationKeptAsync(world, settingsVersion);
    }

    [Fact]
    public async Task AnAccountChangeWithInvoicesAndNoSavedIdsIsRefused()
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConnectionWithoutSavedIdsAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        SwitchToAnotherAccount(world.Siigo);
        world.Siigo.On(SeedInvoicePath, HttpStatusCode.NotFound, "{}");
        await ExecuteAsync(world.ConnectionString, InsertCreatedInvoiceSql, InvoiceParameters(world));
        var connectionVersion = await world.ConnectionVersionAsync();

        var response = await world.EditCredentialsAsync(
            "clave-otra-cuenta-SENTINEL", confirm: true, evidence: "siigo_account_change_with_invoices_and_no_saved_ids.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal("integrations.connection.has_invoices", problem["code"]!.GetValue<string>());
        Assert.Equal(connectionVersion, await world.ConnectionVersionAsync());
        var connection = (await world.Client.GetFromJsonAsync<JsonObject>(ConnectionRoute(world.TenantId, world.ConnectionId), Ct))!;
        Assert.Contains("api@siigo-test.example.co", connection.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACredentialsChangeWithOnlyInvoicesInFlightIsRefused()
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConfiguredAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        await ExecuteAsync(world.ConnectionString, InsertUnknownInvoiceSql, InvoiceParameters(world));
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync(
            "clave-rotada-SENTINEL", evidence: "siigo_credentials_change_with_invoices_in_flight.json");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal("integrations.connection.has_invoices", problem["code"]!.GetValue<string>());
        await AssertNothingChangedAsync(world, connectionVersion, settingsVersion);
        Assert.DoesNotContain(world.Siigo.Calls, call => call.Path.StartsWith("/v1/invoices", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASiigoOutageLookingUpTheInvoiceSavesNothing()
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConfiguredAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        world.Siigo.On(SeedInvoicePath, HttpStatusCode.ServiceUnavailable, "{}");
        await ExecuteAsync(world.ConnectionString, InsertCreatedInvoiceSql, InvoiceParameters(world));
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();

        var response = await world.EditCredentialsAsync("clave-rotada-SENTINEL");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await AssertNothingChangedAsync(world, connectionVersion, settingsVersion);
    }

    /// <summary>Se preguntan las tres emitidas más recientes, de la más nueva a la más vieja: la tercera todavía prueba la cuenta y la
    /// cuarta ya no se pregunta.</summary>
    [Theory]
    [InlineData("inv-2", HttpStatusCode.OK, new[] { "inv-4", "inv-3", "inv-2" })]
    [InlineData("inv-1", HttpStatusCode.Conflict, new[] { "inv-4", "inv-3", "inv-2" })]
    public async Task OnlyTheThreeLatestIssuedInvoicesProveTheAccount(string held, HttpStatusCode expected, string[] asked)
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConfiguredAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        // inv-4 es la más nueva. Se siembran desordenadas para que el orden salga de created_at y no de la inserción.
        foreach (var (id, minutesAgo) in new[] { ("inv-2", 30), ("inv-4", 10), ("inv-1", 40), ("inv-3", 20) })
        {
            world.Siigo.On(
                $"/v1/invoices/{id}",
                id == held ? HttpStatusCode.OK : HttpStatusCode.NotFound,
                id == held ? $$"""{"id":"{{id}}","annulled":false}""" : "{}");
            await ExecuteAsync(
                world.ConnectionString,
                InsertIssuedInvoiceSql,
                [.. InvoiceParameters(world), ("id", id), ("minutes", minutesAgo)]);
        }

        var response = await world.EditCredentialsAsync("clave-rotada-SENTINEL");

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(
            asked.Select(id => $"/v1/invoices/{id}"),
            world.Siigo.Calls.Where(call => call.Path.StartsWith("/v1/invoices/", StringComparison.Ordinal)).Select(call => call.Path));
    }

    /// <summary>La primera factura llega entre la comprobación y el guardado: la prueba hace de emisión en curso, sostiene el candado
    /// compartido de la asignación y guarda su factura antes de soltarlo.</summary>
    [Fact]
    public async Task AnAccountChangeWaitsForAnIssueInCourseAndIsRefused()
    {
        await using var lease = await RentAsync();
        var world = await ArrangeConfiguredAsync(lease.Database);
        using var factory = world.Factory;
        using var client = world.Client;
        SwitchToAnotherAccount(world.Siigo);
        var company = Guid.CreateVersion7();
        await ExecuteAsync(
            world.ConnectionString,
            """
            INSERT INTO invoicing.company_providers (tenant_id, company_id, provider_key, connection_id, version, created_at, updated_at)
            VALUES (@tenant, @company, 'siigo', @connection, 1, now(), now())
            """,
            ("tenant", world.TenantId),
            ("company", company),
            ("connection", world.ConnectionId));
        var connectionVersion = await world.ConnectionVersionAsync();
        var settingsVersion = await world.SettingsVersionAsync();
        var key = InvoicingAssignmentLock.KeyFor(world.TenantId, company);
        await using var holder = new NpgsqlConnection(world.ConnectionString);
        await holder.OpenAsync(Ct);
        await using var issue = await holder.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock_shared(hashtextextended(@key, 0))", holder, issue))
        {
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync(Ct);
        }

        var editing = world.EditCredentialsAsync("clave-otra-cuenta-SENTINEL", confirm: true);
        var waiting = 0L;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (waiting == 0 && !editing.IsCompleted && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
            waiting = await ScalarAsync<long>(
                world.ConnectionString,
                """
                SELECT count(*) FROM pg_locks l
                WHERE l.locktype = 'advisory' AND NOT l.granted
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                  AND ((l.classid::bigint << 32) | l.objid::bigint) = hashtextextended(@key, 0)
                """,
                ("key", key));
        }

        Assert.True(waiting > 0, "the edit did not wait for the assignment lock");
        await using (var insert = new NpgsqlCommand(InsertCreatedInvoiceSql, holder, issue))
        {
            foreach (var (name, value) in InvoiceParameters(world))
            {
                insert.Parameters.AddWithValue(name, value);
            }

            await insert.ExecuteNonQueryAsync(Ct);
        }

        await issue.CommitAsync(Ct);
        var response = await editing;

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        Assert.Equal("integrations.connection.has_invoices", problem["code"]!.GetValue<string>());
        await AssertNothingChangedAsync(world, connectionVersion, settingsVersion);
    }

    // Una factura creada en la conexión, sin pasar por la emisión.
    private const string InsertCreatedInvoiceSql =
        """
        INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
            order_id, kind, status, idempotency_key, request_json, error_code, attempts, order_version, order_changed, sending_since,
            created_by, created_at, updated_at, provider_invoice_id, number)
        VALUES (gen_random_uuid(), @tenant, 'siigo', @connection, interval '24 hours', interval '8 minutes', interval '10 minutes',
            gen_random_uuid(), 'Order', 'Created', 'seed-account-change', '{}', NULL, 1, 1, false, NULL, gen_random_uuid(),
            now() - interval '10 minutes', now() - interval '5 minutes', 'seed-invoice', 'FV-1-123')
        """;

    // Una factura emitida con el id de Siigo y la antigüedad que la prueba diga.
    private const string InsertIssuedInvoiceSql =
        """
        INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
            order_id, kind, status, idempotency_key, request_json, error_code, attempts, order_version, order_changed, sending_since,
            created_by, created_at, updated_at, provider_invoice_id, number)
        VALUES (gen_random_uuid(), @tenant, 'siigo', @connection, interval '24 hours', interval '8 minutes', interval '10 minutes',
            gen_random_uuid(), 'Order', 'Created', 'seed-' || @id, '{}', NULL, 1, 1, false, NULL, gen_random_uuid(),
            now() - make_interval(mins => @minutes), now(), @id, 'FV-1-123')
        """;

    // Una factura por confirmar: saliendo sin respuesta, así que no tiene id ni número de Siigo.
    private const string InsertUnknownInvoiceSql =
        """
        INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
            order_id, kind, status, idempotency_key, request_json, error_code, attempts, order_version, order_changed, sending_since,
            created_by, created_at, updated_at, provider_invoice_id, number)
        VALUES (gen_random_uuid(), @tenant, 'siigo', @connection, interval '24 hours', interval '8 minutes', interval '10 minutes',
            gen_random_uuid(), 'Order', 'Unknown', 'seed-account-change', '{}', NULL, 1, 1, false, NULL, gen_random_uuid(),
            now() - interval '10 minutes', now() - interval '5 minutes', NULL, NULL)
        """;

    private static (string Name, object Value)[] InvoiceParameters(World world) =>
        [("tenant", world.TenantId), ("connection", world.ConnectionId)];

    private static async Task AssertNothingChangedAsync(World world, long connectionVersion, long settingsVersion)
    {
        Assert.Equal(connectionVersion, await world.ConnectionVersionAsync());
        var connection = (await world.Client.GetFromJsonAsync<JsonObject>(ConnectionRoute(world.TenantId, world.ConnectionId), Ct))!;
        Assert.Contains("api@siigo-test.example.co", connection.ToJsonString(), StringComparison.Ordinal);
        await AssertConfigurationKeptAsync(world, settingsVersion);
    }

    private static async Task AssertConfigurationKeptAsync(World world, long settingsVersion)
    {
        Assert.Equal(settingsVersion, await world.SettingsVersionAsync());
        Assert.Equal("24446", await world.SavedDocumentTypeAsync());
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                world.ConnectionString,
                "SELECT count(*) FROM siigo.settings WHERE connection_id = @id AND credit_payment_type_id = '5101' AND default_payment_type_id = '5101'",
                ("id", world.ConnectionId)));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM audit.entries WHERE action = 'siigo.settings.account_reset'"));
    }

    [Fact]
    public async Task ASiigoOutageReadingTheListsSavesNothing()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var world = await ArrangeConfiguredAsync(database);
        using var factory = world.Factory;
        using var client = world.Client;
        // Las credenciales nuevas no tienen listas en caché (la huella es otra): Siigo está caído para ellas.
        world.Siigo.On("/v1/document-types", HttpStatusCode.ServiceUnavailable, "{}");
        var connectionVersion = await world.ConnectionVersionAsync();

        var response = await world.EditCredentialsAsync("clave-nueva-SENTINEL", confirm: true);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(connectionVersion, await world.ConnectionVersionAsync());
        Assert.Equal("24446", await world.SavedDocumentTypeAsync());
    }
}
