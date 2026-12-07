using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Messaging.Application;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-10 §5.1 (D-A1) y §11: las membresías activas del tenant cuyos roles conceden manage, por
/// nombre; ni las de otro tenant, ni las suspendidas, ni las sin manage.</summary>
public sealed class AssigneesApiTests
{
    [Fact]
    public async Task OnlyActiveMembersThatCanReplyAreListedByName()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        var other = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var (beatriz, _) = await SeedMemberAsync(connectionString, tenant.TenantId, "Beatriz", "advisor");
        await SeedMemberAsync(connectionString, tenant.TenantId, "Carlos", "billing");
        await SeedMemberAsync(connectionString, tenant.TenantId, "Diana", "advisor", state: "Suspended");
        await SeedMemberAsync(connectionString, other.TenantId, "Elena", "advisor");
        var owner = await OwnerMembershipIdAsync(connectionString, tenant);
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);

        var body = await client.GetFromJsonAsync<JsonElement>(AssigneesUrl(tenant.TenantId), TestContext.Current.CancellationToken);

        var items = body.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("memberId").GetGuid(), item.GetProperty("displayName").GetString())).ToArray();
        Assert.Contains((beatriz, "Beatriz"), items);
        Assert.Contains(items, item => item.Item1 == owner);
        Assert.Equal(2, items.Length);
        Assert.Equal(items.OrderBy(item => item.Item2, StringComparer.CurrentCultureIgnoreCase), items);
        var mine = body.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("isMe").GetBoolean()).Select(item => item.GetProperty("memberId").GetGuid());
        Assert.Equal([owner], mine);
    }

    /// <summary>Spec 2026-12-06 B1 (criterio 8): sólo cuentan las abiertas asignadas a la persona, del tenant de la ruta; el mismo número
    /// que <c>mine</c> de los contadores de la bandeja.</summary>
    [Fact]
    public async Task OpenConversationsCountOnlyOpenOnesAssignedToEachPerson()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        var other = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var (beatriz, _) = await SeedMemberAsync(connectionString, tenant.TenantId, "Beatriz", "advisor");
        var (foreign, _) = await SeedMemberAsync(connectionString, other.TenantId, "Elena", "advisor");
        var owner = await OwnerMembershipIdAsync(connectionString, tenant);
        var connection = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        var otherConnection = await SeedWhatsAppConnectionAsync(factory, other.TenantId, "Ajena", "333", "444");
        var openOne = await SeedConversationAsync(factory, tenant.TenantId, connection, "573000000001");
        var openTwo = await SeedConversationAsync(factory, tenant.TenantId, connection, "573000000002");
        var resolved = await SeedConversationAsync(factory, tenant.TenantId, connection, "573000000003");
        await SeedConversationAsync(factory, tenant.TenantId, connection, "573000000004");
        var foreignOpen = await SeedConversationAsync(factory, other.TenantId, otherConnection, "573000000005");
        const string assign = "UPDATE messaging.conversations SET assigned_member_id = @m, assigned_at = now() WHERE id = @id";
        await ExecuteAsync(connectionString, assign, ("m", beatriz), ("id", openOne));
        await ExecuteAsync(connectionString, assign, ("m", beatriz), ("id", openTwo));
        await ExecuteAsync(connectionString, assign, ("m", beatriz), ("id", resolved));
        await ExecuteAsync(connectionString, "UPDATE messaging.conversations SET status = 'Resolved' WHERE id = @id", ("id", resolved));
        await ExecuteAsync(connectionString, assign, ("m", foreign), ("id", foreignOpen));
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);

        var body = await client.GetFromJsonAsync<JsonElement>(AssigneesUrl(tenant.TenantId), TestContext.Current.CancellationToken);

        var open = body.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("memberId").GetGuid(), item => item.GetProperty("openConversations").GetInt32());
        Assert.Equal(2, open[beatriz]);
        Assert.Equal(0, open[owner]);
        Assert.Equal(2, open.Count);
    }

    /// <summary>Spec 2026-12-06 B2 (criterio 8): los equipos creados por la API salen en cada persona, por nombre y sólo los del tenant; quien no
    /// está en ninguno trae la lista vacía.</summary>
    [Fact]
    public async Task AssigneesCarryTheirTeamsAndOpenConversations()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        var other = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        await EnableMessagingAsync(connectionString, other.TenantId);
        var (beatriz, _) = await SeedMemberAsync(connectionString, tenant.TenantId, "Beatriz", "advisor");
        var owner = await OwnerMembershipIdAsync(connectionString, tenant);
        var connection = await SeedWhatsAppConnectionAsync(factory, tenant.TenantId, "Ventas", "111", "222");
        var conversation = await SeedConversationAsync(factory, tenant.TenantId, connection, "573000000001");
        await ExecuteAsync(
            connectionString,
            "UPDATE messaging.conversations SET assigned_member_id = @m, assigned_at = now() WHERE id = @id",
            ("m", beatriz), ("id", conversation));
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, [.. ManagePermissions, MessagingPermissions.TeamManage]);
        using var otherClient = CreateClient(factory, other.OwnerUserId, other.TenantId, TeamPermissions);
        var sales = await CreateTeamAsync(client, tenant.TenantId, "Ventas", beatriz);
        var support = await CreateTeamAsync(client, tenant.TenantId, "Soporte", beatriz);
        await CreateTeamAsync(otherClient, other.TenantId, "Ajeno");

        var body = await client.GetFromJsonAsync<JsonElement>(AssigneesUrl(tenant.TenantId), TestContext.Current.CancellationToken);

        var items = body.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("memberId").GetGuid());
        var teams = items[beatriz].GetProperty("teams").EnumerateArray().Select(team => (team.GetProperty("teamId").GetGuid(), team.GetProperty("name").GetString())).ToArray();
        Assert.Equal([(support, "Soporte"), (sales, "Ventas")], teams);
        Assert.Equal(1, items[beatriz].GetProperty("openConversations").GetInt32());
        Assert.Equal(JsonValueKind.Array, items[owner].GetProperty("teams").ValueKind);
        Assert.Equal(0, items[owner].GetProperty("teams").GetArrayLength());
        Assert.Equal(0, items[owner].GetProperty("openConversations").GetInt32());
    }

    private static async Task<Guid> CreateTeamAsync(HttpClient client, Guid tenantId, string name, params Guid[] memberIds)
    {
        var response = await SendAsync(client, HttpMethod.Post, TeamsUrl(tenantId), new { name, memberIds });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task ReadingAssigneesNeedsManage()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ReadPermissions);

        var response = await client.GetAsync(AssigneesUrl(tenant.TenantId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
