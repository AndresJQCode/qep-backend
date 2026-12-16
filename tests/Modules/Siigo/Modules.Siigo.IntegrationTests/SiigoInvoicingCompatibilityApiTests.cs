using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;
using Qep.Testing;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 (Facturación electrónica, rebanada 1), bloque 3: las rutas <c>/siigo…</c> que el frontend viejo todavía usa conviven con
/// la asignación común de Invoicing. La ruta vieja <c>PUT /siigo/connections/{id}/company</c> escribe en la misma asignación que la nueva
/// (CA-5), Siigo emite con la asignación vigente (CA-5) y nadie pierde acceso con los permisos viejos ni con los nuevos (CA-1, CA-2).
/// Datos inventados: «Café La Montaña SAS» y «Distribuidora Norte SAS», conexiones «Siigo principal» y «Siigo norte».
/// </summary>
public sealed class SiigoInvoicingCompatibilityApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string SiigoRoute(Guid tenantId, Guid connectionId, string step = "settings") =>
        $"/api/v1/tenants/{tenantId}/siigo/connections/{connectionId}/{step}";

    private static string InvoicingRoute(Guid tenantId) => $"/api/v1/tenants/{tenantId}/invoicing/companies";

    private static async Task<(HttpRequestMessage Request, HttpResponseMessage Response)> PutAsync(
        HttpClient client, string route, object body, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, route) { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue(ifMatch));
        }

        return (request, await client.SendAsync(request, Ct));
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>();

    /// <summary>Un tenant con <c>siigo</c> e <c>invoicing</c> prendidos, dos conexiones de Siigo y dos empresas, y un cliente con los
    /// permisos de configuración de los dos módulos.</summary>
    private sealed class World : IDisposable
    {
        private readonly bool _ownsFactory;

        private World(
            WebApplicationFactory<Program> factory,
            RegisteredTenant tenant,
            string connectionString,
            Guid main,
            Guid north,
            Guid cafe,
            Guid distributor,
            HttpClient client,
            bool ownsFactory)
        {
            _ownsFactory = ownsFactory;
            Factory = factory;
            Tenant = tenant;
            ConnectionString = connectionString;
            MainConnection = main;
            NorthConnection = north;
            CafeCompany = cafe;
            NorthCompany = distributor;
            Client = client;
        }

        public WebApplicationFactory<Program> Factory { get; }

        public RegisteredTenant Tenant { get; }

        public Guid TenantId => Tenant.TenantId;

        public string ConnectionString { get; }

        /// <summary>«Siigo principal».</summary>
        public Guid MainConnection { get; }

        /// <summary>«Siigo norte».</summary>
        public Guid NorthConnection { get; }

        /// <summary>«Café La Montaña SAS».</summary>
        public Guid CafeCompany { get; }

        /// <summary>«Distribuidora Norte SAS».</summary>
        public Guid NorthCompany { get; }

        public HttpClient Client { get; }

        public static async Task<World> ArrangeAsync(TestDatabase database, WebApplicationFactory<Program>? factory = null)
        {
            var connectionString = database.GetConnectionString();
            factory ??= FactoryFor(connectionString);
            var tenant = await RegisterTenantAsync(factory);
            return await ArrangeAsync(factory, connectionString, tenant, ownsFactory: true);
        }

        /// <summary>Otro tenant en el mismo host, para comparar la ruta nueva contra la vieja con las mismas condiciones.</summary>
        public static async Task<World> ArrangeAnotherTenantAsync(World first)
        {
            var tenant = await RegisterTenantAsync(first.Factory);
            return await ArrangeAsync(first.Factory, first.ConnectionString, tenant, ownsFactory: false);
        }

        private static async Task<World> ArrangeAsync(WebApplicationFactory<Program> factory, string connectionString, RegisteredTenant tenant, bool ownsFactory)
        {
            await EnableSiigoAsync(connectionString, tenant.TenantId);
            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES (@tenantId, 'invoicing', now(), 'manual')
                ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
                """,
                ("tenantId", tenant.TenantId));
            var main = await LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo principal");
            var north = await LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo norte");
            var client = CreateClient(
                factory,
                tenant.OwnerUserId,
                tenant.TenantId,
                [SiigoPermissions.SettingsManage, InvoicingPermissions.SettingsManage, .. SeedPermissions]);
            var cafe = await CreateCompanyAsync(client, tenant.TenantId, "Café La Montaña SAS");
            var distributor = await CreateCompanyAsync(client, tenant.TenantId, "Distribuidora Norte SAS");
            return new World(factory, tenant, connectionString, main, north, cafe.Id, distributor.Id, client, ownsFactory);
        }

        public Task<(HttpRequestMessage Request, HttpResponseMessage Response)> PutOldRouteAsync(
            Guid connectionId, Guid companyId, string ifMatch) =>
            PutAsync(Client, SiigoRoute(TenantId, connectionId, "company"), new { companyId }, ifMatch);

        /// <summary>La fila de esa empresa en <c>GET /invoicing/companies</c>, tal como la pantalla nueva la lee.</summary>
        public async Task<JsonElement> InvoicingRowAsync(Guid companyId)
        {
            var response = await Client.GetAsync(InvoicingRoute(TenantId), Ct);
            await EnsureSuccessAsync(response);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            return body.GetProperty("companies").EnumerateArray().Single(row => row.GetProperty("companyId").GetGuid() == companyId);
        }

        /// <summary>Lo guardado en las dos tablas para la empresa: lo que escribe Invoicing y lo que espeja Siigo.</summary>
        public async Task<(string? ProviderKey, Guid? ConnectionId, long Version)> AssignmentRowAsync(Guid companyId)
        {
            await using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new Npgsql.NpgsqlCommand(
                "SELECT provider_key, connection_id, version FROM invoicing.company_providers WHERE tenant_id = @tenant AND company_id = @company",
                connection);
            command.Parameters.AddWithValue("tenant", TenantId);
            command.Parameters.AddWithValue("company", companyId);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct), "The company has no row in invoicing.company_providers.");
            return (
                await reader.IsDBNullAsync(0, Ct) ? null : reader.GetString(0),
                await reader.IsDBNullAsync(1, Ct) ? null : reader.GetGuid(1),
                reader.GetInt64(2));
        }

        public async Task<Guid?> MirrorOfAsync(Guid connectionId)
        {
            await using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new Npgsql.NpgsqlCommand(
                "SELECT company_id FROM siigo.settings WHERE connection_id = @connection", connection);
            command.Parameters.AddWithValue("connection", connectionId);
            var value = await command.ExecuteScalarAsync(Ct);
            return value is null or DBNull ? null : (Guid)value;
        }

        public Task<long> SettingsVersionAsync(Guid connectionId) =>
            ScalarAsync<long>(
                ConnectionString, "SELECT version FROM siigo.settings WHERE connection_id = @connection", ("connection", connectionId));

        /// <summary>Una factura de Siigo sembrada a mano (<c>Pending</c> o <c>Unknown</c>) de un pedido inventado, sin llamar a Siigo.</summary>
        public async Task SeedOpenInvoiceAsync(Guid connectionId, string status)
        {
            var orderId = Guid.CreateVersion7();
            await ExecuteAsync(
                ConnectionString,
                """
                INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                    order_id, kind, status, idempotency_key, request_json, error_code, attempts, order_version, order_changed, sending_since,
                    created_by, created_at, updated_at)
                VALUES (gen_random_uuid(), @tenant, 'siigo', @connection, interval '24 hours', interval '8 minutes', interval '10 minutes',
                    @order, 'Order', @status, @key, '{}', NULL,
                    1, 1, false, CASE WHEN @status = 'Pending' THEN now() - interval '5 minutes' END, gen_random_uuid(),
                    now() - interval '10 minutes', now() - interval '5 minutes')
                """,
                ("tenant", TenantId),
                ("connection", connectionId),
                ("order", orderId),
                ("status", status),
                ("key", $"seed-{orderId:N}"[..24]));
        }

        public async Task AssignOkAsync(Guid connectionId, Guid companyId, string ifMatch)
        {
            var (request, response) = await PutOldRouteAsync(connectionId, companyId, ifMatch);
            using (request)
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }

        public void Dispose()
        {
            Client.Dispose();
            if (_ownsFactory)
            {
                Factory.Dispose();
            }
        }
    }

    /// <summary>El mundo de facturación de Siigo (pedido pagado, conexión configurada) con <c>invoicing</c> prendido.</summary>
    private static async Task<SiigoInvoicingHarness.InvoicingWorld> ArrangeInvoicingAsync(TestDatabase database, string currency = "COP")
    {
        var world = await SiigoInvoicingHarness.ArrangeAsync(database, currency: currency);
        await ExecuteAsync(
            world.ConnectionString,
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, 'invoicing', now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            ("tenantId", world.TenantId));
        return world;
    }

    /// <summary>Un cliente que sólo configura Facturación electrónica.</summary>
    private static HttpClient InvoicingManager(SiigoInvoicingHarness.InvoicingWorld world) =>
        CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, InvoicingPermissions.SettingsManage);

    /// <summary>La versión que <c>GET /invoicing/companies</c> da para la empresa: la que va en <c>If-Match</c>.</summary>
    private static async Task<long> VersionOfAsync(HttpClient client, Guid tenantId, Guid companyId)
    {
        var response = await client.GetAsync(InvoicingRoute(tenantId), Ct);
        await EnsureSuccessAsync(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return body.GetProperty("companies").EnumerateArray()
            .Single(row => row.GetProperty("companyId").GetGuid() == companyId).GetProperty("version").GetInt64();
    }

    // Spec 2026-12-15 (CA-5): quien emite lee la asignación vigente de Invoicing; con otra conexión asignada, la factura sale por ella.
    [Fact]
    public async Task InvoicingFollowsTheCurrentAssignment()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        var north = await LinkSiigoConnectionAsync(world.Factory, world.TenantId, "Siigo norte");
        await SiigoInvoicingHarness.ConfigureConnectionAsync(world, north);
        using var manager = InvoicingManager(world);

        var version = await VersionOfAsync(manager, world.TenantId, world.Company.Id);
        var (request, response) = await PutAsync(
            manager, $"{InvoicingRoute(world.TenantId)}/{world.Company.Id}/provider", new { connectionId = north }, $"\"{version}\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var preview = await SiigoInvoicingHarness.ReadAsync(await world.Client.GetAsync(world.BaseRoute + "/preview", Ct));
        Assert.Empty(preview.GetProperty("missing").EnumerateArray());
        await SiigoInvoicingHarness.IssueRowsThroughBatchAsync(world);

        Assert.Equal(
            north,
            await ScalarAsync<Guid>(world.ConnectionString, "SELECT connection_id FROM invoicing.invoices WHERE order_id = @id", ("id", world.OrderId)));
    }

    // Spec 2026-12-15 §2 («Espejo»): la fuente de verdad para emitir es Invoicing; siigo.settings.company_id sólo la refleja. Sin
    // asignación vigente la empresa del pedido no tiene con qué conexión facturar, aunque el espejo todavía nombre una.
    [Fact]
    public async Task TheEmissionReadsTheAssignmentOfInvoicingNotTheMirror()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        // El proveedor se quita sin pasar por la ruta (que también limpiaría el espejo): queda sólo el espejo diciendo que factura.
        await ExecuteAsync(
            world.ConnectionString,
            "UPDATE invoicing.company_providers SET provider_key = NULL, connection_id = NULL, version = version + 1 WHERE tenant_id = @tenant",
            ("tenant", world.TenantId));
        Assert.Equal(
            world.Company.Id,
            await ScalarAsync<Guid>(world.ConnectionString, "SELECT company_id FROM siigo.settings WHERE connection_id = @id", ("id", world.ConnectionId)));

        var preview = await world.Client.GetAsync(world.BaseRoute + "/preview", Ct);
        var availability = await SiigoInvoicingHarness.ReadAsync(await world.Client.GetAsync(world.BaseRoute + "/availability", Ct));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, preview.StatusCode);
        Assert.Equal("siigo.invoice.no_connection", await CodeAsync(preview));
        Assert.False(availability.GetProperty("available").GetBoolean());
        Assert.Equal("siigo.invoice.no_connection", availability.GetProperty("reason").GetString());
        Assert.Equal(0L, await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM invoicing.invoices"));
    }

    // Tarjeta 520 (CA-1): las tres miran las precondiciones en el orden de la emisión (pedido, empresa, conexión y después lo que decide el
    // Proveedor de facturación), así que un mismo pedido da un mismo código. Sin la conexión, el pedido en USD dice que falta la conexión; con ella, la moneda.
    [Theory]
    [InlineData("NoConnection", "siigo.invoice.no_connection")]
    [InlineData("Currency", "siigo.invoice.currency_unsupported")]
    public async Task AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder(string shape, string expected)
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database, currency: "USD");
        if (shape == "NoConnection")
        {
            await ExecuteAsync(
                world.ConnectionString,
                "UPDATE invoicing.company_providers SET provider_key = NULL, connection_id = NULL, version = version + 1 WHERE tenant_id = @tenant",
                ("tenant", world.TenantId));
        }

        using var availabilityRequest = new HttpRequestMessage(HttpMethod.Get, world.BaseRoute + "/availability");
        using var availability = await world.Client.SendAsync(availabilityRequest, Ct);
        using var previewRequest = new HttpRequestMessage(HttpMethod.Get, world.BaseRoute + "/preview");
        using var preview = await world.Client.SendAsync(previewRequest, Ct);
        if (shape == "NoConnection")
        {
            await ApiEvidence.WriteAsync("siigo_invoice_availability_usd_no_connection.json", availabilityRequest, null, availability);
            await ApiEvidence.WriteAsync("siigo_invoice_preview_usd_no_connection.json", previewRequest, null, preview);
        }

        var item = await SiigoInvoicingHarness.RunBatchOfOneAsync(world);

        Assert.Equal(HttpStatusCode.OK, availability.StatusCode);
        var body = await availability.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.False(body.GetProperty("available").GetBoolean());
        Assert.Equal(expected, body.GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, preview.StatusCode);
        Assert.Equal(expected, await CodeAsync(preview));
        Assert.Equal("Skipped", item.GetProperty("status").GetString());
        Assert.Equal(expected, item.GetProperty("errorCode").GetString());
        Assert.Equal(0L, await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM invoicing.invoices"));
    }

    /// <summary>La promesa de <see cref="InvoicePreparationMode.Check"/>: prepara el borrador sin escribir nada en el Proveedor de facturación. La usa la
    /// vista previa neutra <c>GET …/electronic-invoices/preview</c> (tarjeta 503); si termina sin usarlo, sale junto con esta prueba.</summary>
    [Fact]
    public async Task ACheckPreparationThroughTheProviderPortNeverWritesInSiigo()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        var (providerKey, connectionId) = (
            await ScalarAsync<string>(
                world.ConnectionString, "SELECT provider_key FROM invoicing.company_providers WHERE tenant_id = @tenant AND company_id = @company",
                ("tenant", world.TenantId), ("company", world.Company.Id)),
            world.ConnectionId);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetServices<IInvoicingProvider>().Single(candidate => candidate.Key == providerKey);

        var preparation = await provider.PrepareAsync(
            new InvoicePreparationRequest(world.TenantId, connectionId, world.OrderId, [], InvoicePreparationMode.Check), Ct);

        var ready = Assert.IsType<InvoicePreparation.Ready>(preparation);
        Assert.NotEmpty(ready.Drafts);
        Assert.DoesNotContain(world.Siigo.Calls, call => call.Path == "/v1/customers");
    }

    [Fact]
    public async Task ThePreviewNeverWritesInSiigo()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);

        using var preview = await world.Client.GetAsync(world.BaseRoute + "/preview", Ct);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.DoesNotContain(world.Siigo.Calls, call => call.Path == "/v1/customers");
    }

    private static readonly string[] NewPermissions =
        [InvoicingPermissions.SettingsManage, InvoicingPermissions.InvoiceIssue, InvoicingPermissions.CallsRead];

    private static readonly string[] OldPermissions =
        [SiigoPermissions.SettingsManage, SiigoPermissions.InvoiceIssue, SiigoPermissions.CallsRead];

    /// <summary>Las tres rutas de Siigo que cada permiso protege: la configuración, la vista previa de la factura y las llamadas fallidas.</summary>
    private static string[] SiigoRoutes(SiigoInvoicingHarness.InvoicingWorld world) =>
    [
        SiigoRoute(world.TenantId, world.ConnectionId),
        $"{world.BaseRoute}/preview",
        $"/api/v1/tenants/{world.TenantId}/siigo/call-failures",
    ];

    private static async Task<HttpStatusCode[]> StatusesAsync(HttpClient client, IEnumerable<string> routes)
    {
        var statuses = new List<HttpStatusCode>();
        foreach (var route in routes)
        {
            using var response = await client.GetAsync(route, Ct);
            statuses.Add(response.StatusCode);
        }

        return [.. statuses];
    }

    // CA-2: un rol que sólo tiene los permisos nuevos usa las rutas /siigo equivalentes.
    [Fact]
    public async Task ARoleWithOnlyTheNewPermissionsUsesTheSiigoRoutes()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        using var client = CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, NewPermissions);

        using var request = new HttpRequestMessage(HttpMethod.Get, SiigoRoute(world.TenantId, world.ConnectionId));
        using (var settings = await client.SendAsync(request, Ct))
        {
            await ApiEvidence.WriteAsync("siigo_settings_with_invoicing_permission.json", request, null, settings);
            Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
            var body = (await settings.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
            Assert.Equal(world.Company.Id, body["companyId"]!.GetValue<Guid>());
        }

        Assert.All(await StatusesAsync(client, SiigoRoutes(world)), status => Assert.Equal(HttpStatusCode.OK, status));
    }

    // CA-1: el frontend viejo, con los permisos de siempre, sigue entrando.
    [Fact]
    public async Task ARoleWithOnlyTheOldPermissionsStillWorks()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        using var client = CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, OldPermissions);

        Assert.All(await StatusesAsync(client, SiigoRoutes(world)), status => Assert.Equal(HttpStatusCode.OK, status));
    }

    [Fact]
    public async Task WithOnlyTheInvoicingModuleTheSiigoRoutesAnswer()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        await ExecuteAsync(
            world.ConnectionString,
            "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = @tenant AND module_key = 'siigo'",
            ("tenant", world.TenantId));
        using var client = CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, NewPermissions);

        Assert.All(await StatusesAsync(client, SiigoRoutes(world)), status => Assert.Equal(HttpStatusCode.OK, status));
    }

    [Fact]
    public async Task WithNeitherModuleTheSiigoRoutesAre403()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        await ExecuteAsync(
            world.ConnectionString,
            "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = @tenant AND module_key IN ('siigo', 'invoicing')",
            ("tenant", world.TenantId));
        using var client = CreateClient(world.Factory, world.Tenant.OwnerUserId, world.TenantId, [.. NewPermissions, .. OldPermissions]);

        foreach (var route in SiigoRoutes(world))
        {
            using var response = await client.GetAsync(route, Ct);
            // Sin ninguno de los dos módulos la máscara de módulos quita también los permisos: la política responde 403 sin cuerpo.
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task TheOldRouteWritesTheSameAssignment()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);

        var (request, response) = await world.PutOldRouteAsync(world.MainConnection, world.CafeCompany, "\"0\"");
        using (request)
        using (response)
        {
            await ApiEvidence.WriteAsync("siigo_company_put_old_route.json", request, new { companyId = world.CafeCompany }, response);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
            var settings = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
            Assert.Equal(world.CafeCompany, settings["companyId"]!.GetValue<Guid>());
            Assert.Equal(1L, settings["version"]!.GetValue<long>());
        }

        var row = await world.InvoicingRowAsync(world.CafeCompany);
        Assert.Equal("siigo", row.GetProperty("provider").GetProperty("key").GetString());
        Assert.Equal(world.MainConnection, row.GetProperty("connection").GetProperty("id").GetGuid());
        var stored = await world.AssignmentRowAsync(world.CafeCompany);
        Assert.Equal(("siigo", (Guid?)world.MainConnection), (stored.ProviderKey, stored.ConnectionId));
        Assert.Equal(world.CafeCompany, await world.MirrorOfAsync(world.MainConnection));
    }

    [Fact]
    public async Task BothRoutesLeaveTheSameRows()
    {
        await using var lease = await RentAsync();
        using var oldWorld = await World.ArrangeAsync(lease.Database);
        using var newWorld = await World.ArrangeAnotherTenantAsync(oldWorld);

        await oldWorld.AssignOkAsync(oldWorld.MainConnection, oldWorld.CafeCompany, "\"0\"");

        var (newRequest, newResponse) = await PutAsync(
            newWorld.Client,
            $"{InvoicingRoute(newWorld.TenantId)}/{newWorld.CafeCompany}/provider",
            new { connectionId = newWorld.MainConnection },
            "\"0\"");
        using (newRequest)
        using (newResponse)
        {
            Assert.Equal(HttpStatusCode.OK, newResponse.StatusCode);
        }

        var viaOld = await oldWorld.AssignmentRowAsync(oldWorld.CafeCompany);
        var viaNew = await newWorld.AssignmentRowAsync(newWorld.CafeCompany);
        Assert.Equal(("siigo", (Guid?)oldWorld.MainConnection, 1L), (viaOld.ProviderKey, viaOld.ConnectionId, viaOld.Version));
        Assert.Equal(("siigo", (Guid?)newWorld.MainConnection, 1L), (viaNew.ProviderKey, viaNew.ConnectionId, viaNew.Version));
        Assert.Equal(oldWorld.CafeCompany, await oldWorld.MirrorOfAsync(oldWorld.MainConnection));
        Assert.Equal(newWorld.CafeCompany, await newWorld.MirrorOfAsync(newWorld.MainConnection));
        Assert.Null(await oldWorld.MirrorOfAsync(oldWorld.NorthConnection));
        Assert.Null(await newWorld.MirrorOfAsync(newWorld.NorthConnection));
    }

    [Fact]
    public async Task TheOldRouteMovesTheConnectionFromItsPreviousCompany()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        await world.AssignOkAsync(world.MainConnection, world.CafeCompany, "\"0\"");

        var (request, response) = await world.PutOldRouteAsync(world.MainConnection, world.NorthCompany, "\"1\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var previous = await world.InvoicingRowAsync(world.CafeCompany);
        Assert.Equal("NotInvoicing", previous.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, previous.GetProperty("connection").ValueKind);
        var current = await world.InvoicingRowAsync(world.NorthCompany);
        Assert.Equal(world.MainConnection, current.GetProperty("connection").GetProperty("id").GetGuid());
        Assert.Equal(world.NorthCompany, await world.MirrorOfAsync(world.MainConnection));
    }

    [Fact]
    public async Task ChangingTheConnectionOfACompanyReleasesTheOldOneOnce()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        await world.AssignOkAsync(world.MainConnection, world.CafeCompany, "\"0\"");
        Assert.Equal(1L, await world.SettingsVersionAsync(world.MainConnection));

        var (request, response) = await PutAsync(
            world.Client,
            $"{InvoicingRoute(world.TenantId)}/{world.CafeCompany}/provider",
            new { connectionId = world.NorthConnection },
            "\"1\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Null(await world.MirrorOfAsync(world.MainConnection));
        Assert.Equal(world.CafeCompany, await world.MirrorOfAsync(world.NorthConnection));
        // Soltar la empresa es un solo cambio de la configuración: la versión sube una vez, no dos.
        Assert.Equal(2L, await world.SettingsVersionAsync(world.MainConnection));
    }

    [Fact]
    public async Task TheOldRouteKeepsCompanyTakenAndCompanyInvalid()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        await world.AssignOkAsync(world.MainConnection, world.CafeCompany, "\"0\"");

        var (takenRequest, taken) = await world.PutOldRouteAsync(world.NorthConnection, world.CafeCompany, "\"0\"");
        using (takenRequest)
        using (taken)
        {
            Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
            Assert.Equal("siigo.settings.company_taken", await CodeAsync(taken));
        }

        var (invalidRequest, invalid) = await world.PutOldRouteAsync(world.NorthConnection, Guid.CreateVersion7(), "\"0\"");
        using (invalidRequest)
        using (invalid)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            Assert.Equal("siigo.settings.company_invalid", await CodeAsync(invalid));
        }

        // Ninguna de las dos escribió: la empresa sigue con su conexión y la otra conexión no factura para nadie.
        Assert.Equal(world.MainConnection, (await world.AssignmentRowAsync(world.CafeCompany)).ConnectionId);
        Assert.Null(await world.MirrorOfAsync(world.NorthConnection));
    }

    [Fact]
    public async Task TheOldRouteRefusesWithOpenInvoices()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        await world.AssignOkAsync(world.MainConnection, world.CafeCompany, "\"0\"");

        await world.SeedOpenInvoiceAsync(world.MainConnection, "Pending");

        var (request, response) = await world.PutOldRouteAsync(world.MainConnection, world.NorthCompany, "\"1\"");
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("invoicing.assignment.open_invoices", body.GetProperty("code").GetString());
            Assert.Equal("Sending", body.GetProperty("openInvoices")[0].GetProperty("status").GetString());
        }

        // Nada cambió: la conexión sigue con la primera empresa en las dos tablas.
        Assert.Equal(world.MainConnection, (await world.AssignmentRowAsync(world.CafeCompany)).ConnectionId);
        Assert.Equal(world.CafeCompany, await world.MirrorOfAsync(world.MainConnection));
    }

    // Tarjeta 516, pendiente 1: la emisión y la reasignación de la misma empresa se serializan con un candado de la asignación.
    private static readonly TimeSpan LockWindow = TimeSpan.FromSeconds(10);

    // Los candados advisory sin conceder de la base de ESTA prueba (pg_locks es de todo el servidor). Con «key», sólo los de esa clave: un
    // candado de una sola clave bigint guarda su mitad alta en classid y la baja en objid (hashtextextended(clave, 0), como los toma el código).
    private static Task<long> UngrantedAdvisoryLocksAsync(string connectionString, string? key = null) =>
        key is null
            ? ScalarAsync<long>(
                connectionString,
                """
                SELECT count(*) FROM pg_locks l
                WHERE l.locktype = 'advisory' AND NOT l.granted
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """)
            : ScalarAsync<long>(
                connectionString,
                """
                SELECT count(*) FROM pg_locks l
                WHERE l.locktype = 'advisory' AND NOT l.granted
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                  AND ((l.classid::bigint << 32) | l.objid::bigint) = hashtextextended(@key, 0)
                """,
                ("key", key));

    /// <summary>Toma el candado exclusivo de la clave en una transacción aparte y lo sostiene hasta que la prueba la confirme.</summary>
    private static async Task<(Npgsql.NpgsqlConnection Connection, Npgsql.NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, string key)
    {
        var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    /// <summary>Espera, sin dormir a ciegas, a que la condición se cumpla; falso si pasa el plazo.</summary>
    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(50, Ct);
        }

        return await condition();
    }

    /// <summary>Las facturas abiertas (<c>Pending</c> o <c>Unknown</c>) cuya conexión no es la que la empresa tiene hoy asignada.</summary>
    private static Task<long> OpenInvoicesOutsideTheAssignmentAsync(string connectionString, Guid tenantId, Guid companyId) =>
        ScalarAsync<long>(
            connectionString,
            """
            SELECT count(*) FROM invoicing.invoices i
            WHERE i.tenant_id = @tenant AND i.status IN ('Pending', 'Unknown')
              AND i.connection_id IS DISTINCT FROM (
                  SELECT p.connection_id FROM invoicing.company_providers p WHERE p.tenant_id = @tenant AND p.company_id = @company)
            """,
            ("tenant", tenantId),
            ("company", companyId));

    // Criterio 1 de la tarjeta 516: una reasignación que corre mientras una emisión ya leyó «la empresa factura con A» no puede dejar la
    // factura abierta en A con la empresa en B. La emisión sostiene el compartido; la reasignación espera, ve la factura y responde 409.
    [Fact]
    public async Task AReassignmentDuringAnIssueNeverLeavesAnOpenInvoiceOnTheReleasedConnection()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        var north = await LinkSiigoConnectionAsync(world.Factory, world.TenantId, "Siigo norte");
        await SiigoInvoicingHarness.ConfigureConnectionAsync(world, north);
        using var manager = InvoicingManager(world);
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        world.Siigo.OnRequest("/v1/customers", call =>
        {
            if (call.Method == HttpMethod.Get)
            {
                return FakeSiigoApi.Respond(HttpStatusCode.OK, """{"pagination":{"page":1,"page_size":25,"total_results":0},"results":[]}""");
            }

            entered.Set();
            gate.Wait(TimeSpan.FromSeconds(30));
            return FakeSiigoApi.Respond(HttpStatusCode.Created, """{"id":"c-1","identification":"900123456","active":true}""");
        });
        // Siigo no contesta la factura: queda abierta (por confirmar), que es la que la guarda tiene que ver.
        world.Siigo.OnRequest("/v1/invoices", _ => FakeSiigoApi.Respond(HttpStatusCode.ServiceUnavailable, "{}"));
        var version = await VersionOfAsync(manager, world.TenantId, world.Company.Id);

        var issue = Task.Run(() => SiigoInvoicingHarness.IssueWithoutBatchAsync(world), Ct);
        Assert.True(await Task.Run(() => entered.Wait(LockWindow, Ct), Ct), "The issue never reached Siigo.");
        var put = PutAsync(manager, $"{InvoicingRoute(world.TenantId)}/{world.Company.Id}/provider", new { connectionId = north }, $"\"{version}\"");
        // La espera termina porque la reasignación quedó en fila detrás del compartido de la emisión, no porque ya hubiera terminado.
        Assert.True(
            await WaitUntilAsync(
                async () => await UngrantedAdvisoryLocksAsync(
                    world.ConnectionString, BuildingBlocks.Infrastructure.InvoicingAssignmentLock.KeyFor(world.TenantId, world.Company.Id)) > 0,
                LockWindow),
            "The reassignment never queued behind the issue.");
        Assert.False(put.IsCompleted, "The reassignment did not wait for the issue.");
        gate.Set();
        await issue;
        var (request, response) = await put;
        using (request)
        using (response)
        {
            Assert.Equal(
                0L,
                await OpenInvoicesOutsideTheAssignmentAsync(world.ConnectionString, world.TenantId, world.Company.Id));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("invoicing.assignment.open_invoices", await CodeAsync(response));
        }

        var stored = await ScalarAsync<Guid>(
            world.ConnectionString,
            "SELECT connection_id FROM invoicing.company_providers WHERE tenant_id = @tenant AND company_id = @company",
            ("tenant", world.TenantId),
            ("company", world.Company.Id));
        Assert.Equal(world.ConnectionId, stored);
    }

    // Criterio 2 de la tarjeta 516: el If-Match del PUT viejo viaja hasta el espejo. La configuración cambia después de que el handler
    // comparó en memoria y antes de que el espejo la relea: sin la versión esperada en el espejo, la escritura pasaba con la versión nueva.
    [Fact]
    public async Task TheOldPutWithAStaleIfMatchIs412EvenIfTheSettingsChangeBeforeTheMirror()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        // Calentamiento: la primera lectura crea la configuración vacía (versión 0).
        (await world.Client.GetAsync(SiigoRoute(world.TenantId, world.MainConnection), Ct)).EnsureSuccessStatusCode();
        await using var holder = new Npgsql.NpgsqlConnection(world.ConnectionString);
        await holder.OpenAsync(Ct);
        await using var holding = await holder.BeginTransactionAsync(Ct);
        await using (var command = new Npgsql.NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", holder, holding))
        {
            command.Parameters.AddWithValue("key", BuildingBlocks.Infrastructure.CompanyReferenceLock.Protocol.KeyFor(world.TenantId, world.CafeCompany));
            await command.ExecuteNonQueryAsync(Ct);
        }

        // El PUT viejo ya pasó la comparación en memoria del handler y espera en el guardado de la asignación.
        var put = world.PutOldRouteAsync(world.MainConnection, world.CafeCompany, "\"0\"");
        Assert.True(
            await WaitUntilAsync(async () => await UngrantedAdvisoryLocksAsync(world.ConnectionString) > 0, LockWindow),
            "The old PUT never queued behind the company lock.");
        var (taxesRequest, taxes) = await PutAsync(
            world.Client, SiigoRoute(world.TenantId, world.MainConnection, "taxes"), new { vat = Array.Empty<object>(), withholdings = Array.Empty<object>() }, "\"0\"");
        using (taxesRequest)
        using (taxes)
        {
            Assert.Equal(HttpStatusCode.OK, taxes.StatusCode);
        }

        var versionAfterTaxes = await world.SettingsVersionAsync(world.MainConnection);
        Assert.True(versionAfterTaxes > 0, "The taxes PUT did not change the settings.");
        await holding.CommitAsync(Ct);

        var (request, response) = await put;
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
            Assert.Equal("concurrency.conflict", await CodeAsync(response));
        }

        // Nada de la asignación quedó: ni la fila de Invoicing ni el espejo.
        Assert.Equal("NotInvoicing", (await world.InvoicingRowAsync(world.CafeCompany)).GetProperty("status").GetString());
        Assert.Null(await world.MirrorOfAsync(world.MainConnection));
        Assert.Equal(versionAfterTaxes, await world.SettingsVersionAsync(world.MainConnection));
    }

    // Lo mismo cuando la conexión viene de otra empresa: el cambio que la suelta corre primero y es el que compara la versión esperada
    // (la que la asigna después ya la vería subida por la suelta). La configuración cambia mientras el PUT viejo espera el candado de la
    // asignación, ya pasada la comparación en memoria del handler.
    [Fact]
    public async Task TheOldPutThatMovesAConnectionFromAnotherCompanyWithAStaleIfMatchIs412()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        await world.AssignOkAsync(world.MainConnection, world.CafeCompany, "\"0\"");
        var staleVersion = await world.SettingsVersionAsync(world.MainConnection);
        var (holder, holding) = await HoldExclusiveAsync(
            world.ConnectionString, BuildingBlocks.Infrastructure.InvoicingAssignmentLock.KeyFor(world.TenantId, world.CafeCompany));
        await using var _c = holder;
        await using var _t = holding;

        var put = world.PutOldRouteAsync(world.MainConnection, world.NorthCompany, $"\"{staleVersion}\"");
        Assert.True(
            await WaitUntilAsync(
                async () => await UngrantedAdvisoryLocksAsync(
                    world.ConnectionString, BuildingBlocks.Infrastructure.InvoicingAssignmentLock.KeyFor(world.TenantId, world.CafeCompany)) > 0,
                LockWindow),
            "The old PUT never queued behind the assignment lock.");
        var (taxesRequest, taxes) = await PutAsync(
            world.Client,
            SiigoRoute(world.TenantId, world.MainConnection, "taxes"),
            new { vat = Array.Empty<object>(), withholdings = Array.Empty<object>() },
            $"\"{staleVersion}\"");
        using (taxesRequest)
        using (taxes)
        {
            Assert.Equal(HttpStatusCode.OK, taxes.StatusCode);
        }

        var versionAfterTaxes = await world.SettingsVersionAsync(world.MainConnection);
        Assert.True(versionAfterTaxes > staleVersion);
        await holding.CommitAsync(Ct);

        var (request, response) = await put;
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
            Assert.Equal("concurrency.conflict", await CodeAsync(response));
        }

        // Nada cambió: la conexión sigue con la primera empresa en las dos tablas y la segunda no factura.
        Assert.Equal(world.MainConnection, (await world.AssignmentRowAsync(world.CafeCompany)).ConnectionId);
        Assert.Equal("NotInvoicing", (await world.InvoicingRowAsync(world.NorthCompany)).GetProperty("status").GetString());
        Assert.Equal(world.CafeCompany, await world.MirrorOfAsync(world.MainConnection));
        Assert.Equal(versionAfterTaxes, await world.SettingsVersionAsync(world.MainConnection));
    }

    // La otra mitad: si la reasignación gana, la emisión que llega después espera el candado y factura con la conexión nueva.
    [Fact]
    public async Task AnIssueThatStartsDuringAReassignmentInvoicesWithTheNewConnection()
    {
        await using var lease = await RentAsync();
        using var world = await ArrangeInvoicingAsync(lease.Database);
        var north = await LinkSiigoConnectionAsync(world.Factory, world.TenantId, "Siigo norte");
        await SiigoInvoicingHarness.ConfigureConnectionAsync(world, north);
        using var manager = InvoicingManager(world);
        var version = await VersionOfAsync(manager, world.TenantId, world.Company.Id);
        // La reasignación queda en fila detrás de un candado de la empresa que la prueba sostiene, ya con el de la asignación tomado.
        await using var holder = new Npgsql.NpgsqlConnection(world.ConnectionString);
        await holder.OpenAsync(Ct);
        await using var holding = await holder.BeginTransactionAsync(Ct);
        await using (var command = new Npgsql.NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", holder, holding))
        {
            command.Parameters.AddWithValue("key", BuildingBlocks.Infrastructure.CompanyReferenceLock.Protocol.KeyFor(world.TenantId, world.Company.Id));
            await command.ExecuteNonQueryAsync(Ct);
        }

        var put = PutAsync(manager, $"{InvoicingRoute(world.TenantId)}/{world.Company.Id}/provider", new { connectionId = north }, $"\"{version}\"");
        Assert.True(
            await WaitUntilAsync(async () => await UngrantedAdvisoryLocksAsync(world.ConnectionString) > 0, LockWindow),
            "The reassignment never queued behind the company lock.");
        var issue = Task.Run(() => SiigoInvoicingHarness.IssueWithoutBatchAsync(world), Ct);
        // Con el candado de la asignación la emisión también queda en fila (dos esperas); sin él termina sola, y es lo que se mira.
        await WaitUntilAsync(async () => issue.IsCompleted || await UngrantedAdvisoryLocksAsync(world.ConnectionString) > 1, LockWindow);
        await holding.CommitAsync(Ct);

        var (request, response) = await put;
        using (request)
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await issue;
        Assert.Equal(
            north,
            await ScalarAsync<Guid>(world.ConnectionString, "SELECT connection_id FROM invoicing.invoices WHERE order_id = @id", ("id", world.OrderId)));
    }
}
