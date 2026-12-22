using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 633), pasos 8 y 9: marcar y anular cobros por HTTP contra Postgres, sobre un proyecto creado con
/// <c>POST /from-quotation</c>. Los esperados son los literales de la siembra de <see cref="ApproveWithBillingAsync"/> (Anticipo 4000000,
/// Entrega de Descubrimiento 5000000, Cierre 1000000, App móvil 2000000, Soporte 500000, acordado 12500000), no lo que calcula el código.</summary>
public sealed class ProjectChargesApiTests
{
    private static string MilestoneChargeUrl(Guid projectId, Guid milestoneId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/milestones/{milestoneId}/charge";

    private static string SupportChargeUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/support/charge";

    /// <summary>Quien marca: «Lina Líder» con <b>sólo</b> <c>projects.billing.manage</c>. Su <c>UserId</c> es el sujeto, para que el cobro lleve su
    /// nombre en <c>createdByName</c>; el permiso no depende de <c>projects.read</c> ni de <c>projects.manage</c>.</summary>
    private static HttpClient CreateBiller(QepApiFactory factory, Setup setup) =>
        CreateClient(factory, setup.Members.Lead.UserId.ToString(), TenantId, ProjectsPermissions.BillingManage);

    private static async Task<JsonElement> MarkAsync(
        HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.Created, string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, url, evidenceFile: evidenceFile);
        return await JsonOfAsync(response, expected);
    }

