using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Hr.Application;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// «Dar acceso» desde la ficha (spec 2026-12-13): <c>POST /hr/employees/{id}/access</c> invita el correo del trabajo con el rol
/// «Empleado» y deja el vínculo. Cada prueba trabaja en su propio tenant, con los módulos encendidos y el rol sembrado.
/// </summary>
public sealed class EmployeeAccessApiTests : IClassFixture<HrApiFixture>
{
    // Los dos permisos del contrato más el único del rol «Empleado»: el techo de privilegios no deja conceder lo que no se tiene.
    private static readonly string[] Granting = [.. AllPermissions, "advisorship.invite", "payroll.request.own"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public EmployeeAccessApiTests(HrApiFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task GrantingAccessInvitesTheWorkEmailWithTheEmployeeRoleAndLinksTheFile()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var workEmail = WorkEmailOf(tenant);
        var hired = await HireWithWorkEmailAsync(tenant, workEmail);
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var member = (await JsonOfAsync(response)).GetProperty("employee").GetProperty("member");
        var memberId = member.GetProperty("memberId").GetGuid();
        Assert.False(member.GetProperty("isActive").GetBoolean());
        Assert.True(member.GetProperty("invitationPending").GetBoolean());

        var membership = await MembershipAsync(memberId);
        Assert.Equal(MembershipState.Invited, membership.State);
        Assert.Equal(["employee"], membership.Roles);
        Assert.Equal(workEmail, await EmailOfAsync(membership.UserId));

        var activity = await JsonOfAsync(await tenant.Hr.GetAsync($"{EmployeeUrl(tenant, hired)}/activity", Ct));
        var entry = activity.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("action").GetString() == "PersonalDataUpdated");
        Assert.Contains(entry.GetProperty("changes").EnumerateArray(), change => change.GetProperty("field").GetString() == "memberId");

        await ApiEvidence.WriteAsync(
            "EmployeeAccess_dar_acceso_vincula_la_ficha.json", response.RequestMessage!, null, response);
    }

