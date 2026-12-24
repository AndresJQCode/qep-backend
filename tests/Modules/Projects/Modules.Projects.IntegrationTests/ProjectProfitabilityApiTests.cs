using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using ProjectBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using ProjectRoleRate = Modules.Quotations.Domain.ProjectRoleRate;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Spec 2026-12-23 (tarjeta 673), paso 6: <c>GET …/profitability</c> contra Postgres. Los esperados son literales resueltos a mano. «Desarrollo» está
/// cotizado a 100.000 por hora y cuesta 60.000 desde enero y 70.000 desde marzo de 2026; cada ítem del plan vale 1.234.567.
/// </summary>
public sealed class ProjectProfitabilityApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static string Url(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/profitability";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    private static async Task<JsonElement> GetBoardAsync(QepApiFactory factory, Guid projectId)
    {
        using var manager = CreateManager(factory);
        using var response = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        return await JsonOfAsync(response);
    }

    private static Guid StoryOf(JsonElement board, string title) =>
        board.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("title").GetString() == title)
            .GetProperty("id").GetGuid();

    private static async Task LogAsync(
        QepApiFactory factory, Member member, Guid projectId, Guid storyId, string date, int minutes)
    {
        using var client = CreateWorkerClient(factory, member);
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories/{storyId}/time-entries", new { date, minutes, note = (string?)null });
        await JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static async Task DoneAsync(QepApiFactory factory, Member member, Guid projectId, Guid storyId)
    {
        var version = (await GetBoardAsync(factory, projectId)).GetProperty("version").GetInt64();
        using var client = CreateWorkerClient(factory, member);
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories/{storyId}/move", new { column = "Done" }, ifMatch: $"\"{version}\"");
        await JsonOfAsync(response);
    }

    private static async Task<Guid> AddStoryAsync(
        QepApiFactory factory, Member lead, Guid projectId, string title, Guid serviceType)
    {
        var version = (await GetBoardAsync(factory, projectId)).GetProperty("version").GetInt64();
        using var client = CreateManagerMemberClient(factory, lead);
        using var response = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories", new { title, serviceTypeId = serviceType },
            ifMatch: $"\"{version}\"");
        return (await JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    private static async Task PutCostsAsync(QepApiFactory factory)
    {
        using var biller = CreateBillingClient(factory);
        foreach (var (hourlyCost, from) in new[] { (60_000m, "2026-01-01"), (70_000m, "2026-03-01") })
        {
            using var response = await SendAsync(
                biller, HttpMethod.Put, $"{ProjectsUrl()}/roles/{DevelopmentRole}/cost", new { hourlyCost, effectiveFrom = from });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static async Task<JsonElement> ProfitabilityAsync(QepApiFactory factory, Guid projectId, string? evidenceFile = null)
    {
        using var biller = CreateBillingClient(factory);
        using var response = await SendAsync(biller, HttpMethod.Get, Url(projectId), evidenceFile: evidenceFile);
        return await JsonOfAsync(response);
    }

    private static decimal? Number(JsonElement element, string property) =>
        element.GetProperty(property).ValueKind == JsonValueKind.Null ? null : element.GetProperty(property).GetDecimal();

    private static JsonElement PhaseOf(JsonElement result, string? name) =>
        result.GetProperty("byPhase").EnumerateArray().Single(phase => phase.GetProperty("name").GetString() == name);

    private static JsonElement MemberOf(JsonElement result, Guid memberId) =>
        result.GetProperty("byMember").EnumerateArray().Single(row => row.GetProperty("memberId").GetGuid() == memberId);

    [Fact]
    public async Task AFixedProjectComparesItsChargesWithItsCost()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(
            factory, ProjectBillingMode.Fixed, currency: "COP",
            rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", 100_000m)]);
        var serviceType = await SeedServiceTypeAsync(factory, "Consultoría", "Consultoría a la medida", "SRV-CON");
        await PutRolesWithDollarRatesAsync(factory);
        var projectId = await ProjectBillingApiTests.CreateProjectAsync(factory, setup);
        var walter = setup.Members.Worker;
        var lina = setup.Members.Lead;
        await PutTeamAsync(factory, projectId, walter.MembershipId);
        await PutCostsAsync(factory);
        var extra = await AddStoryAsync(factory, lina, projectId, "Exportar a Excel", serviceType);
        var board = await GetBoardAsync(factory, projectId);
        var workshops = StoryOf(board, "Talleres con el cliente");
        var processMap = StoryOf(board, "Mapa de procesos");
        await LogAsync(factory, walter, projectId, workshops, "2026-02-10", 60);
        await LogAsync(factory, walter, projectId, processMap, "2026-03-10", 30);
        await LogAsync(factory, walter, projectId, extra, "2026-03-11", 60);
        await LogAsync(factory, lina, projectId, StoryOf(board, "App iOS y Android"), "2026-03-12", 15);
        await DoneAsync(factory, walter, projectId, workshops);
        await DoneAsync(factory, walter, projectId, processMap);
        using var biller = CreateBiller(factory, setup);
        var delivery = await ChargeAsync(biller, projectId, DiscoveryDeliveryMilestone);
        var closing = await ChargeAsync(biller, projectId, ClosingMilestone);
        using var voided = await VoidChargeAsync(
            biller, projectId, closing.GetProperty("id").GetGuid(), new { reason = "Se marcó antes de tiempo" },
            $"\"{closing.GetProperty("version").GetInt64()}\"");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);

        var result = await ProfitabilityAsync(factory, projectId, "projects_profitability.json");

        Assert.Equal("COP", result.GetProperty("currency").GetString());
        Assert.Equal(12_500_000m, Number(result, "agreed"));
        Assert.Equal(5_000_000m, Number(result, "revenue"));
        Assert.Equal(165_000m, Number(result, "cost"));
        Assert.Equal(4_835_000m, Number(result, "margin"));
        Assert.Equal(96.70m, Number(result, "marginPercent"));
        Assert.Equal(165, result.GetProperty("minutes").GetInt32());
        Assert.Equal(15, result.GetProperty("minutesWithoutCost").GetInt32());
        Assert.Equal(0, result.GetProperty("otherCurrencyRevenue").GetArrayLength());

        var discovery = PhaseOf(result, "Descubrimiento");
        Assert.Equal("Done", discovery.GetProperty("status").GetString());
        Assert.Equal(90, discovery.GetProperty("minutes").GetInt32());
        Assert.Equal(960, discovery.GetProperty("estimatedMinutes").GetInt32());
        Assert.Equal(2_469_134m, Number(discovery, "value"));
        Assert.Equal(95_000m, Number(discovery, "cost"));
        Assert.Equal(2_374_134m, Number(discovery, "margin"));
        var mobile = PhaseOf(result, "App móvil");
        Assert.Equal("InProgress", mobile.GetProperty("status").GetString());
        Assert.Equal(1_234_567m, Number(mobile, "value"));
        Assert.Equal(0m, Number(mobile, "cost"));
        Assert.Null(Number(mobile, "margin"));
        Assert.Equal(15, mobile.GetProperty("minutesWithoutCost").GetInt32());
        var loose = PhaseOf(result, null);
        Assert.Equal(JsonValueKind.Null, loose.GetProperty("epicId").ValueKind);
        Assert.Equal("NotStarted", loose.GetProperty("status").GetString());
        Assert.Equal(1_234_567m, Number(loose, "value"));
        Assert.Equal(480, loose.GetProperty("estimatedMinutes").GetInt32());

        var outOfScope = result.GetProperty("outOfScope");
        Assert.Equal(60, outOfScope.GetProperty("minutes").GetInt32());
        Assert.Equal(100_000m, Number(outOfScope, "value"));
        Assert.Equal(70_000m, Number(outOfScope, "cost"));

        var developer = MemberOf(result, walter.MembershipId);
        Assert.Equal(walter.Name, developer.GetProperty("name").GetString());
        Assert.Equal("Desarrollo", developer.GetProperty("roleName").GetString());
        Assert.Equal(150, developer.GetProperty("minutes").GetInt32());
        Assert.Equal(250_000m, Number(developer, "valueAtRate"));
        Assert.Equal(165_000m, Number(developer, "cost"));
        Assert.Equal(85_000m, Number(developer, "margin"));
        var leader = MemberOf(result, lina.MembershipId);
        Assert.Equal(JsonValueKind.Null, leader.GetProperty("roleName").ValueKind);
        Assert.Null(Number(leader, "valueAtRate"));
        Assert.Null(Number(leader, "margin"));
        Assert.Equal(15, leader.GetProperty("minutesWithoutCost").GetInt32());

        // Tarjeta 745. El cierre anulado no sale.
        var charge = Assert.Single(result.GetProperty("revenueCharges").EnumerateArray());
        Assert.Equal(delivery.GetProperty("id").GetGuid(), charge.GetProperty("chargeId").GetGuid());
        Assert.Equal(delivery.GetProperty("number").GetInt64(), charge.GetProperty("number").GetInt64());
        Assert.Equal("Milestone", charge.GetProperty("kind").GetString());
        Assert.Equal("Entrega de Descubrimiento", charge.GetProperty("concept").GetString());
        Assert.Equal(5_000_000m, Number(charge, "value"));
        Assert.Equal(96.15m, Number(discovery, "marginPercent"));
        Assert.Equal(0, discovery.GetProperty("minutesOverEstimate").GetInt32());
        Assert.Null(Number(mobile, "marginPercent"));
        Assert.Equal(JsonValueKind.Null, outOfScope.GetProperty("chargeStatus").ValueKind);
        var totals = result.GetProperty("byMemberTotals");
        Assert.Null(Number(totals, "valueAtRate"));
        Assert.Null(Number(totals, "margin"));
    }

    [Fact]
    public async Task ABlankProjectHasNothingAgreed()
    {
        var clock = new MutableTenantClock(Now);
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var serviceType = await SeedServiceTypeAsync(factory, "Consultoría", "Consultoría a la medida", "SRV-CON");
        await PutRolesWithDollarRatesAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await PutTeamAsync(factory, projectId, members.Worker.MembershipId);
        await PutCostsAsync(factory);
        var story = await AddStoryAsync(factory, members.Lead, projectId, "Corregir el reporte", serviceType);
        await LogAsync(factory, members.Worker, projectId, story, "2026-02-10", 60);

        var result = await ProfitabilityAsync(factory, projectId);

        Assert.Null(Number(result, "agreed"));
        Assert.Equal(0m, Number(result, "revenue"));
        Assert.Equal(60_000m, Number(result, "cost"));
        Assert.Equal(-60_000m, Number(result, "margin"));
        Assert.Null(Number(result, "marginPercent"));
        var loose = Assert.Single(result.GetProperty("byPhase").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, loose.GetProperty("name").ValueKind);
        Assert.Equal(120_000m, Number(loose, "value"));
        Assert.Equal(JsonValueKind.Null, loose.GetProperty("estimatedMinutes").ValueKind);
        Assert.Equal(0, result.GetProperty("outOfScope").GetProperty("minutes").GetInt32());
        Assert.Equal(0, result.GetProperty("revenueCharges").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, loose.GetProperty("minutesOverEstimate").ValueKind);
        var totals = result.GetProperty("byMemberTotals");
        Assert.Equal(120_000m, Number(totals, "valueAtRate"));
        Assert.Equal(60_000m, Number(totals, "margin"));
    }

    [Fact]
    public async Task ItIs403WithoutBillingManageAndForAnotherTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        using var manager = CreateManager(factory);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);
        using var biller = CreateBillingClient(factory);

        using var withoutBilling = await SendAsync(manager, HttpMethod.Get, Url(projectId), evidenceFile: "projects_profitability_forbidden.json");
        using var otherTenant = await SendAsync(outsider, HttpMethod.Get, Url(projectId));
        using var unknown = await SendAsync(biller, HttpMethod.Get, Url(Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.Forbidden, withoutBilling.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(otherTenant)).Code);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(unknown)).Code);
    }
}
