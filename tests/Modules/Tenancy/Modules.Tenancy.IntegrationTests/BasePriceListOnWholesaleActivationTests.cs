using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-18 (maestros por defecto), bloque A, CA-1 y CA-2: prender <c>wholesale</c> en un espacio de trabajo sin ninguna
/// lista de precios le crea «Lista base», de punta a punta por la consola del operador.
/// </summary>
public sealed class BasePriceListOnWholesaleActivationTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] OperatorConsolePermissions =
        ["operator.tenants.read", "operator.modules.manage", "operator.tenants.manage"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TurningOnWholesaleSeedsTheBaseList()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.Equal(0L, await ListCountAsync(tenant));

        await ChangeModuleAsync(factory, tenant, "wholesale", "active");

        Assert.Equal(1L, await ListCountAsync(tenant));
        Assert.Equal(
            "Lista base|0.00|AllActive|true|0|0|0|1",
            await ScalarAsync<string>(
                """
                SELECT name || '|' || adjustment_percent::text || '|' || visibility || '|' || show_prices::text || '|'
                    || cardinality(category_ids)::text || '|' || cardinality(excluded_category_ids)::text || '|'
                    || cardinality(excluded_product_ids)::text || '|' || version::text
                FROM catalog.price_lists WHERE tenant_id = @t
                """,
                ("t", tenant)));
    }

    [Fact]
    public async Task TurningWholesaleOffAndOnAgainDoesNotAddASecondList()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "wholesale", "active");
        await ChangeModuleAsync(factory, tenant, "wholesale", "inactive");
        await ChangeModuleAsync(factory, tenant, "wholesale", "active");

        Assert.Equal(1L, await ListCountAsync(tenant));
    }

    [Fact]
    public async Task ATenantWithAPriceListGetsNoBaseList()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await InsertListAsync(tenant, "Mayoristas");

        await ChangeModuleAsync(factory, tenant, "wholesale", "active");

        Assert.Equal(1L, await ListCountAsync(tenant));
        Assert.Equal(
            "Mayoristas", await ScalarAsync<string>("SELECT name FROM catalog.price_lists WHERE tenant_id = @t", ("t", tenant)));
    }

    // ---- helpers ----

    private PriceListFactory Factory() => host.Factory(connectionString => new PriceListFactory(connectionString));

    private static async Task<Guid> RegisterAsync(WebApplicationFactory<Program> factory)
    {
        using var bootstrap = StubClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.NewGuid():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Lista Base Org",
                slug = $"lb-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Registered>(Ct))!.TenantId;
    }

    private static async Task ChangeModuleAsync(WebApplicationFactory<Program> factory, Guid tenant, string key, string status)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, OperatorConsolePermissions);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{OperatorTenantId}/operator/tenants/{tenant}/modules/changes",
            new
            {
                changes = new[] { new { key, status } },
                reason = status == "active" ? "contract" : "cancellation",
                note = (string?)null,
            },
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<long> ListCountAsync(Guid tenant) =>
        ScalarAsync<long>("SELECT count(*) FROM catalog.price_lists WHERE tenant_id = @t", ("t", tenant));

    private async Task InsertListAsync(Guid tenant, string name)
    {
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO catalog.price_lists
                (id, tenant_id, name, adjustment_percent, visibility, category_ids, excluded_category_ids,
                 excluded_product_ids, show_prices, version, created_at, updated_at)
            VALUES (gen_random_uuid(), @t, @name, 0, 'AllActive', '{}'::uuid[], '{}'::uuid[], '{}'::uuid[], true, 1, now(), now())
            """,
            connection);
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("name", name);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Ct);
        return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
    }

    private static HttpClient StubClient(
        WebApplicationFactory<Program> factory, Guid subjectId, Guid tenantId, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    private sealed record Registered(Guid TenantId, Guid OwnerUserId);

    private sealed class PriceListFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");
            builder.UseSetting("Authentication:UseDevelopmentStub", "true");
            builder.UseSetting("Platform:OperatorTenantId", OperatorTenantId.ToString());
        }
    }
}
