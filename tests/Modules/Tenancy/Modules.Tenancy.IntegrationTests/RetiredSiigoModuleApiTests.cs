using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Tarjeta 511 (CA-1, CA-2): un tenant que tuvo Siigo conserva la fila <c>siigo</c> de <c>tenant_modules</c>, su historial y los
/// permisos <c>siigo.*</c> guardados en sus roles. Nada de eso se borra: tiene que seguir funcionando y el módulo ya no se ofrece.
/// Todo lo viejo se escribe por SQL, como quedó en la base.
/// </summary>
public sealed class RetiredSiigoModuleApiTests
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    // Los siete del alta más invoicing.
    private const int ActiveCatalogModules = 8;

    private static readonly string[] OldAndNewIssue = ["siigo.invoice.issue", "invoicing.invoice.issue"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheTenantKeepsWorkingAndSiigoIsNotListed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterWithSiigoAsync(factory, database.GetConnectionString());
        using var member = StubClient(factory, ownerId, tenantId, "tenancy.settings.read", "advisorship.read");

        var modules = (await GetOkAsync(member, $"/api/v1/tenants/{tenantId}/modules")).GetProperty("modules")
            .EnumerateArray().ToList();
        var permissions = (await GetOkAsync(member, $"/api/v1/tenants/{tenantId}/authorization/catalog")).GetProperty("permissions")
            .EnumerateArray().Select(permission => permission.GetProperty("permission").GetString()!).ToList();

        Assert.DoesNotContain(modules, module => module.GetProperty("key").GetString() == "siigo");
        Assert.True(modules.Single(module => module.GetProperty("key").GetString() == "invoicing").GetProperty("enabled").GetBoolean());
        Assert.NotEmpty(permissions);
        Assert.DoesNotContain(permissions, permission => permission.StartsWith("siigo.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheOperatorCountsOnlyCatalogModules()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString, operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterWithSiigoAsync(factory, connectionString);
        // Otro tenant con nada prendido salvo la fila retirada: cuenta como sin módulos.
        var (onlySiigo, _) = await RegisterWithSiigoAsync(factory, connectionString);
        await ExecuteAsync(
            connectionString,
            "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = @tenant AND module_key <> 'siigo'",
            ("tenant", onlySiigo));
        using var client = OperatorClient(factory);

        var page = await GetOkAsync(client, Url("tenants"));

        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(ActiveCatalogModules, ActiveModulesOf(items, tenantId));
        Assert.Equal(0, ActiveModulesOf(items, onlySiigo));
        Assert.All(items, value => Assert.True(
            value.GetProperty("activeModules").GetInt32() <= value.GetProperty("totalModules").GetInt32()));
        Assert.Equal(1, page.GetProperty("summary").GetProperty("withoutModules").GetInt32());
    }

    [Fact]
    public async Task TheHistoryStillShowsAndFiltersSiigo()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterWithSiigoAsync(factory, database.GetConnectionString());
        using var client = OperatorClient(factory);

        var all = await GetOkAsync(client, Url($"tenants/{tenantId}/history"));
        var filtered = await GetOkAsync(client, Url($"tenants/{tenantId}/history?module=siigo"));

        foreach (var history in new[] { all, filtered })
        {
            var batch = Assert.Single(history.GetProperty("items").EnumerateArray().ToList());
            var change = Assert.Single(batch.GetProperty("changes").EnumerateArray().ToList());
            Assert.Equal("siigo", change.GetProperty("moduleKey").GetString());
        }
    }

    [Fact]
    public async Task SwitchingSiigoOnIs422()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString, operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterWithSiigoAsync(factory, connectionString);
        var before = await SiigoRowAsync(connectionString, tenantId);
        using var client = OperatorClient(factory);

        using var response = await client.PostAsJsonAsync(
            Url($"tenants/{tenantId}/modules/changes"),
            new { changes = new[] { new { key = "siigo", status = "active" } }, reason = "contract" },
            Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Equal(before, await SiigoRowAsync(connectionString, tenantId));
    }

    [Fact]
    public async Task ARoleWithRetiredPermissionsCanStillBeSaved()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString, operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterWithSiigoAsync(factory, connectionString);
        var roleId = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO "authorization".roles
                (id, tenant_id, key, display_name, description, version, created_at, updated_at, permissions)
            VALUES (@id, @tenant, 'facturacion-vieja', 'Facturación vieja', '', 1, now(), now(),
                ARRAY['siigo.invoice.issue', 'invoicing.invoice.issue'])
            """,
            ("id", roleId),
            ("tenant", tenantId));
        using var client = StubClient(
            factory, ownerId, tenantId, "advisorship.read", "advisorship.roles.manage", "invoicing.invoice.issue");
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{tenantId}/authorization/roles/{roleId}")
        {
            Content = JsonContent.Create(new
            {
                displayName = "Facturación",
                description = string.Empty,
                permissions = OldAndNewIssue,
            }),
        };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"1\""));

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var role = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(
            ["invoicing.invoice.issue", "siigo.invoice.issue"],
            role.GetProperty("permissions").EnumerateArray().Select(value => value.GetString()!).Order(StringComparer.Ordinal));
    }

    // Un tenant recién dado de alta al que se le escribe lo que dejó quien usó Siigo: la fila activa, invoicing y un cambio en el
    // historial.
    private static async Task<(Guid TenantId, Guid OwnerUserId)> RegisterWithSiigoAsync(
        QepApiFactory factory, string connectionString)
    {
        var (tenantId, ownerId) = await RegisterAsync(factory);
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO tenancy.tenant_modules
                (tenant_id, module_key, enabled_at, source, status, status_changed_at, hidden_in_menu)
            VALUES
                (@tenant, 'siigo', now(), 'manual', 'active', now(), false),
                (@tenant, 'invoicing', now(), 'manual', 'active', now(), false);
            INSERT INTO tenancy.tenant_changes
                (id, tenant_id, batch_id, kind, module_key, from_status, to_status, reason, actor_user_id, occurred_at)
            VALUES (@change, @tenant, @batch, 'module', 'siigo', NULL, 'active', 'contract', @actor, now());
            """,
            ("tenant", tenantId),
            ("change", Guid.CreateVersion7()),
            ("batch", Guid.CreateVersion7()),
            ("actor", ownerId));
        return (tenantId, ownerId);
    }

    private static int ActiveModulesOf(IEnumerable<JsonElement> items, Guid tenantId) =>
        items.Single(value => value.GetProperty("tenantId").GetGuid() == tenantId).GetProperty("activeModules").GetInt32();

    private static HttpClient OperatorClient(QepApiFactory factory) =>
        StubClient(
            factory, Guid.CreateVersion7(), OperatorTenantId,
            "operator.tenants.read", "operator.modules.manage", "operator.tenants.manage");

    private static string Url(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    private static async Task<JsonElement> GetOkAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Ct);
    }

    // La fila entera como texto: cualquier columna que cambie se ve.
    private static async Task<string> SiigoRowAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT m::text FROM tenancy.tenant_modules m WHERE tenant_id = @tenant AND module_key = 'siigo'", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
