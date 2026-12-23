using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Las rutas del borrador de cobro por horas contra Postgres (spec 2026-12-23, tarjeta 650).</summary>
public sealed class ProjectChargeDraftsApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static string DraftsUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/charges/drafts";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static Task<HttpResponseMessage> CreateDraftAsync(HttpClient client, Guid projectId, string through = "2026-12-22") =>
        SendAsync(client, HttpMethod.Post, DraftsUrl(projectId), new { through });

    /// <summary>Un proyecto en blanco con su empresa que factura y una hora sin cobrar de 60 minutos.</summary>
    private sealed record Ready(Guid Project, Guid Company, Guid Entry, Guid Story);

    private static async Task<Ready> ReadyBlankAsync(QepApiFactory factory, string date = "2026-12-20", bool chargesVat = true)
    {
        var members = await SeedMembersAsync(factory);
        var project = await InsertBlankProjectAsync(factory, members.Lead.MembershipId);
        var company = await SeedCompanyAsync(factory, Tenant, chargesVat);
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_billing_settings (project_id, tenant_id, version, billing_company_id, created_at, updated_at)
            VALUES ('{project}', '{TenantId}', 1, '{company}', now(), now())
            """);
        var story = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{story}', '{TenantId}', '{project}', 1, 'Reporte', 'ToDo', false, 0, now(), now())
            """);
        var entry = Guid.CreateVersion7();
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, version, created_at, updated_at)
            VALUES ('{entry}', '{TenantId}', '{project}', '{story}', '{members.Worker.MembershipId}', '{date}', 60, 'Manual', 1, now(), now())
            """);
        return new Ready(project, company, entry, story);
    }

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenWithClockAsync()
    {
        var clock = new MutableTenantClock(Now);
        return await OpenAsync(configureServices: clock.Replace());
    }

    [Fact]
    public async Task TwoDraftsAtOnceLeaveOne()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        using var first = CreateBillingClient(factory);
        using var second = CreateBillingClient(factory);

        var responses = await Task.WhenAll(CreateDraftAsync(first, ready.Project), CreateDraftAsync(second, ready.Project));

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Created, HttpStatusCode.Conflict], responses);
        var winner = await JsonOfAsync(responses.Single(response => response.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created);
        var loser = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("projects.charge.draft_open", (await ProblemOfAsync(loser)).Code);
        Assert.Equal(winner.GetProperty("id").GetGuid(), (await ProblemExtensionAsync(loser, "chargeId")).GetGuid());
        using var listed = await SendAsync(first, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/billing");
        Assert.Single((await JsonOfAsync(listed)).GetProperty("charges").EnumerateArray());
        using var reader = CreateBillingReader(factory);
        using var hours = await SendAsync(reader, HttpMethod.Get, $"{ProjectsUrl()}/{ready.Project}/time-entries");
        Assert.Equal("InDraft", (await JsonOfAsync(hours)).GetProperty("items")[0].GetProperty("state").GetString());
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task ADraftCanBeCreatedOnAPausedProject()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ReadyBlankAsync(factory);
        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET status = 'Paused', paused_at = now() WHERE id = '{ready.Project}'");
        using var client = CreateBillingClient(factory);

        using var response = await CreateDraftAsync(client, ready.Project);

        var body = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.EndsWith($"/projects/{ready.Project}/charges/{body.GetProperty("id").GetGuid()}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task CreatingADraftWithoutThePermissionOrFromAnotherCompanyIs403()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var ready = await ReadyBlankAsync(factory);
        using var manager = CreateManager(factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var withoutPermission = await CreateDraftAsync(manager, ready.Project);
        using var otherTenant = await CreateDraftAsync(stranger, ready.Project);

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
    }
}
