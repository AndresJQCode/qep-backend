using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using QepApiFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// El techo de privilegios (spec 2026-12-11, D-1): invitando, asignando roles, reactivando una membresía o editando un rol, nadie
/// concede un permiso que no tiene, y la respuesta es <c>403 authorization.role.exceeds_own_permissions</c>. Lo que se quita o se
/// conserva no se revisa; reactivar mide todos los roles que devuelve.
/// </summary>
public sealed class PrivilegeCeilingApiTests(SharedTenancyHost host) : IClassFixture<SharedTenancyHost>
{
    private const string SubjectId = "01900000-0000-7000-8000-00000000c001";
    private const string ExceedsOwnPermissions = "authorization.role.exceeds_own_permissions";

    // Uno por prueba (xUnit crea una instancia por prueba): las pruebas de la clase comparten el host.
    private readonly string _tenantId = Guid.CreateVersion7().ToString();

    private static readonly string[] ConfigPermissions = [TenancyPermissions.SettingsUpdate];
    private static readonly string[] ReadingPermissions = [TenancyPermissions.AdvisorshipRead];
    private static readonly string[] ConfigRole = ["config"];
    private static readonly string[] AdminRole = ["admin"];
    private static readonly string[] ReadingRole = ["lectura"];
    private static readonly string[] ReadingAndConfigRoles = ["lectura", "config"];
    private static readonly string[] ConfigAndReadingRoles = ["config", "lectura"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string MembershipsUrl => $"/api/v1/tenants/{_tenantId}/memberships";

    private string RolesUrl => $"/api/v1/tenants/{_tenantId}/authorization/roles";

    [Fact]
    public async Task InvitingWithARoleThatGrantsAPermissionTheInviterLacksIs403()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "config", ConfigPermissions);
        using var inviter = Client(factory, TenancyPermissions.AdvisorshipInvite, TenancyPermissions.AdvisorshipRead);
        var email = NewEmail();
        var body = new { email, displayName = "Ana Pérez", roles = ConfigRole };
        using var request = Request(HttpMethod.Post, MembershipsUrl, body);

        var response = await inviter.SendAsync(request, Ct);

