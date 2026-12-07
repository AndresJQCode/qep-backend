using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-06 §6 A5: los equipos de la bandeja de punta a punta: el contrato, la pertenencia guardada, el control de versión,
/// el permiso y la auditoría en la misma transacción.</summary>
public sealed class TeamApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(
        PooledLease Lease,
        WebApplicationFactory<Program> Factory,
        string ConnectionString,
        RegisteredTenant Tenant,
        Guid Owner,
        Guid Beatriz,
        HttpClient Client) : IAsyncDisposable
    {
        public string Url => TeamsUrl(Tenant.TenantId);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            Factory.Dispose();
            await Lease.DisposeAsync();
        }
    }

    private static async Task<Fixture> ArrangeAsync()
    {
        var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var (beatriz, _) = await SeedMemberAsync(connectionString, tenant.TenantId, "Beatriz", "advisor");
        var owner = await OwnerMembershipIdAsync(connectionString, tenant);
        var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, TeamPermissions);
        return new Fixture(lease, factory, connectionString, tenant, owner, beatriz, client);
    }

    private static object Body(string? name, params Guid[] memberIds) => new { name, memberIds };

    private static async Task<JsonElement> CreateOkAsync(Fixture f, string name, params Guid[] memberIds)
    {
        var response = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body(name, memberIds));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static string UrlOf(Fixture f, JsonElement team) => $"{f.Url}/{team.GetProperty("id").GetGuid()}";

    private static string IfMatch(JsonElement team) => $"\"{team.GetProperty("version").GetInt64()}\"";

    private static Guid[] MemberIds(JsonElement team) =>
        team.GetProperty("members").EnumerateArray().Select(member => member.GetProperty("memberId").GetGuid()).ToArray();

    private static Task<long> AuditCountAsync(Fixture f, string action) =>
        CountAsync(f.ConnectionString, "SELECT count(*) FROM audit.entries WHERE action = @a AND tenant_id = @t", ("a", action), ("t", f.Tenant.TenantId));

    private static Task<long> StoredMembersAsync(Fixture f, Guid teamId) =>
        CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.team_members WHERE team_id = @id", ("id", teamId));

    [Fact]
    public async Task CreateReturnsTheTeamWithItsMembersByName()
    {
        await using var f = await ArrangeAsync();

        var response = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body("  Ventas ", f.Owner, f.Beatriz));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var team = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = team.GetProperty("id").GetGuid();
        Assert.EndsWith($"/messaging/teams/{id}", response.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Ventas", team.GetProperty("name").GetString());
        Assert.Equal(1L, team.GetProperty("version").GetInt64());
        var names = team.GetProperty("members").EnumerateArray().Select(member => member.GetProperty("displayName").GetString()!).ToArray();
        Assert.Equal(2, names.Length);
        Assert.Equal(names.Order(StringComparer.CurrentCultureIgnoreCase), names);
        Assert.Contains(f.Beatriz, MemberIds(team));
        Assert.Contains(f.Owner, MemberIds(team));
        Assert.Equal(2L, await StoredMembersAsync(f, id));
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.created"));
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.members_changed"));
    }

    [Fact]
    public async Task AnEmptyTeamIsCreatedWithoutAMembersAudit()
    {
        await using var f = await ArrangeAsync();

        var team = await CreateOkAsync(f, "Vacío");

        Assert.Equal(0, team.GetProperty("members").GetArrayLength());
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.created"));
        Assert.Equal(0L, await AuditCountAsync(f, "messaging.team.members_changed"));
    }

    [Fact]
    public async Task TheListBringsTheTeamsByNameAndThePeopleWhoCanReply()
    {
        await using var f = await ArrangeAsync();
        await CreateOkAsync(f, "Ventas", f.Beatriz);
        await CreateOkAsync(f, "Soporte", f.Owner);
        using var reader = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId, ReadPermissions);
        using var manager = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId, ManagePermissions);

        var list = await reader.GetFromJsonAsync<JsonElement>(f.Url, Ct);
        var assignees = await manager.GetFromJsonAsync<JsonElement>(AssigneesUrl(f.Tenant.TenantId), Ct);

        Assert.Equal(["Soporte", "Ventas"], list.GetProperty("items").EnumerateArray().Select(team => team.GetProperty("name").GetString()!).ToArray());
        var people = list.GetProperty("people").EnumerateArray().Select(person => (person.GetProperty("memberId").GetGuid(), person.GetProperty("displayName").GetString())).ToArray();
        var expected = assignees.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("memberId").GetGuid(), item.GetProperty("displayName").GetString())).ToArray();
        Assert.Equal(expected, people);
        Assert.All(list.GetProperty("people").EnumerateArray(), person => Assert.False(person.TryGetProperty("isMe", out _)));
        var sales = list.GetProperty("items").EnumerateArray().Single(team => team.GetProperty("name").GetString() == "Ventas");
        Assert.Equal([f.Beatriz], MemberIds(sales));
    }

    [Fact]
    public async Task ANameInUseIs409AndAnInvalidBodyIs422WithTheField()
    {
        await using var f = await ArrangeAsync();
        await CreateOkAsync(f, "Ventas");

        var taken = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body("  VENTAS "));
        var blank = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body("   "));
        var tooLong = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body(new string('a', 61)));
        var nullMembers = await SendAsync(f.Client, HttpMethod.Post, f.Url, new { name = "Sin lista" });
        var repeated = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body("Repetidos", f.Beatriz, f.Beatriz));
        var empty = await SendAsync(f.Client, HttpMethod.Post, f.Url, new { });

        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("messaging.team.name_taken", (await ProblemAsync(taken)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        var blankProblem = await ProblemAsync(blank);
        Assert.Equal("validation.failed", blankProblem.Code);
        Assert.Equal(["Name"], blankProblem.ErrorKeys);
        Assert.Equal(["Name"], (await ProblemAsync(tooLong)).ErrorKeys);
        Assert.Equal(["MemberIds"], (await ProblemAsync(nullMembers)).ErrorKeys);
        Assert.Equal(["MemberIds"], (await ProblemAsync(repeated)).ErrorKeys);
        Assert.Equal(["MemberIds", "Name"], (await ProblemAsync(empty)).ErrorKeys);
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.teams"));
    }

    [Fact]
    public async Task AMemberWhoCannotReplyIs422OnMemberIds()
    {
        await using var f = await ArrangeAsync();
        var other = await RegisterTenantAsync(f.Factory);
        var (foreign, _) = await SeedMemberAsync(f.ConnectionString, other.TenantId, "Elena", "advisor");
        var (suspended, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Diana", "advisor", state: "Suspended");
        var (billing, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Carlos", "billing");

        foreach (var invalid in new[] { foreign, suspended, billing, Guid.CreateVersion7() })
        {
            var response = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body("Ventas", f.Beatriz, invalid));

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var problem = await ProblemAsync(response);
            Assert.Equal("validation.failed", problem.Code);
            Assert.Equal(["MemberIds"], problem.ErrorKeys);
        }

        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.teams"));
        Assert.Equal(0L, await AuditCountAsync(f, "messaging.team.created"));
    }

    [Fact]
    public async Task APersonCanBelongToSeveralTeams()
    {
        await using var f = await ArrangeAsync();

        var sales = await CreateOkAsync(f, "Ventas", f.Beatriz);
        var support = await CreateOkAsync(f, "Soporte", f.Beatriz);

        Assert.Equal([f.Beatriz], MemberIds(sales));
        Assert.Equal([f.Beatriz], MemberIds(support));
        Assert.Equal(2L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.team_members WHERE member_id = @m", ("m", f.Beatriz)));
    }

    [Fact]
    public async Task UpdateNeedsIfMatchAndReplacesTheMembers()
    {
        await using var f = await ArrangeAsync();
        var team = await CreateOkAsync(f, "Ventas", f.Beatriz);
        var url = UrlOf(f, team);

        var withoutIfMatch = await SendAsync(f.Client, HttpMethod.Put, url, Body("Comercial", f.Owner));
        var stale = await SendAsync(f.Client, HttpMethod.Put, url, Body("Comercial", f.Owner), ifMatch: "\"7\"");
        var ok = await SendAsync(f.Client, HttpMethod.Put, url, Body("Comercial", f.Owner), ifMatch: IfMatch(team));

        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutIfMatch.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemAsync(withoutIfMatch)).Code);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var updated = await ok.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Comercial", updated.GetProperty("name").GetString());
        Assert.Equal(2L, updated.GetProperty("version").GetInt64());
        Assert.Equal([f.Owner], MemberIds(updated));
        Assert.Equal(1L, await StoredMembersAsync(f, team.GetProperty("id").GetGuid()));
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.updated"));
        Assert.Equal(2L, await AuditCountAsync(f, "messaging.team.members_changed"));
    }

    [Fact]
    public async Task ARenameWithoutMemberChangesIsNotAuditedAsMembersChanged()
    {
        await using var f = await ArrangeAsync();
        var team = await CreateOkAsync(f, "Ventas", f.Beatriz);

        var response = await SendAsync(f.Client, HttpMethod.Put, UrlOf(f, team), Body("Comercial", f.Beatriz), ifMatch: IfMatch(team));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.updated"));
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.members_changed"));
    }

    [Fact]
    public async Task ARenameToAnotherTeamsNameIs409()
    {
        await using var f = await ArrangeAsync();
        await CreateOkAsync(f, "Ventas");
        var support = await CreateOkAsync(f, "Soporte");

        var response = await SendAsync(f.Client, HttpMethod.Put, UrlOf(f, support), Body("ventas"), ifMatch: IfMatch(support));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("messaging.team.name_taken", (await ProblemAsync(response)).Code);
        Assert.Equal(0L, await AuditCountAsync(f, "messaging.team.updated"));
    }

    [Fact]
    public async Task DeleteNeedsIfMatchAndRemovesTheMembers()
    {
        await using var f = await ArrangeAsync();
        var team = await CreateOkAsync(f, "Ventas", f.Beatriz, f.Owner);
        var url = UrlOf(f, team);

        var withoutIfMatch = await SendAsync(f.Client, HttpMethod.Delete, url);
        var stale = await SendAsync(f.Client, HttpMethod.Delete, url, ifMatch: "\"9\"");
        var ok = await SendAsync(f.Client, HttpMethod.Delete, url, ifMatch: IfMatch(team));

        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutIfMatch.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        Assert.Equal(0L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.teams"));
        Assert.Equal(0L, await StoredMembersAsync(f, team.GetProperty("id").GetGuid()));
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.deleted"));
    }

    [Fact]
    public async Task AMemberWhoLostAccessIsHiddenAndDroppedOnTheNextSave()
    {
        await using var f = await ArrangeAsync();
        var team = await CreateOkAsync(f, "Ventas", f.Beatriz, f.Owner);
        var id = team.GetProperty("id").GetGuid();
        await ExecuteAsync(f.ConnectionString, "UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = @id", ("id", f.Beatriz));

        var list = await f.Client.GetFromJsonAsync<JsonElement>(f.Url, Ct);

        var shown = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal([f.Owner], MemberIds(shown));
        Assert.DoesNotContain(list.GetProperty("people").EnumerateArray(), person => person.GetProperty("memberId").GetGuid() == f.Beatriz);
        Assert.Equal(2L, await StoredMembersAsync(f, id));

        var save = await SendAsync(f.Client, HttpMethod.Put, UrlOf(f, team), Body("Ventas", f.Owner), ifMatch: IfMatch(team));

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Equal(1L, await StoredMembersAsync(f, id));
        Assert.Equal(1L, await AuditCountAsync(f, "messaging.team.members_changed"));
    }

    [Fact]
    public async Task ManagingNeedsThePermissionTheTenantAndTheModule()
    {
        await using var f = await ArrangeAsync();
        var team = await CreateOkAsync(f, "Ventas", f.Beatriz);
        var url = UrlOf(f, team);
        var other = await RegisterTenantAsync(f.Factory);
        await EnableMessagingAsync(f.ConnectionString, other.TenantId);
        using var otherManager = CreateClient(f.Factory, other.OwnerUserId, other.TenantId, TeamPermissions);
        using var reader = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId, ReadPermissions);

        var read = await reader.GetAsync(f.Url, Ct);
        var create = await SendAsync(reader, HttpMethod.Post, f.Url, Body("Otro"));
        var update = await SendAsync(reader, HttpMethod.Put, url, Body("Otro"), ifMatch: IfMatch(team));
        var delete = await SendAsync(reader, HttpMethod.Delete, url, ifMatch: IfMatch(team));
        var otherTenant = await SendAsync(otherManager, HttpMethod.Post, f.Url, Body("Ajeno"));
        var otherTenantRead = await otherManager.GetAsync(f.Url, Ct);
        await ExecuteAsync(
            f.ConnectionString,
            "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = @t AND module_key = 'messaging'",
            ("t", f.Tenant.TenantId));
        var moduleOff = await SendAsync(f.Client, HttpMethod.Post, f.Url, Body("Apagado"));

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenantRead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, moduleOff.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", (await ProblemAsync(moduleOff)).Code);
        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.teams"));
    }

    [Fact]
    public async Task AnUnknownTeamIs404()
    {
        await using var f = await ArrangeAsync();
        var other = await RegisterTenantAsync(f.Factory);
        await EnableMessagingAsync(f.ConnectionString, other.TenantId);
        using var otherManager = CreateClient(f.Factory, other.OwnerUserId, other.TenantId, TeamPermissions);
        var foreign = await (await SendAsync(otherManager, HttpMethod.Post, TeamsUrl(other.TenantId), Body("Ajeno"))).Content.ReadFromJsonAsync<JsonElement>(Ct);

        foreach (var id in new[] { Guid.CreateVersion7(), foreign.GetProperty("id").GetGuid() })
        {
            var put = await SendAsync(f.Client, HttpMethod.Put, $"{f.Url}/{id}", Body("Ventas"), ifMatch: "\"1\"");
            var delete = await SendAsync(f.Client, HttpMethod.Delete, $"{f.Url}/{id}", ifMatch: "\"1\"");

            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
            Assert.Equal("messaging.team.not_found", (await ProblemAsync(put)).Code);
            Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
            Assert.Equal("messaging.team.not_found", (await ProblemAsync(delete)).Code);
        }

        Assert.Equal(1L, await CountAsync(f.ConnectionString, "SELECT count(*) FROM messaging.teams WHERE tenant_id = @t", ("t", other.TenantId)));
    }
}
