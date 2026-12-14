using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Hr.Application;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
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

    // El cuerpo solo no dice nada cuando la respuesta viene vacía: el mensaje lleva también el estado.
    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response) =>
        Assert.True(
            response.StatusCode == expected,
            $"Se esperaba {(int)expected} y llegó {(int)response.StatusCode}: {await HrApiHarness.BodyAsync(response)}");

    // El correo es único en Identity y la base es una para toda la clase: cada tenant usa el suyo.
    private static string WorkEmailOf(HrTenant tenant) => $"ana.trabajo.{tenant.IdText[^2..]}@example.com";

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
