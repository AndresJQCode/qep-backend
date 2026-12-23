using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19, paso 4: <c>GET /projects/members</c>, los miembros que pueden ser responsables de un proyecto o trabajar su
/// tablero. Quién lo es se calcula con los roles de la base: los cuatro miembros se siembran con roles reales.</summary>
public sealed class ProjectMembersApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheMembersAreTheActiveOnesWithWorkOrManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await ProjectsQuotationSeed.SeedMembersAsync(factory);
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/members", evidenceFile: "projects_members.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await BodyAsync(response)).RootElement;
        var rows = body.EnumerateArray().ToList();
        Assert.Equal(["Lina Líder", "Walter Trabajador"], rows.Select(row => row.GetProperty("name").GetString()));
        Assert.Equal([members.Lead.MembershipId, members.Worker.MembershipId], rows.Select(row => row.GetProperty("memberId").GetGuid()));
        Assert.Equal(
            ["lina.lider@example.com", "walter.trabajador@example.com"],
            rows.Select(row => row.GetProperty("email").GetString()));
    }

    [Fact]
    public async Task WithoutProjectsReadTheMembersAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Work);

        using var response = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/members");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
