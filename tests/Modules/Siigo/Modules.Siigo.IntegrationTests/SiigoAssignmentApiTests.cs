using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Qep.Testing;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 (Facturación electrónica): Siigo emite con la asignación vigente de Invoicing, la configuración de Siigo la espeja y la
/// emisión y la reasignación de la misma empresa se serializan.
/// Datos inventados: «Café La Montaña SAS», conexiones «Siigo principal» y «Siigo norte».
/// </summary>
public sealed class SiigoAssignmentApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    /// <summary>Un tenant con <c>invoicing</c> prendido, dos conexiones de Siigo y una empresa, y un cliente con el
    /// permiso de configuración de Facturación electrónica.</summary>
    private sealed class World : IDisposable
    {
        private World(
            WebApplicationFactory<Program> factory,
            RegisteredTenant tenant,
            string connectionString,
            Guid main,
            Guid north,
            Guid cafe,
            HttpClient client)
        {
            Factory = factory;
            Tenant = tenant;
            ConnectionString = connectionString;
            MainConnection = main;
            NorthConnection = north;
            CafeCompany = cafe;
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

        public HttpClient Client { get; }

        public static async Task<World> ArrangeAsync(TestDatabase database)
        {
            var connectionString = database.GetConnectionString();
            var factory = FactoryFor(connectionString);
            var tenant = await RegisterTenantAsync(factory);
            await EnableInvoicingAsync(connectionString, tenant.TenantId);
            var main = await LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo principal");
            var north = await LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo norte");
            var client = CreateClient(
                factory,
                tenant.OwnerUserId,
                tenant.TenantId,
                [InvoicingPermissions.SettingsManage, .. SeedPermissions]);
            var cafe = await CreateCompanyAsync(client, tenant.TenantId, "Café La Montaña SAS");
            return new World(factory, tenant, connectionString, main, north, cafe.Id, client);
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

        /// <summary>Las entradas de auditoría de la configuración de Siigo de esa conexión.</summary>
        public Task<long> SettingsAuditsAsync(Guid connectionId) =>
            ScalarAsync<long>(
                ConnectionString,
                "SELECT count(*) FROM audit.entries WHERE action = 'siigo.settings.updated' AND resource_id = @connection",
                ("connection", connectionId.ToString()));

        public Task<long> SettingsVersionAsync(Guid connectionId) =>
            ScalarAsync<long>(
                ConnectionString, "SELECT version FROM siigo.settings WHERE connection_id = @connection", ("connection", connectionId));

        public void Dispose()
        {
            Client.Dispose();
            Factory.Dispose();
        }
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
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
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
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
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
        Assert.Equal("invoicing.invoice.no_connection", await CodeAsync(preview));
        Assert.False(availability.GetProperty("available").GetBoolean());
        Assert.Equal("invoicing.invoice.no_connection", availability.GetProperty("reason").GetString());
        Assert.Equal(0L, await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM invoicing.invoices"));
    }

    // Tarjeta 520 (CA-1): las tres miran las precondiciones en el orden de la emisión (pedido, empresa, conexión y después lo que decide el
    // Proveedor de facturación), así que un mismo pedido da un mismo código. Sin la conexión, el pedido en USD dice que falta la conexión; con ella, la moneda.
    // Tarjeta 819: el pedido sin pagar gana sobre la moneda, y la disponibilidad lo responde en un 200 con la empresa y el proveedor.
    [Theory]
    [InlineData("NoConnection", "invoicing.invoice.no_connection")]
    [InlineData("Currency", "invoicing.invoice.currency_unsupported")]
    [InlineData("NotPaid", "order.order.not_paid")]
    public async Task AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder(string shape, string expected)
    {
        await using var lease = await RentAsync();
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database, currency: "USD", markPaid: shape != "NotPaid");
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
        if (shape == "NotPaid")
        {
            Assert.Equal("Origen Botánico SAS", body.GetProperty("companyName").GetString());
            var provider = body.GetProperty("provider");
            Assert.Equal("siigo", provider.GetProperty("key").GetString());
            Assert.Equal("Siigo", provider.GetProperty("name").GetString());
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, preview.StatusCode);
        Assert.Equal(expected, await CodeAsync(preview));
        Assert.Equal("Skipped", item.GetProperty("status").GetString());
        Assert.Equal(expected, item.GetProperty("errorCode").GetString());
        Assert.Equal(0L, await ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM invoicing.invoices"));
    }

    /// <summary>La promesa de <see cref="InvoicePreparationMode.Preview"/>: prepara el borrador sin escribir nada en el Proveedor de facturación. La usa la
    /// vista previa neutra <c>GET …/electronic-invoices/preview</c>.</summary>
    [Fact]
    public async Task APreviewPreparationThroughTheProviderPortNeverWritesInSiigo()
    {
        await using var lease = await RentAsync();
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
        var (providerKey, connectionId) = (
            await ScalarAsync<string>(
                world.ConnectionString, "SELECT provider_key FROM invoicing.company_providers WHERE tenant_id = @tenant AND company_id = @company",
                ("tenant", world.TenantId), ("company", world.Company.Id)),
            world.ConnectionId);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetServices<IInvoicingProvider>().Single(candidate => candidate.Key == providerKey);

        var preparation = await provider.PrepareAsync(
            new InvoicePreparationRequest(world.TenantId, connectionId, world.OrderId, [], InvoicePreparationMode.Preview), Ct);

        var ready = Assert.IsType<InvoicePreparation.Ready>(preparation);
        Assert.NotEmpty(ready.Drafts);
        Assert.DoesNotContain(world.Siigo.Calls, call => call.Path == "/v1/customers");
    }

    [Fact]
    public async Task ThePreviewNeverWritesInSiigo()
    {
        await using var lease = await RentAsync();
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);

        using var preview = await world.Client.GetAsync(world.BaseRoute + "/preview", Ct);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.DoesNotContain(world.Siigo.Calls, call => call.Path == "/v1/customers");
    }

    [Fact]
    public async Task ChangingTheConnectionOfACompanyReleasesTheOldOneOnce()
    {
        await using var lease = await RentAsync();
        using var world = await World.ArrangeAsync(lease.Database);
        (await AssignConnectionAsync(world.Client, world.TenantId, world.CafeCompany, world.MainConnection)).EnsureSuccessStatusCode();
        Assert.Equal(1L, await world.SettingsVersionAsync(world.MainConnection));
        Assert.Equal(1L, await world.SettingsAuditsAsync(world.MainConnection));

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
        // Una sola entrada de auditoría por cada conexión que el cambio tocó.
        Assert.Equal(2L, await world.SettingsAuditsAsync(world.MainConnection));
        Assert.Equal(1L, await world.SettingsAuditsAsync(world.NorthConnection));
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
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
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

    // La otra mitad: si la reasignación gana, la emisión que llega después espera el candado y factura con la conexión nueva.
    [Fact]
    public async Task AnIssueThatStartsDuringAReassignmentInvoicesWithTheNewConnection()
    {
        await using var lease = await RentAsync();
        using var world = await SiigoInvoicingHarness.ArrangeAsync(lease.Database);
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