        await AssertExceedsAsync(response);
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Ct);
        Assert.Equal(0, await CountAsync(connection, "SELECT count(*) FROM identity.users WHERE email = @value", email));
        Assert.Equal(0, await CountAsync(
            connection, "SELECT count(*) FROM tenancy.memberships WHERE tenant_id = @value", Guid.Parse(_tenantId)));
        Assert.Equal(0, await CountAsync(
            connection,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @value AND action = 'tenancy.membership.invited'",
            Guid.Parse(_tenantId)));
        Assert.Equal(0, await CountAsync(
            connection,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'tenancy.membership-invited.v1' AND payload::text LIKE @value",
            $"%{email}%"));
        await ApiEvidence.WriteAsync("Techo_invitar_con_rol_que_excede_403.json", request, body, response);
    }

    [Fact]
    public async Task InvitingAsAdministratorWithoutEveryAdministratorPermissionIs403()
    {
        var factory = await SeedTenantAsync();
        using var inviter = Client(
            factory,
            TenancyPermissions.SettingsRead,
            TenancyPermissions.SettingsUpdate,
            TenancyPermissions.AdvisorshipInvite,
            TenancyPermissions.AdvisorshipRead,
            TenancyPermissions.AdvisorshipManage,
            TenancyPermissions.AdvisorshipRolesManage);
        var body = new { email = NewEmail(), displayName = "Ana Pérez", roles = AdminRole };
        using var request = Request(HttpMethod.Post, MembershipsUrl, body);

        var response = await inviter.SendAsync(request, Ct);

        await AssertExceedsAsync(response);
        await ApiEvidence.WriteAsync("Techo_invitar_admin_sin_ser_admin_403.json", request, body, response);
    }

    [Fact]
    public async Task AnInviterWhoHoldsEveryPermissionOfTheRoleInvitesWithIt()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "config", ConfigPermissions);
        using var inviter = Client(
            factory,
            TenancyPermissions.AdvisorshipInvite,
            TenancyPermissions.AdvisorshipRead,
            TenancyPermissions.SettingsUpdate);

        var response = await inviter.PostAsJsonAsync(
            MembershipsUrl, new { email = NewEmail(), displayName = "Ana Pérez", roles = ConfigRole }, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task AnAdministratorInvitesAnotherAdministrator()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        var body = new { email = NewEmail(), displayName = "Ana Pérez", roles = AdminRole };
        using var request = Request(HttpMethod.Post, MembershipsUrl, body);

        var response = await admin.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var membership = await response.Content.ReadFromJsonAsync<MembershipPayload>(Ct);
        Assert.Equal(AdminRole, membership!.Roles);
        await ApiEvidence.WriteAsync("Techo_admin_invita_admin_201.json", request, body, response);
    }

    [Fact]
    public async Task AddingARoleThatGrantsAPermissionTheManagerLacksIs403()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "config", ConfigPermissions);
        await CreateRoleAsync(admin, "lectura", ReadingPermissions);
        var member = await InviteAsync(admin, ReadingRole);
        using var manager = Client(factory, TenancyPermissions.AdvisorshipManage, TenancyPermissions.AdvisorshipRead);
        var body = new { roles = ReadingAndConfigRoles };
        using var request = Request(HttpMethod.Put, $"{MembershipsUrl}/{member.Id}/roles", body, member.Version);

        var response = await manager.SendAsync(request, Ct);

        await AssertExceedsAsync(response);
        var list = await manager.GetFromJsonAsync<MembershipListPayload>(MembershipsUrl, Ct);
        var kept = Assert.Single(list!.Items);
        Assert.Equal(ReadingRole, kept.Roles);
        Assert.Equal(member.Version, kept.Version);
        await ApiEvidence.WriteAsync("Techo_asignar_rol_que_excede_403.json", request, body, response);
    }

    [Fact]
    public async Task KeepingOrRemovingARoleTheManagerCouldNotGrantIsAllowed()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "config", ConfigPermissions);
        await CreateRoleAsync(admin, "lectura", ReadingPermissions);
        var member = await InviteAsync(admin, ConfigAndReadingRoles);
        using var manager = Client(factory, TenancyPermissions.AdvisorshipManage, TenancyPermissions.AdvisorshipRead);
        var url = $"{MembershipsUrl}/{member.Id}/roles";
        using var keeping = Request(HttpMethod.Put, url, new { roles = ReadingAndConfigRoles }, member.Version);

        var kept = await manager.SendAsync(keeping, Ct);

        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        var version = (await kept.Content.ReadFromJsonAsync<MembershipPayload>(Ct))!.Version;
        using var removing = Request(HttpMethod.Put, url, new { roles = ReadingRole }, version);
        var removed = await manager.SendAsync(removing, Ct);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(ReadingRole, (await removed.Content.ReadFromJsonAsync<MembershipPayload>(Ct))!.Roles);
    }

    [Fact]
    public async Task CreatingARoleWithAPermissionTheCreatorLacksIs403()
    {
        var factory = await SeedTenantAsync();
        using var creator = Client(factory, TenancyPermissions.AdvisorshipRolesManage, TenancyPermissions.AdvisorshipRead);
        var body = new { key = "config", displayName = "Config", description = string.Empty, permissions = ConfigPermissions };
        using var request = Request(HttpMethod.Post, RolesUrl, body);

        var response = await creator.SendAsync(request, Ct);

        await AssertExceedsAsync(response);
        var roles = await creator.GetFromJsonAsync<RolePayload[]>(RolesUrl, Ct);
        Assert.DoesNotContain(roles!, role => role.Role == "config");
        await ApiEvidence.WriteAsync("Techo_crear_rol_que_excede_403.json", request, body, response);
    }

    [Fact]
    public async Task ARoleManagerCannotGiveARolePermissionsItLacks()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        string[] own = [TenancyPermissions.AdvisorshipRolesManage, TenancyPermissions.AdvisorshipRead];
        var role = await CreateRoleAsync(admin, "gestor-roles", own);
        using var manager = Client(factory, own);
        string[] escalated = [.. own, TenancyPermissions.SettingsUpdate];
        var body = new { displayName = role.DisplayName, description = string.Empty, permissions = escalated };
        using var request = Request(HttpMethod.Put, $"{RolesUrl}/{role.Id}", body, role.Version);

        var response = await manager.SendAsync(request, Ct);

        await AssertExceedsAsync(response);
        var roles = await manager.GetFromJsonAsync<RolePayload[]>(RolesUrl, Ct);
        var kept = Assert.Single(roles!, item => item.Role == "gestor-roles");
        Assert.Equal(own.Order(StringComparer.Ordinal), kept.Permissions.Order(StringComparer.Ordinal));
        Assert.Equal(role.Version, kept.Version);
        await ApiEvidence.WriteAsync("Techo_editar_rol_para_escalar_403.json", request, body, response);
    }

    [Fact]
    public async Task RenamingOrTrimmingARoleIsNeverCapped()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        string[] both = [TenancyPermissions.SettingsUpdate, TenancyPermissions.AdvisorshipRead];
        var role = await CreateRoleAsync(admin, "mixto", both);
        using var manager = Client(factory, TenancyPermissions.AdvisorshipRolesManage, TenancyPermissions.AdvisorshipRead);
        var url = $"{RolesUrl}/{role.Id}";
        using var renaming = Request(
            HttpMethod.Put, url, new { displayName = "Mixto 2", description = string.Empty, permissions = both }, role.Version);

        var renamed = await manager.SendAsync(renaming, Ct);

        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var version = (await renamed.Content.ReadFromJsonAsync<RolePayload>(Ct))!.Version;
        using var trimming = Request(
            HttpMethod.Put, url, new { displayName = "Mixto 2", description = string.Empty, permissions = ReadingPermissions }, version);
        var trimmed = await manager.SendAsync(trimming, Ct);
        Assert.Equal(HttpStatusCode.OK, trimmed.StatusCode);
        Assert.Equal(ReadingPermissions, (await trimmed.Content.ReadFromJsonAsync<RolePayload>(Ct))!.Permissions);
    }

    [Fact]
    public async Task ReactivatingAMemberWithARoleThatGrantsAPermissionTheManagerLacksIs403()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "config", ConfigPermissions);
        var member = await InviteAsync(admin, ConfigRole);
        await SuspendAsync(factory, member.Id);
        using var manager = Client(factory, TenancyPermissions.AdvisorshipManage, TenancyPermissions.AdvisorshipRead);
        var suspendedUrl = $"{MembershipsUrl}?state=suspended";
        var before = Assert.Single((await manager.GetFromJsonAsync<MembershipListPayload>(suspendedUrl, Ct))!.Items);
        using var request = new HttpRequestMessage(HttpMethod.Post, ReactivateUrl(member.Id));

        var response = await manager.SendAsync(request, Ct);

        await AssertExceedsAsync(response);
        var after = Assert.Single((await manager.GetFromJsonAsync<MembershipListPayload>(suspendedUrl, Ct))!.Items);
        Assert.Equal("Suspended", after.State);
        Assert.Equal(before.Version, after.Version);
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Ct);
        Assert.Equal(0, await CountAsync(
            connection,
            "SELECT count(*) FROM audit.entries WHERE action = 'tenancy.membership.reactivated' AND resource_id = @value",
            member.Id.ToString()));
        Assert.Equal(0, await CountAsync(
            connection,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'tenancy.membership-reactivated.v1' AND payload::text LIKE @value",
            $"%{member.Id}%"));
        await ApiEvidence.WriteAsync("Techo_reactivar_con_rol_que_excede_403.json", request, null, response);
    }

    [Fact]
    public async Task ReactivatingAMemberWhoseRolesTheManagerHoldsIsAllowed()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "lectura", ReadingPermissions);
        var member = await InviteAsync(admin, ReadingRole);
        await SuspendAsync(factory, member.Id);
        using var manager = Client(factory, TenancyPermissions.AdvisorshipManage, TenancyPermissions.AdvisorshipRead);
        using var request = new HttpRequestMessage(HttpMethod.Post, ReactivateUrl(member.Id));

        var response = await manager.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Active", (await response.Content.ReadFromJsonAsync<MembershipPayload>(Ct))!.State);
        await ApiEvidence.WriteAsync("Techo_reactivar_dentro_del_techo_200.json", request, null, response);
    }

    [Fact]
    public async Task ReactivatingAMemberThatIsNotSuspendedKeepsTheNotReactivatable422()
    {
        var factory = await SeedTenantAsync();
        using var admin = Admin(factory);
        await CreateRoleAsync(admin, "config", ConfigPermissions);
        var member = await InviteAsync(admin, ConfigRole);
        using var manager = Client(factory, TenancyPermissions.AdvisorshipManage, TenancyPermissions.AdvisorshipRead);

        var response = await manager.PostAsync(ReactivateUrl(member.Id), null, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("tenancy.membership.not_reactivatable", problem.GetProperty("code").GetString());
    }

    // ---- helpers ----

    private string ReactivateUrl(Guid membershipId) => $"{MembershipsUrl}/{membershipId}/reactivate";

    // Suspender por SQL: el estado es lo que la reactivación exige, no el camino para llegar a él.
    private static async Task SuspendAsync(QepApiFactory factory, Guid membershipId)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", membershipId);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // El tenant se inserta directo y después del arranque, así que nace sin los roles que el alta le sembraría.
    private async Task<QepApiFactory> SeedTenantAsync()
    {
        var factory = host.Factory();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        dbContext.Tenants.Add(Tenant.Create(
            new TenantId(Guid.Parse(_tenantId)),
            $"t-{Guid.NewGuid():N}",
            "QCode Demo",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            MembershipId.New(),
            DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(Ct);

        await using var seeding = factory.Services.CreateAsyncScope();
        await seeding.ServiceProvider.GetRequiredService<ITenantRoleSeeder>().SeedAsync(Guid.Parse(_tenantId), Ct);
        return factory;
    }

    private HttpClient Admin(QepApiFactory factory) => Client(factory, [.. StubPermissions.Admin(factory.Services)]);

    private HttpClient Client(QepApiFactory factory, params string[] permissions)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", _tenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        return client;
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, object body, long? version = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        if (version is not null)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        }

        return request;
    }

    private async Task<RolePayload> CreateRoleAsync(HttpClient client, string key, string[] permissions)
    {
        var response = await client.PostAsJsonAsync(
            RolesUrl, new { key, displayName = key, description = string.Empty, permissions }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RolePayload>(Ct))!;
    }

    private async Task<MembershipPayload> InviteAsync(HttpClient client, string[] roles)
    {
        var response = await client.PostAsJsonAsync(
            MembershipsUrl, new { email = NewEmail(), displayName = "Ana Pérez", roles }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MembershipPayload>(Ct))!;
    }

    private static async Task AssertExceedsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(ExceedsOwnPermissions, problem.GetProperty("code").GetString());
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql, object value)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("value", value);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static string NewEmail() => $"invitee-{Guid.NewGuid():N}@example.com";

    private sealed record MembershipPayload(Guid Id, IReadOnlyCollection<string> Roles, long Version, string State);

    private sealed record MembershipListPayload(IReadOnlyList<MembershipPayload> Items);

    private sealed record RolePayload(
        Guid? Id, string Role, string DisplayName, IReadOnlyCollection<string> Permissions, long Version);
}
