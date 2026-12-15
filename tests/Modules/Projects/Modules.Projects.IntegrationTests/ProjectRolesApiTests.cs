using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-15, tarea 1.4: los roles por HTTP, de punta a punta, con la base migrada. Datos de seed: «Desarrollador», «Diseñador».</summary>
public sealed class ProjectRolesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string RolesUrl(string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/roles";

    private static object Row(Guid id, string name, decimal rate, bool archived = false) =>
        new { id, name, hourlyRate = rate, archived };

    private static async Task<List<ProjectRoleDto>> RolesOfAsync(HttpResponseMessage response)
    {
        var roles = await response.Content.ReadFromJsonAsync<List<ProjectRoleDto>>(Ct);
        Assert.NotNull(roles);
        return roles;
    }

    private static async Task<List<ProjectRoleDto>> GetRolesAsync(HttpClient client)
    {
        using var response = await client.GetAsync(RolesUrl(), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await RolesOfAsync(response);
    }

    private static async Task<(string? Code, Dictionary<string, string[]> Errors)> ProblemOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var root = document.RootElement;
        var errors = new Dictionary<string, string[]>();
        if (root.TryGetProperty("errors", out var map))
        {
            foreach (var property in map.EnumerateObject())
            {
                errors[property.Name] = property.Value.EnumerateArray().Select(item => item.GetString()!).ToArray();
            }
        }

        return (root.TryGetProperty("code", out var code) ? code.GetString() : null, errors);
    }

    [Fact]
    public async Task PutRolesCreatesRenamesArchivesRestoresAndKeepsTheOrder()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();
        var designer = Guid.CreateVersion7();
        var qa = Guid.CreateVersion7();

        using var first = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(developer, "Desarrollador", 120_000m), Row(designer, "Diseñador", 90_000m) },
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var afterFirst = await RolesOfAsync(first);
        Assert.Equal([developer, designer], afterFirst.Select(role => role.Id));
        Assert.Equal([120_000m, 90_000m], afterFirst.Select(role => role.HourlyRate));
        Assert.Equal(afterFirst, await GetRolesAsync(manager));

        var secondBody = new
        {
            roles = new[] { Row(designer, "Diseñadora UX", 95_000m), Row(developer, "Desarrollador", 120_000m, archived: true), Row(qa, "QA", 70_000m) },
        };
        using var second = await SendAsync(manager, HttpMethod.Put, RolesUrl(), secondBody, "projects_roles_put_saved.json");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var afterSecond = await RolesOfAsync(second);
        Assert.Equal([designer, developer, qa], afterSecond.Select(role => role.Id));
        Assert.Equal(["Diseñadora UX", "Desarrollador", "QA"], afterSecond.Select(role => role.Name));
        Assert.Equal([95_000m, 120_000m, 70_000m], afterSecond.Select(role => role.HourlyRate));
        Assert.Equal([false, true, false], afterSecond.Select(role => role.Archived));
        Assert.Equal(afterSecond, await GetRolesAsync(manager));

        using var third = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(designer, "Diseñadora UX", 95_000m), Row(developer, "Desarrollador", 120_000m), Row(qa, "QA", 70_000m) },
        });
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        var afterThird = await RolesOfAsync(third);
        Assert.Equal([false, false, false], afterThird.Select(role => role.Archived));
        Assert.Equal(afterThird, await GetRolesAsync(manager));

        Assert.Equal(3, await CountAuditEntriesAsync(factory, "projects.roles.replaced", TenantId));
    }

    [Fact]
    public async Task AnEmptyNameIs422WithTheRowKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager,
            HttpMethod.Put,
            RolesUrl(),
            new { roles = new[] { Row(Guid.CreateVersion7(), "Desarrollador", 120_000m), Row(Guid.CreateVersion7(), "", 90_000m) } },
            "projects_roles_name_required.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["Escribe el nombre del rol."], errors["roles[1].name"]);
        Assert.Empty(await GetRolesAsync(manager));
    }

    [Fact]
    public async Task ARepeatedNameIgnoringCaseIs422NameTaken()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var saved = Guid.CreateVersion7();
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(saved, "Diseñador", 90_000m) } });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(
            manager,
            HttpMethod.Put,
            RolesUrl(),
            new
            {
                roles = new[]
                {
                    Row(saved, "Diseñador", 90_000m),
                    Row(Guid.CreateVersion7(), "Desarrollador", 120_000m),
                    Row(Guid.CreateVersion7(), "DESARROLLADOR", 100_000m),
                },
            },
            "projects_roles_name_taken.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.role.name_taken", code);
        Assert.Contains("roles[2].name", errors.Keys);
        var stored = await GetRolesAsync(manager);
        var only = Assert.Single(stored);
        Assert.Equal("Diseñador", only.Name);
    }

    [Fact]
    public async Task ASavedRoleMissingFromTheBodyIs422OnRoles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();
        var designer = Guid.CreateVersion7();
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(developer, "Desarrollador", 120_000m), Row(designer, "Diseñador", 90_000m) },
        });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(
            manager,
            HttpMethod.Put,
            RolesUrl(),
            new { roles = new[] { Row(developer, "Desarrollador", 120_000m) } },
            "projects_roles_missing_saved_role.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Contains("roles", errors.Keys);
        Assert.Equal([developer, designer], (await GetRolesAsync(manager)).Select(role => role.Id));
    }

    [Fact]
    public async Task AnIdOfAnotherTenantsRoleIs422OnRoles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var manager = CreateManager(factory);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var foreignId = Guid.CreateVersion7();
        using var foreign = await SendAsync(
            outsider, HttpMethod.Put, RolesUrl(OtherTenantId), new { roles = new[] { Row(foreignId, "Diseñador", 90_000m) } });
        Assert.Equal(HttpStatusCode.OK, foreign.StatusCode);

        using var response = await SendAsync(
            manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(foreignId, "Desarrollador", 120_000m) } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Contains("roles", errors.Keys);
        Assert.Empty(await GetRolesAsync(manager));
        Assert.Equal("Diseñador", Assert.Single(await RolesOfAsync(await outsider.GetAsync(RolesUrl(OtherTenantId), Ct))).Name);
    }

    [Fact]
    public async Task WithOnlyReadTheRolesHaveNoRate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(Guid.CreateVersion7(), "Desarrollador", 120_000m), Row(Guid.CreateVersion7(), "Diseñador", 90_000m, archived: true) },
        });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(reader, HttpMethod.Get, RolesUrl(), evidenceFile: "projects_roles_read_without_rate.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var roles = await RolesOfAsync(response);
        Assert.Equal(["Desarrollador", "Diseñador"], roles.Select(role => role.Name));
        Assert.All(roles, role =>
        {
            Assert.Null(role.HourlyRate);
            Assert.Equal(0, role.QuotationCount);
        });
        // La tarifa no viaja ni como cero: el campo sale null en el cuerpo.
        Assert.DoesNotContain("120000", await BodyAsync(response), StringComparison.Ordinal);

        using var write = await SendAsync(reader, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(Guid.CreateVersion7(), "Intruso", 1m) } });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(["Desarrollador", "Diseñador"], (await GetRolesAsync(manager)).Select(role => role.Name));
    }
}
