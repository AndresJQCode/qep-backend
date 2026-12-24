using System.Net;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using ProjectBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-23 (tarjeta 672), paso 5: el costo por hora de cada rol, por HTTP. La cifra trampa no aparece en ninguna otra ruta ni
/// en la auditoría.</summary>
public sealed class ProjectRoleCostsApiTests
{
    private const decimal TrapCost = 7_919_191m;
    private const string TrapText = "7919191";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string CostsUrl(string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/roles/costs";

    private static string CostUrl(Guid roleId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/roles/{roleId}/cost";

    private static async Task<HttpResponseMessage> PutCostAsync(HttpClient client, Guid roleId, decimal hourlyCost, string from) =>
        await SendAsync(
            client, HttpMethod.Put, CostUrl(roleId), new { hourlyCost, effectiveFrom = from }, "projects_role_cost_saved.json");

    private static async Task<List<string>> AuditRowsAsync(QepApiFactory factory, string action)
    {
        await using var connection = new NpgsqlConnection(
            factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT row_to_json(entry)::text FROM audit.entries entry WHERE action = @action", connection);
        command.Parameters.AddWithValue("action", action);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    [Fact]
    public async Task TheCostIsSavedListedAndAudited()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await PutRolesWithDollarRatesAsync(factory);
        using var biller = CreateBillingClient(factory);

        using var saved = await PutCostAsync(biller, DevelopmentRole, TrapCost, "2026-01-01");
        using var listed = await SendAsync(biller, HttpMethod.Get, CostsUrl(), evidenceFile: "projects_role_costs_listed.json");

        var row = await OpenedBoard.JsonOfAsync(saved);
        Assert.Equal(TrapCost, row.GetProperty("hourlyCost").GetDecimal());
        var rows = (await OpenedBoard.JsonOfAsync(listed)).EnumerateArray().ToList();
        Assert.Equal([DevelopmentRole, DesignRole, SupportRole], rows.Select(item => item.GetProperty("roleId").GetGuid()));
        Assert.Equal(TrapCost, rows[0].GetProperty("hourlyCost").GetDecimal());
        Assert.Equal("2026-01-01", rows[0].GetProperty("effectiveFrom").GetString());
        var history = Assert.Single(rows[0].GetProperty("history").EnumerateArray());
        Assert.Equal("COP", history.GetProperty("currency").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("hourlyCost").ValueKind);
        Assert.Equal(0, rows[1].GetProperty("history").GetArrayLength());
        var audit = Assert.Single(await AuditRowsAsync(factory, "projects.role_cost.set"));
        Assert.Contains(DevelopmentRole.ToString(), audit, StringComparison.Ordinal);
        Assert.Contains("hourlyCost", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(TrapText, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoOtherRouteShowsTheCost()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        await PutRolesWithDollarRatesAsync(factory);
        await PutTeamAsync(factory, projectId, setup.Members.Worker.MembershipId);
        using var everything = CreateClient(
            factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.BillingManage,
            ProjectsPermissions.Work);
        using var saved = await PutCostAsync(everything, DevelopmentRole, TrapCost, "2026-01-01");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var withoutBilling = CreateManager(factory);

        foreach (var url in new[]
        {
            $"{ProjectsUrl()}/roles", $"{ProjectsUrl()}/{projectId}/team", $"{ProjectsUrl()}/{projectId}/time-entries",
            $"{ProjectsUrl()}/{projectId}", $"{ProjectsUrl()}/{projectId}/billing",
        })
        {
            using var response = await SendAsync(everything, HttpMethod.Get, url);
            var body = await BodyAsync(response);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {body}");
            Assert.DoesNotContain(TrapText, body, StringComparison.Ordinal);
        }

        using var read = await SendAsync(withoutBilling, HttpMethod.Get, CostsUrl(), evidenceFile: "projects_role_costs_forbidden.json");
        using var write = await PutCostAsync(withoutBilling, DevelopmentRole, 1m, "2026-01-01");
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task TwoFirstSavesOfTheSameDateLeaveOneAndTheOtherIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await PutRolesWithDollarRatesAsync(factory);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        foreach (var (scope, cost) in new[] { (first, 100m), (second, 200m) })
        {
            scope.ServiceProvider.GetRequiredService<IProjectRoleCostRepository>().Add(ProjectRoleCost.Create(
                Guid.Parse(TenantId), DevelopmentRole, "COP", new DateOnly(2026, 1, 1), cost, DateTimeOffset.UtcNow));
        }

        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", conflict.Code);
        var postgres = Assert.IsType<PostgresException>(conflict.InnerException?.InnerException);
        Assert.Equal("PK_role_costs", postgres.ConstraintName);
        await using var reread = factory.Services.CreateAsyncScope();
        var stored = Assert.Single(await reread.ServiceProvider.GetRequiredService<IProjectRoleCostRepository>()
            .ListAsync(Guid.Parse(TenantId), Ct));
        Assert.Equal(100m, stored.HourlyCost);
    }
}