    [Fact]
    public async Task GrantingAccessAgainWithALiveInvitationKeepsTheLinkAndSendsNoMail()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant));
        using var client = tenant.Client(Granting);
        var first = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);
        await AssertStatusAsync(HttpStatusCode.OK, first);
        var memberId = MemberIdOf(await JsonOfAsync(first));
        var membershipsBefore = await CountMembershipsAsync(tenant);
        Assert.Equal(1, await CountInvitationMailsAsync(memberId));

        var second = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.OK, second);
        Assert.Equal(memberId, MemberIdOf(await JsonOfAsync(second)));
        Assert.Equal(membershipsBefore, await CountMembershipsAsync(tenant));
        Assert.Equal(["employee"], (await MembershipAsync(memberId)).Roles);
        Assert.Equal(1, await CountInvitationMailsAsync(memberId));
    }

    [Fact]
    public async Task GrantingAccessWithALapsedInvitationRenewsItAndSendsTheMail()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant));
        using var client = tenant.Client(Granting);
        var first = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);
        await AssertStatusAsync(HttpStatusCode.OK, first);
        var memberId = MemberIdOf(await JsonOfAsync(first));
        await LapseInvitationAsync(memberId);

        var second = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.OK, second);
        Assert.Equal(memberId, MemberIdOf(await JsonOfAsync(second)));
        var membership = await MembershipAsync(memberId);
        Assert.Equal(MembershipState.Invited, membership.State);
        Assert.True(membership.ExpiresAt > DateTimeOffset.UtcNow);
        Assert.Equal(2, await CountInvitationMailsAsync(memberId));
    }

    [Fact]
    public async Task AFileWithoutWorkEmailIs422OnWorkEmail()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var hired = await HireWithWorkEmailAsync(tenant, null);
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, response);
        var problem = await JsonOfAsync(response);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.True(HasError(problem, "workEmail"), problem.GetRawText());
        Assert.Equal(0, await CountMembershipsAsync(tenant));
    }

    [Fact]
    public async Task AWorkEmailAlreadyLinkedToAnotherEmployeeIs409MemberTaken()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var setup = await SeedSetupAsync(tenant);
        var member = await SeedMemberAsync(_fixture.Factory, WorkEmailOf(tenant), "Ana", "admin", tenantId: tenant.IdText);
        await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant), "1001", member, setup);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant), "1002", setup: setup);
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.Conflict, response);
        Assert.Equal("hr.employee.member_taken", CodeOf(await JsonOfAsync(response)));
        await AssertNotLinkedAsync(tenant, hired);
    }

    [Fact]
    public async Task AFileLinkedToSomeoneElseIs409MemberTaken()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var other = await SeedMemberAsync(
            _fixture.Factory, $"otra.{Suffix(tenant)}@example.com", "Otra", "admin", tenantId: tenant.IdText);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant), memberId: other);
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.Conflict, response);
        Assert.Equal("hr.employee.member_taken", CodeOf(await JsonOfAsync(response)));
        Assert.Equal(1, await CountMembershipsAsync(tenant));
        var detail = await GetEmployeeAsync(tenant, hired);
        Assert.Equal(other, MemberIdOf(detail));
    }

    [Fact]
    public async Task ASuspendedMemberIs422MemberInvalid()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var member = await SeedMemberAsync(_fixture.Factory, WorkEmailOf(tenant), "Ana", "admin", tenantId: tenant.IdText);
        await SuspendAsync(tenant, member);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant));
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, response);
        Assert.Equal("hr.employee.member_invalid", CodeOf(await JsonOfAsync(response)));
        await AssertNotLinkedAsync(tenant, hired);
    }

    [Fact]
    public async Task AnActiveMemberIsLinkedWithoutChangingTheirRoles()
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var member = await SeedMemberAsync(_fixture.Factory, WorkEmailOf(tenant), "Ana", "admin", tenantId: tenant.IdText);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant));
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var detail = await JsonOfAsync(response);
        Assert.Equal(member, MemberIdOf(detail));
        Assert.False(detail.GetProperty("employee").GetProperty("member").GetProperty("invitationPending").GetBoolean());
        Assert.Equal(["admin"], (await MembershipAsync(member)).Roles);
    }

    [Fact]
    public Task WithoutAdvisorshipInviteIs403() => IsForbiddenWithoutAsync("advisorship.invite");

    [Fact]
    public Task WithoutEmployeeManageIs403() => IsForbiddenWithoutAsync(HrPermissions.EmployeeManage);

    [Fact]
    public async Task AnotherTenantIs403()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var other = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(other);
        var hired = await HireWithWorkEmailAsync(other, WorkEmailOf(other));
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(AccessUrl(other, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.Forbidden, response);
        Assert.Equal("authorization.denied", CodeOf(await JsonOfAsync(response)));
        await AssertNotLinkedAsync(other, hired);
    }

    [Fact]
    public async Task AnEmployeeOfAnotherTenantIs404()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var other = await NewTenantAsync(_fixture);
        var hired = await HireWithWorkEmailAsync(other, WorkEmailOf(other));
        using var client = tenant.Client(Granting);

        var response = await client.PostAsync(
            $"{tenant.Url}/employees/{hired.GetProperty("employee").GetProperty("id").GetGuid()}/access", null, Ct);

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
        Assert.Equal("hr.employee.not_found", CodeOf(await JsonOfAsync(response)));
    }

    private async Task IsForbiddenWithoutAsync(string permission)
    {
        using var tenant = await NewTenantAsync(_fixture);
        await SeedEmployeeRoleAsync(tenant);
        var hired = await HireWithWorkEmailAsync(tenant, WorkEmailOf(tenant));
        using var client = tenant.Client([.. Granting.Where(granted => granted != permission)]);

        var response = await client.PostAsync(AccessUrl(tenant, hired), null, Ct);

        await AssertStatusAsync(HttpStatusCode.Forbidden, response);
        Assert.Equal(0, await CountMembershipsAsync(tenant));
        await AssertNotLinkedAsync(tenant, hired);
    }

    private static string Suffix(HrTenant tenant) => tenant.IdText[^2..];

    // El correo es único en Identity y la base es una para toda la clase: cada tenant usa el suyo.
    private static string WorkEmailOf(HrTenant tenant) => $"ana.trabajo.{Suffix(tenant)}@example.com";

    private static Guid MemberIdOf(JsonElement detail) =>
        detail.GetProperty("employee").GetProperty("member").GetProperty("memberId").GetGuid();

    private static async Task AssertNotLinkedAsync(HrTenant tenant, JsonElement hired) =>
        Assert.Equal(
            JsonValueKind.Null,
            (await GetEmployeeAsync(tenant, hired)).GetProperty("employee").GetProperty("member").ValueKind);

    private async Task<int> CountMembershipsAsync(HrTenant tenant)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var id = new Modules.Tenancy.Domain.TenantId(tenant.Id);
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Memberships.AsNoTracking()
            .CountAsync(membership => membership.TenantId == id, Ct);
    }

    private async Task SuspendAsync(HrTenant tenant, Guid memberId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(tenant.Id);
        var row = await tenancy.Tenants.SingleAsync(candidate => candidate.Id == id, Ct);
        (await tenancy.Memberships.SingleAsync(membership => membership.Id == new MembershipId(memberId), Ct))
            .Suspend(row, DateTimeOffset.UtcNow);
        await tenancy.SaveChangesAsync(Ct);
    }

    // El correo sale del outbox: cada evento `membership-invited` es un correo que se le manda a la persona.
    private async Task<long> CountInvitationMailsAsync(Guid memberId)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT COUNT(*) FROM platform.outbox_messages
            WHERE event_name = 'tenancy.membership-invited.v1' AND payload::text LIKE '%' || @membershipId || '%'
            """,
            connection);
        command.Parameters.AddWithValue("membershipId", memberId.ToString());
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task LapseInvitationAsync(Guid memberId)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE tenancy.memberships SET expires_at = @expiresAt WHERE id = @id", connection);
        command.Parameters.AddWithValue("expiresAt", DateTimeOffset.UtcNow.AddHours(-1));
        command.Parameters.AddWithValue("id", memberId);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(
            _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        return connection;
    }

    // El cuerpo solo no dice nada cuando la respuesta viene vacía: el mensaje lleva también el estado.
    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response) =>
        Assert.True(
            response.StatusCode == expected,
            $"Se esperaba {(int)expected} y llegó {(int)response.StatusCode}: {await HrApiHarness.BodyAsync(response)}");

    private static string AccessUrl(HrTenant tenant, JsonElement detail) => $"{EmployeeUrl(tenant, detail)}/access";

    private async Task SeedEmployeeRoleAsync(HrTenant tenant)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantRoleSeeder>()
            .SeedModuleTemplatesAsync(tenant.Id, [TenantModuleKeys.Hr], Ct);
    }

    private static async Task<JsonElement> HireWithWorkEmailAsync(
        HrTenant tenant, string? workEmail, string documentNumber = "1020304050", Guid? memberId = null, SeededSetup? setup = null)
    {
        setup ??= await SeedSetupAsync(tenant);
        var body = HireBody(setup, documentNumber: documentNumber, memberId: memberId);
        body["workEmail"] = workEmail;
        return await HireAsync(tenant, body);
    }

    private async Task<Membership> MembershipAsync(Guid memberId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Memberships.AsNoTracking()
            .SingleAsync(membership => membership.Id == new MembershipId(memberId), Ct);
    }

    private async Task<string> EmailOfAsync(Guid userId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var id = new UserId(userId);
        return (await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking()
            .SingleAsync(user => user.Id == id, Ct)).Email;
    }
}
