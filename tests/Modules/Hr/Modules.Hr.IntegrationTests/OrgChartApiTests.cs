using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Modules.Hr.Infrastructure.Persistence;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// Tarjeta 963: <c>GET /hr/org-chart</c>. Cada prueba arma sus cargos y empleados en su propio tenant.
/// </summary>
public sealed class OrgChartApiTests : IClassFixture<HrApiFixture>
{
    private const string ProbeHeader = "X-Query-Probe";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public OrgChartApiTests(HrApiFixture fixture) => _fixture = fixture;

    private static async Task<JsonElement> ChartAsync(HrTenant tenant, HttpClient? client = null)
    {
        var response = await (client ?? tenant.Hr).GetAsync($"{tenant.Url}/org-chart", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static Guid IdOf(JsonElement element) => element.GetProperty("id").GetGuid();

    private static Guid EmployeeIdOf(JsonElement detail) => detail.GetProperty("employee").GetProperty("id").GetGuid();

    private static JsonElement PositionOf(JsonElement chart, Guid positionId) =>
        chart.GetProperty("positions").EnumerateArray().Single(position => IdOf(position) == positionId);

    private static Guid[] HoldersOf(JsonElement position) =>
        position.GetProperty("holders").EnumerateArray().Select(holder => holder.GetProperty("employeeId").GetGuid()).ToArray();

    private static async Task<Guid> PositionAsync(HrTenant tenant, string name, Guid? reportsToId = null) =>
        IdOf(await CreatedAsync(tenant.Hr, $"{tenant.Url}/positions", new { name, reportsToId }));

    private static async Task ArchiveAsync(HrTenant tenant, Guid positionId)
    {
        var response = await tenant.Hr.PostAsync($"{tenant.Url}/positions/{positionId}/archive", null, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    private static Task<JsonElement> HireAsAsync(
        HrTenant tenant, SeededSetup setup, string documentNumber, string firstName, string lastName, Guid? positionId = null) =>
        HireAsync(
            tenant,
            HireBody(setup, documentNumber: documentNumber, firstName: firstName, lastName: lastName, positionId: positionId));

    [Fact]
    public async Task TheOrgChartAnswersPositionsBossesAndHolders()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var coordinator = IdOf(await CreatedAsync(
            tenant.Hr, $"{tenant.Url}/positions", new { name = "Coordinador", examFrequencyMonths = 12 }));
        var update = await PutAsync(
            tenant.Hr, $"{tenant.Url}/positions/{setup.PositionId}", new { name = "Analista", reportsToId = coordinator }, "\"1\"");
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var employee = EmployeeIdOf(await HireAsAsync(tenant, setup, "1001", "Luz", "Mora"));

        var chart = await ChartAsync(tenant);

        using var expected = JsonDocument.Parse(
            $$"""
            {
              "canReadContract": true,
              "positions": [
                {
                  "id": "{{setup.PositionId}}",
                  "name": "Analista",
                  "reportsToId": "{{coordinator}}",
                  "examFrequencyMonths": null,
                  "archived": false,
                  "version": 2,
                  "holders": [ { "employeeId": "{{employee}}", "name": "Luz Mora", "site": "Principal" } ]
                },
                {
                  "id": "{{coordinator}}",
                  "name": "Coordinador",
                  "reportsToId": null,
                  "examFrequencyMonths": 12,
                  "archived": false,
                  "version": 1,
                  "holders": []
                }
              ]
            }
            """);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, chart), chart.GetRawText());
    }

    [Fact]
    public async Task TheHolderIsInTheSamePositionAsTheEmployeeList()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var coordinator = await PositionAsync(tenant, "Coordinador");
        var site = IdOf(await CreatedAsync(
            tenant.Hr, $"{tenant.Url}/sites",
            new { companyId = setup.Company.Id, name = "Sede Norte", address = (string?)null, cityId = (Guid?)null, compensationFund = (string?)null }));
        var workplace = IdOf(await CreatedAsync(
            tenant.Hr, $"{tenant.Url}/workplaces",
            new { name = "Planta", siteId = site, ciiuCode = "4711", riskClass = "III", highRiskPension = false }));
        var detail = await HireAsAsync(tenant, setup, "1001", "Luz", "Mora");
        var assigned = await tenant.Hr.PostAsJsonAsync(
            $"{EmployeeUrl(tenant, detail)}/contracts/{IdOf(detail.GetProperty("contract"))}/assignments",
            new { effectiveDate = "2026-06-01", positionId = coordinator, areaId = setup.AreaId, workplaceId = workplace },
            Ct);
        Assert.True(assigned.IsSuccessStatusCode, await BodyAsync(assigned));

        var chart = await ChartAsync(tenant);
        var list = await JsonOfAsync(await tenant.Hr.GetAsync($"{tenant.Url}/employees", Ct));

        var listed = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal("Coordinador", listed.GetProperty("position").GetString());
        Assert.Equal("Sede Norte", listed.GetProperty("site").GetString());
        var held = PositionOf(chart, coordinator);
        Assert.Equal([EmployeeIdOf(detail)], HoldersOf(held));
        Assert.Equal("Sede Norte", held.GetProperty("holders")[0].GetProperty("site").GetString());
        Assert.Empty(HoldersOf(PositionOf(chart, setup.PositionId)));
    }

