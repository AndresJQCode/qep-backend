using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Catalog.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas de plantillas de rol con módulo: registrar un tenant, prender módulos desde la consola del
/// operador, listar sus roles y actuar como un miembro real.
/// </summary>
/// <remarks>
/// El stub de desarrollo toma los permisos de <c>X-Permissions</c> y no de los roles: <see cref="MemberClientAsync"/> resuelve los
/// permisos efectivos del miembro con <see cref="IAuthorizationService"/> (rol sembrado más enmascarado por módulos) y manda esos,
/// que es lo que hace el esquema real de cookie.
/// </remarks>
internal static class RoleTemplateTestSupport
{
    internal static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    internal static readonly string[] OperatorConsolePermissions =
        ["operator.tenants.read", "operator.modules.manage", "operator.tenants.manage"];

    internal static readonly string[] ManagerPermissions =
        ["advisorship.invite", "advisorship.read", "advisorship.manage", "advisorship.roles.manage"];

    internal static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<Registered> RegisterAsync(WebApplicationFactory<Program> factory)
    {
        using var bootstrap = StubClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.NewGuid():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Bodega Test Org",
                slug = $"wh-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Registered>(Ct))!;
    }

    internal static async Task ChangeModuleAsync(
        WebApplicationFactory<Program> factory, Registered tenant, string key, string status)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, OperatorConsolePermissions);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{OperatorTenantId}/operator/tenants/{tenant.TenantId}/modules/changes",
            new
            {
                changes = new[] { new { key, status } },
                reason = status == "active" ? "contract" : "cancellation",
                note = (string?)null,
            },
            Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    internal static async Task<RolePayload[]> ListRolesAsync(WebApplicationFactory<Program> factory, Registered tenant)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, ManagerPermissions);
        var roles = await client.GetFromJsonAsync<RolePayload[]>(
            $"/api/v1/tenants/{tenant.TenantId}/authorization/roles", Ct);
        Assert.NotNull(roles);
        return roles;
    }

    internal static async Task<IReadOnlyList<PriceListSummaryDto>> ListPriceListsAsync(
        WebApplicationFactory<Program> factory, Guid tenantId)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenantId, "catalog.price_list.manage");
        var lists = await client.GetFromJsonAsync<PriceListsResponse>($"/api/v1/tenants/{tenantId}/catalog/price-lists", Ct);
        return lists!.Items;
    }

    // Saltea la vuelta de invitar-aceptar, como CachedAuthorizationTests: la aceptación tiene su propia prueba.
    internal static async Task<Guid> AddActiveMemberAsync(
        WebApplicationFactory<Program> factory, string connectionString, Registered tenant, IReadOnlyCollection<string> roles)
    {
        using var owner = StubClient(
            factory, Guid.CreateVersion7(), tenant.TenantId, [.. StubPermissions.Admin(factory.Services)]);
        var response = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/memberships",
            new { email = $"member-{Guid.NewGuid():N}@example.com", displayName = "Ana Pérez", roles, advisorCode = (int?)null },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var member = (await response.Content.ReadFromJsonAsync<MemberPayload>(Ct))!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE tenancy.memberships SET state = 'Active', accepted_at = now() WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", member.Id);
        await command.ExecuteNonQueryAsync(Ct);
        return member.UserId;
    }

    internal static async Task<IReadOnlyCollection<string>> ResolveAsync(
        WebApplicationFactory<Program> factory, Guid userId, Registered tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var permissions = await scope.ServiceProvider.GetRequiredService<IAuthorizationService>()
            .ResolvePermissionsAsync(userId, tenant.TenantId, Ct);
        Assert.NotNull(permissions);
        return permissions;
    }

    internal static async Task<HttpClient> MemberClientAsync(
        WebApplicationFactory<Program> factory, Registered tenant, Guid userId) =>
        StubClient(factory, userId, tenant.TenantId, [.. await ResolveAsync(factory, userId, tenant)]);

    /// <summary>Un tenant escrito directo en la base, sin pasar por el alta, con los módulos de <paramref name="modules"/>
    /// prendidos.</summary>
    internal static async Task<Guid> InsertTenantAsync(
        WebApplicationFactory<Program> factory, IReadOnlyCollection<TenantModuleKey> modules)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var tenantId = TenantId.New();
        var now = DateTimeOffset.UtcNow;
        dbContext.Tenants.Add(Tenant.Create(
            tenantId, $"t-{Guid.NewGuid():N}", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd", MembershipId.New(), now));
        foreach (var key in modules)
        {
            dbContext.Add(TenantModule.Create(tenantId, key, TenantModuleSources.Seed, now, note: null));
        }

        await dbContext.SaveChangesAsync(Ct);
        return tenantId.Value;
    }

    internal static HttpClient StubClient(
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

    internal sealed record Registered(Guid TenantId, Guid OwnerUserId);

    internal sealed record MemberPayload(Guid Id, Guid UserId);

    internal sealed record RolePayload(
        Guid? Id,
        string Role,
        string DisplayName,
        IReadOnlyCollection<string> Permissions,
        bool IsSystem,
        long Version);

    internal sealed class RoleTemplatesFactory(string connectionString) : WebApplicationFactory<Program>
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