    private static async Task<JsonElement> GetBillingAsync(HttpClient client, Guid projectId, string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Get, BillingUrl(projectId), evidenceFile: evidenceFile);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<long> BoardVersionAsync(QepApiFactory factory, Guid projectId)
    {
        using var manager = CreateManager(factory);
        using var response = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        return (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("version").GetInt64();
    }

    [Fact]
    public async Task MarkingAMilestoneReturnsItsCharge()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var versionBefore = await BoardVersionAsync(factory, projectId);

        using var response = await SendAsync(
            biller, HttpMethod.Post, MilestoneChargeUrl(projectId, AdvanceMilestone), evidenceFile: "projects_charge_milestone_created.json");

        var charge = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/tenants/{TenantId}/projects/{projectId}/billing", response.Headers.Location?.OriginalString);
        Assert.Equal(1, charge.GetProperty("number").GetInt64());
        Assert.Equal("Milestone", charge.GetProperty("kind").GetString());
        Assert.Equal("Confirmed", charge.GetProperty("status").GetString());
        Assert.Equal("Anticipo", charge.GetProperty("concept").GetString());
        Assert.Equal(4000000m, charge.GetProperty("base").GetDecimal());
        Assert.Equal(3000000m, charge.GetProperty("taxableBase").GetDecimal());
        Assert.Equal(1000000m, charge.GetProperty("exemptBase").GetDecimal());
        Assert.Equal(570000m, charge.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(4570000m, charge.GetProperty("total").GetDecimal());
        Assert.Equal(AdvanceMilestone, charge.GetProperty("milestoneId").GetGuid());
        // Cada null es «no aplica todavía», y la propiedad viaja: la pantalla no cambia de forma después.
        foreach (var name in new[] { "periodFrom", "periodTo", "invoice", "payment", "voidReason", "voidedAt" })
        {
            Assert.True(charge.TryGetProperty(name, out var value), $"{name} is missing");
            Assert.Equal(JsonValueKind.Null, value.ValueKind);
        }

        Assert.Equal("Lina Líder", charge.GetProperty("createdByName").GetString());
        Assert.Equal(["Void"], charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Equal(1, charge.GetProperty("version").GetInt64());
        Assert.NotEqual(default, charge.GetProperty("createdAt").GetDateTimeOffset());
        var chargeId = charge.GetProperty("id").GetGuid();
        // La auditoría atómica y el tablero intacto.
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.charge.created", chargeId.ToString()));
        Assert.Equal(versionBefore, await BoardVersionAsync(factory, projectId));
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal(chargeId, billing.GetProperty("milestones")[0].GetProperty("chargeId").GetGuid());
    }

    [Fact]
    public async Task TwoClicksAtOnceLeaveOneCharge()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var url = MilestoneChargeUrl(projectId, AdvanceMilestone);

        var responses = await Task.WhenAll(SendAsync(biller, HttpMethod.Post, url), SendAsync(biller, HttpMethod.Post, url));
        using var one = responses[0];
        using var two = responses[1];

        // La que pierde recibe el 409 del contrato, no el 412 de un choque de números: el candado va antes de leer el cobro.
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(response => response.StatusCode).Order());
        var conflict = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("projects.charge.milestone_already_charged", (await ProblemOfAsync(conflict)).Code);
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal(1, billing.GetProperty("charges").GetArrayLength());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, "projects.charge.created"));
        // Un tercer intento deja la evidencia del 409.
        using var third = await SendAsync(
            biller, HttpMethod.Post, url, evidenceFile: "projects_charge_milestone_already_charged.json");
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.Equal("projects.charge.milestone_already_charged", (await ProblemOfAsync(third)).Code);
    }

    [Fact]
    public async Task DeliveryAndClosingMilestonesAreMarkedByHand()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed, ProjectMilestoneTrigger.Closing);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var billingBefore = await GetBillingAsync(biller, projectId);
        Assert.Equal(
            ["Approval", "PhaseDelivery", "Closing", "PhaseDelivery"],
            billingBefore.GetProperty("milestones").EnumerateArray().Select(milestone => milestone.GetProperty("trigger").GetString()));

        var delivery = await MarkAsync(biller, MilestoneChargeUrl(projectId, DiscoveryDeliveryMilestone));
        var closing = await MarkAsync(
            biller, MilestoneChargeUrl(projectId, ClosingMilestone), evidenceFile: "projects_charge_closing_milestone_created.json");

        Assert.Equal("Entrega de Descubrimiento", delivery.GetProperty("concept").GetString());
        Assert.Equal(5000000m, delivery.GetProperty("base").GetDecimal());
        Assert.Equal("Cierre", closing.GetProperty("concept").GetString());
        Assert.Equal(1000000m, closing.GetProperty("base").GetDecimal());
        Assert.Equal(1000000m, closing.GetProperty("total").GetDecimal());
        Assert.Equal(2, closing.GetProperty("number").GetInt64());
    }

    [Fact]
    public async Task MarkingTheSupportReturnsItsCharge()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);

        var charge = await MarkAsync(biller, SupportChargeUrl(projectId), evidenceFile: "projects_charge_support_created.json");
        using var again = await SendAsync(biller, HttpMethod.Post, SupportChargeUrl(projectId));

        Assert.Equal("Support", charge.GetProperty("kind").GetString());
        Assert.Equal("Soporte", charge.GetProperty("concept").GetString());
        Assert.Equal(JsonValueKind.Null, charge.GetProperty("milestoneId").ValueKind);
        Assert.Equal(500000m, charge.GetProperty("base").GetDecimal());
        Assert.Equal(95000m, charge.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(595000m, charge.GetProperty("total").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("projects.charge.milestone_already_charged", (await ProblemOfAsync(again)).Code);
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal(charge.GetProperty("id").GetGuid(), billing.GetProperty("support").GetProperty("chargeId").GetGuid());
    }

    [Fact]
    public async Task AnUnknownMilestoneIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Executed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);

        using var unknown = await SendAsync(
            biller, HttpMethod.Post, MilestoneChargeUrl(projectId, Guid.CreateVersion7()), evidenceFile: "projects_charge_milestone_not_found.json");
        // Una cotización «Por lo ejecutado» no tiene soporte: marcarlo es el mismo 404 (D-8).
        using var support = await SendAsync(biller, HttpMethod.Post, SupportChargeUrl(projectId));
        using var unknownProject = await SendAsync(
            biller, HttpMethod.Post, MilestoneChargeUrl(Guid.CreateVersion7(), AdvanceMilestone));

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("projects.milestone.not_found", (await ProblemOfAsync(unknown)).Code);
        Assert.Equal(HttpStatusCode.NotFound, support.StatusCode);
        Assert.Equal("projects.milestone.not_found", (await ProblemOfAsync(support)).Code);
        Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(unknownProject)).Code);
    }

    [Fact]
    public async Task WithoutBillingManageTheChargeRoutesAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var projectId = Guid.CreateVersion7();
        // Con todo lo demás de Proyectos, pero sin el permiso del dinero: frena la política de cada ruta.
        using var client = CreateClient(
            factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);

        foreach (var url in new[] { MilestoneChargeUrl(projectId, AdvanceMilestone), SupportChargeUrl(projectId) })
        {
            using var response = await SendAsync(client, HttpMethod.Post, url);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task AnotherTenantInTheRouteIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        // Quien opera en el otro tenant, con el permiso, y apunta a la ruta de éste: 403, nunca 404.
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);
        var projectId = Guid.CreateVersion7();

        using var milestone = await SendAsync(
            outsider, HttpMethod.Post, MilestoneChargeUrl(projectId, AdvanceMilestone), evidenceFile: "projects_charge_other_tenant_forbidden.json");
        using var support = await SendAsync(outsider, HttpMethod.Post, SupportChargeUrl(projectId));

        Assert.Equal(HttpStatusCode.Forbidden, milestone.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(milestone)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, support.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(support)).Code);
    }
}