    [Fact]
    public async Task OnlyActiveEmployeesAreHolders()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var active = await HireAsAsync(tenant, setup, "1001", "Ana", "Activa");
        var retired = await HireAsAsync(tenant, setup, "1002", "Rita", "Retirada");
        var deactivated = await HireAsAsync(tenant, setup, "1003", "Dora", "Desactivada");
        var terminate = await tenant.Hr.PostAsJsonAsync(
            $"{EmployeeUrl(tenant, retired)}/contracts/{IdOf(retired.GetProperty("contract"))}/terminate",
            new { reason = "Resignation", date = "2026-11-30", notes = (string?)null }, Ct);
        Assert.True(terminate.IsSuccessStatusCode, await BodyAsync(terminate));
        var deactivate = await tenant.Hr.PostAsJsonAsync(
            $"{EmployeeUrl(tenant, deactivated)}/deactivate", new { date = "2026-11-30" }, Ct);
        Assert.True(deactivate.IsSuccessStatusCode, await BodyAsync(deactivate));

        var chart = await ChartAsync(tenant);

        Assert.Equal([EmployeeIdOf(active)], HoldersOf(PositionOf(chart, setup.PositionId)));
    }

    [Fact]
    public async Task WithoutContractReadNoHolderNameTravels()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsAsync(tenant, setup, "1001", "Xiomara", "Quintero");
        using var reader = tenant.Client(HrPermissions.EmployeeRead);

        var response = await reader.GetAsync($"{tenant.Url}/org-chart", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.DoesNotContain("Xiomara", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Quintero", body, StringComparison.Ordinal);
        var chart = await JsonOfAsync(response);
        Assert.False(chart.GetProperty("canReadContract").GetBoolean());
        Assert.Equal(JsonValueKind.Null, PositionOf(chart, setup.PositionId).GetProperty("holders").ValueKind);
    }

    [Fact]
    public async Task AnArchivedPositionStillHeldIsShownWithoutContractReadToo()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsAsync(tenant, setup, "1001", "Luz", "Mora");
        var empty = await PositionAsync(tenant, "Coordinador");
        await ArchiveAsync(tenant, setup.PositionId);
        await ArchiveAsync(tenant, empty);
        using var reader = tenant.Client(HrPermissions.EmployeeRead);

        var chart = await ChartAsync(tenant, reader);

        var shown = Assert.Single(chart.GetProperty("positions").EnumerateArray());
        Assert.Equal(setup.PositionId, IdOf(shown));
        Assert.True(shown.GetProperty("archived").GetBoolean());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("holders").ValueKind);
    }

    [Fact]
    public async Task TheOrgChartRunsTheSameQueriesForAnySize()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        await HireAsAsync(tenant, setup, "1001", "Ana", "Uno");
        var counter = new HrQueryCounter();
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var factory = new QepApiFactory(
            connectionString,
            services => services.ConfigureDbContext<HrDbContext>((provider, options) =>
            {
                counter.HttpContextAccessor ??= provider.GetRequiredService<IHttpContextAccessor>();
                options.AddInterceptors(counter);
            }));
        using var client = CreateClient(factory, SubjectId, tenant.IdText, AllPermissions);

        var small = await CountQueriesAsync(client, tenant, counter, "small", positions: 1);

        var boss = setup.PositionId;
        for (var index = 2; index <= 6; index++)
        {
            boss = await PositionAsync(tenant, $"Cargo {index}", boss);
            if (index <= 4)
            {
                await HireAsAsync(tenant, setup, $"100{index}", "Persona", $"{index}", boss);
            }
        }

        var large = await CountQueriesAsync(client, tenant, counter, "large", positions: 6);

        Assert.True(small > 0, "The read ran no query through HrDbContext.");
        Assert.Equal(small, large);
    }

    private static async Task<int> CountQueriesAsync(
        HttpClient client, HrTenant tenant, HrQueryCounter counter, string probe, int positions)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{tenant.Url}/org-chart");
        request.Headers.Add(ProbeHeader, probe);
        var response = await client.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var chart = await JsonOfAsync(response);
        Assert.Equal(positions, chart.GetProperty("positions").GetArrayLength());
        return counter.CountOf(probe);
    }

    [Fact]
    public async Task ReadingNeedsEmployeeReadAndTheOwnTenant()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var other = await NewTenantAsync(_fixture);
        using var withoutRead = tenant.Client(HrPermissions.SettingsManage);

        var missingPermission = await withoutRead.GetAsync($"{tenant.Url}/org-chart", Ct);
        var otherTenant = await other.Hr.GetAsync($"{tenant.Url}/org-chart", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, missingPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantNeverShowsUp()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var setup = await SeedSetupAsync(tenant);
        var employee = EmployeeIdOf(await HireAsAsync(tenant, setup, "1001", "Luz", "Mora"));
        using var other = await NewTenantAsync(_fixture);
        var otherSetup = await SeedSetupAsync(other);
        var otherEmployee = EmployeeIdOf(await HireAsAsync(other, otherSetup, "1001", "Ana", "Ruiz"));

        var chart = await ChartAsync(tenant);
        var otherChart = await ChartAsync(other);

        var shown = Assert.Single(chart.GetProperty("positions").EnumerateArray());
        Assert.Equal(setup.PositionId, IdOf(shown));
        Assert.Equal([employee], HoldersOf(shown));
        var otherShown = Assert.Single(otherChart.GetProperty("positions").EnumerateArray());
        Assert.Equal(otherSetup.PositionId, IdOf(otherShown));
        Assert.Equal([otherEmployee], HoldersOf(otherShown));
    }

    // Cuenta los comandos de HrDbContext de las peticiones marcadas con el header.
    private sealed class HrQueryCounter : DbCommandInterceptor
    {
        private readonly ConcurrentDictionary<string, int> _byProbe = new(StringComparer.Ordinal);

        public IHttpContextAccessor? HttpContextAccessor { get; set; }

        public int CountOf(string probe) => _byProbe.GetValueOrDefault(probe);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record();
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Record();
            return ValueTask.FromResult(result);
        }

        private void Record()
        {
            var probe = HttpContextAccessor?.HttpContext?.Request.Headers[ProbeHeader].ToString();
            if (!string.IsNullOrEmpty(probe))
            {
                _byProbe.AddOrUpdate(probe, 1, (_, count) => count + 1);
            }
        }
    }
}
