using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure.Persistence;
using Modules.Quotations.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 633), pasos 8 y 9: marcar y anular cobros por HTTP contra Postgres, sobre un proyecto creado con
/// <c>POST /from-quotation</c>. Los esperados son los literales de la siembra de <see cref="ApproveWithBillingAsync"/> (Anticipo 4000000,
/// Entrega de Descubrimiento 5000000, Cierre 1000000, App móvil 2000000, Soporte 500000, acordado 12500000), no lo que calcula el código.</summary>
public sealed class ProjectChargesApiTests
{
    internal static string MilestoneChargeUrl(Guid projectId, Guid milestoneId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/milestones/{milestoneId}/charge";

    private static string SupportChargeUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/support/charge";

    private static string VoidMilestoneUrl(Guid projectId, Guid milestoneId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/milestones/{milestoneId}/void";

    private static string VoidChargeUrl(Guid projectId, Guid chargeId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/charges/{chargeId}/void";

    internal static readonly object Reason = new { reason = "Se marcó por error" };

    internal static Task<HttpResponseMessage> VoidChargeAsync(
        HttpClient client, Guid projectId, Guid chargeId, object? body, string? ifMatch, string? evidenceFile = null) =>
        SendAsync(client, HttpMethod.Post, VoidChargeUrl(projectId, chargeId), body, evidenceFile, ifMatch);

    internal static async Task<JsonElement> ChargeAsync(HttpClient client, Guid projectId, Guid milestoneId) =>
        await MarkAsync(client, MilestoneChargeUrl(projectId, milestoneId));

    /// <summary>Quien marca: «Lina Líder» con <b>sólo</b> <c>projects.billing.manage</c>. Su <c>UserId</c> es el sujeto, para que el cobro lleve su
    /// nombre en <c>createdByName</c>; el permiso no depende de <c>projects.read</c> ni de <c>projects.manage</c>.</summary>
    internal static HttpClient CreateBiller(QepApiFactory factory, Setup setup) =>
        CreateClient(factory, setup.Members.Lead.UserId.ToString(), TenantId, ProjectsPermissions.BillingManage);

    private static async Task<JsonElement> MarkAsync(
        HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.Created, string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, url, evidenceFile: evidenceFile);
        return await JsonOfAsync(response, expected);
    }

    internal static async Task<JsonElement> GetBillingAsync(HttpClient client, Guid projectId, string? evidenceFile = null)
    {
        using var response = await SendAsync(client, HttpMethod.Get, BillingUrl(projectId), evidenceFile: evidenceFile);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    internal static async Task<long> BoardVersionAsync(QepApiFactory factory, Guid projectId)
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
        Assert.Equal(["Void", "Invoice"], charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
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
    public async Task ChargingAndVoidingCreateNoOrder()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);

        var first = await MarkAsync(biller, MilestoneChargeUrl(projectId, AdvanceMilestone));
        using var voided = await SendAsync(
            biller, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/charges/{first.GetProperty("id").GetGuid()}/void",
            new { reason = "Se marcó por error" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        await MarkAsync(biller, MilestoneChargeUrl(projectId, AdvanceMilestone));
        await MarkAsync(biller, SupportChargeUrl(projectId));

        // Un cobro nunca crea un pedido: la empresa sigue sin ninguna fila en quotations.orders.
        await using var scope = factory.Services.CreateAsyncScope();
        var tenant = Guid.Parse(TenantId);
        var orders = await scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().Database
            .SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM quotations.orders WHERE tenant_id = {tenant}")
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0L, Assert.Single(orders));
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

        foreach (var url in new[]
                 {
                     MilestoneChargeUrl(projectId, AdvanceMilestone), SupportChargeUrl(projectId),
                     VoidMilestoneUrl(projectId, AdvanceMilestone), VoidChargeUrl(projectId, Guid.CreateVersion7()),
                 })
        {
            using var response = await SendAsync(client, HttpMethod.Post, url, url.EndsWith("/void", StringComparison.Ordinal) ? Reason : null, ifMatch: "\"1\"");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task AnotherTenantInTheRouteIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        await SeedTenantAsync(factory, OtherTenantId);
        // Quien opera en el otro tenant, con el permiso, y apunta a la ruta de éste, con un proyecto y un cobro reales: 403, nunca 404.
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        var responses = await SendFourChargeRequestsAsync(outsider, projectId, chargeId, TenantId, "projects_charge_other_tenant_forbidden.json");

        await AssertAllAsync(responses, HttpStatusCode.Forbidden, "authorization.denied");

        await AssertChargeUntouchedAsync(biller, projectId);
    }

    [Fact]
    public async Task AProjectOfAnotherTenantIs404InTheOwnRoute()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        // Por su propia ruta, el proyecto ajeno es lo mismo que un id que no existe (D-13 del spec 631): no confirma que existe en otra empresa.
        var responses = await SendFourChargeRequestsAsync(outsider, projectId, chargeId, OtherTenantId, evidenceFile: null);

        await AssertAllAsync(responses, HttpStatusCode.NotFound, "projects.project.not_found");

        await AssertChargeUntouchedAsync(biller, projectId);
    }

    /// <summary>Las respuestas de <see cref="SendFourChargeRequestsAsync"/>, en su orden: nombre de la ruta para el mensaje.</summary>
    private static readonly string[] FourChargeRouteNames = ["MarkMilestone", "MarkSupport", "VoidMilestone", "VoidCharge"];

    /// <summary>Todas las respuestas llevan el mismo status y código de error; si una falla, el mensaje nombra la ruta.</summary>
    private static async Task AssertAllAsync(HttpResponseMessage[] responses, HttpStatusCode status, string code)
    {
        for (var index = 0; index < responses.Length; index++)
        {
            using var response = responses[index];
            var route = FourChargeRouteNames[index];
            Assert.True(response.StatusCode == status, $"{route}: expected {(int)status}, got {(int)response.StatusCode}");
            var actual = (await ProblemOfAsync(response)).Code;
            Assert.True(actual == code, $"{route}: expected code {code}, got {actual}");
        }
    }

    /// <summary>Marcar un hito, marcar el soporte, anular un hito y anular un cobro: las cuatro rutas de cobros, sobre la ruta del tenant dado.</summary>
    private static async Task<HttpResponseMessage[]> SendFourChargeRequestsAsync(
        HttpClient client, Guid projectId, Guid chargeId, string routeTenantId, string? evidenceFile) =>
    [
        await SendAsync(
            client, HttpMethod.Post, MilestoneChargeUrl(projectId, DiscoveryDeliveryMilestone, routeTenantId), evidenceFile: evidenceFile),
        await SendAsync(client, HttpMethod.Post, SupportChargeUrl(projectId, routeTenantId)),
        await SendAsync(client, HttpMethod.Post, VoidMilestoneUrl(projectId, ClosingMilestone, routeTenantId), Reason),
        await SendAsync(
            client, HttpMethod.Post, VoidChargeUrl(projectId, chargeId, routeTenantId), Reason, evidenceFile: null, ifMatch: "\"1\""),
    ];

    /// <summary>Lo que ningún intento ajeno puede mover: el dueño sigue con un solo cobro, el real, confirmado y en la versión 1.</summary>
    private static async Task AssertChargeUntouchedAsync(HttpClient owner, Guid projectId)
    {
        var billing = await GetBillingAsync(owner, projectId);
        var charge = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal("Confirmed", charge.GetProperty("status").GetString());
        Assert.Equal(1, charge.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task VoidingAChargeKeepsItInTheHistory()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();

        using var response = await VoidChargeAsync(
            biller, projectId, chargeId, new { reason = "Cobro duplicado" }, "\"1\"", "projects_charge_voided.json");

        var voided = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(chargeId, voided.GetProperty("id").GetGuid());
        Assert.Equal("Voided", voided.GetProperty("status").GetString());
        Assert.Equal("Cobro duplicado", voided.GetProperty("voidReason").GetString());
        Assert.NotEqual(JsonValueKind.Null, voided.GetProperty("voidedAt").ValueKind);
        Assert.Equal(2, voided.GetProperty("version").GetInt64());
        Assert.Equal(["Charge"], voided.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.charge.voided", chargeId.ToString()));
        // Lo anulado queda en el historial, con su motivo, y no cuenta ni como cobrado ni vuelve a «por cobrar».
        var billing = await GetBillingAsync(biller, projectId, "projects_billing_with_voided_charge.json");
        Assert.Equal(0m, billing.GetProperty("totals").GetProperty("charged").GetDecimal());
        Assert.Equal(0m, billing.GetProperty("totals").GetProperty("paid").GetDecimal());
        Assert.Equal(8500000m, billing.GetProperty("totals").GetProperty("pending").GetDecimal());
        Assert.Equal(12500000m, billing.GetProperty("totals").GetProperty("agreed").GetDecimal());
        var listed = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal("Cobro duplicado", listed.GetProperty("voidReason").GetString());
        Assert.Equal(chargeId, billing.GetProperty("milestones")[0].GetProperty("chargeId").GetGuid());
        Assert.Equal(
            ["ChargeMilestone", "VoidMilestone", "ChargeSupport", "EditBillingSettings"],
            billing.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
    }

    [Fact]
    public async Task AVoidedMilestoneIsMarkedAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);

        using var response = await SendAsync(
            biller, HttpMethod.Post, VoidMilestoneUrl(projectId, DiscoveryDeliveryMilestone), new { reason = "Aún no se acuerda" },
            "projects_milestone_voided.json");

        var voided = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("Voided", voided.GetProperty("status").GetString());
        Assert.Equal("Milestone", voided.GetProperty("kind").GetString());
        Assert.Equal("Entrega de Descubrimiento", voided.GetProperty("concept").GetString());
        Assert.Equal(5000000m, voided.GetProperty("base").GetDecimal());
        Assert.Equal("Aún no se acuerda", voided.GetProperty("voidReason").GetString());
        Assert.Equal(1, voided.GetProperty("number").GetInt64());
        Assert.Equal(
            1, await CountAuditEntriesAsync(factory, "projects.milestone.voided", DiscoveryDeliveryMilestone.ToString()));
        var afterVoid = await GetBillingAsync(biller, projectId);
        Assert.Equal(7500000m, afterVoid.GetProperty("totals").GetProperty("pending").GetDecimal());
        Assert.Equal(0m, afterVoid.GetProperty("totals").GetProperty("charged").GetDecimal());

        var again = await MarkAsync(biller, MilestoneChargeUrl(projectId, DiscoveryDeliveryMilestone));

        Assert.Equal(2, again.GetProperty("number").GetInt64());
        Assert.Equal("Confirmed", again.GetProperty("status").GetString());
        var billing = await GetBillingAsync(biller, projectId, "projects_billing_after_marking_again.json");
        Assert.Equal(5000000m, billing.GetProperty("totals").GetProperty("charged").GetDecimal());
        Assert.Equal(7500000m, billing.GetProperty("totals").GetProperty("pending").GetDecimal());
        Assert.Equal([2L, 1L], billing.GetProperty("charges").EnumerateArray().Select(charge => charge.GetProperty("number").GetInt64()));
        Assert.Equal(again.GetProperty("id").GetGuid(), billing.GetProperty("milestones")[1].GetProperty("chargeId").GetGuid());
        Assert.Equal(
            "Aún no se acuerda",
            billing.GetProperty("charges")[1].GetProperty("voidReason").GetString());
    }

    [Fact]
    public async Task AnEmptyReasonIs422InReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();

        using var milestone = await SendAsync(
            biller, HttpMethod.Post, VoidMilestoneUrl(projectId, DiscoveryDeliveryMilestone), new { reason = "" },
            "projects_charge_void_reason_required.json");
        using var charge = await VoidChargeAsync(biller, projectId, chargeId, new { reason = "   " }, "\"1\"");
        using var tooLong = await VoidChargeAsync(biller, projectId, chargeId, new { reason = new string('a', 501) }, "\"1\"");

        foreach (var response in new[] { milestone, charge, tooLong })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.True(errors.ContainsKey("reason"), "errors.reason is missing");
        }

        // Nada cambió: el cobro sigue Confirmed y el hito no se anuló.
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal(1, billing.GetProperty("charges").GetArrayLength());
        Assert.Equal("Confirmed", billing.GetProperty("charges")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task AStaleVersionIs412AndAMissingOneIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();

        using var stale = await VoidChargeAsync(biller, projectId, chargeId, Reason, "\"2\"", "projects_charge_void_stale_version.json");
        using var missing = await VoidChargeAsync(biller, projectId, chargeId, Reason, null, "projects_charge_void_missing_if_match.json");

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal("precondition.if_match_required", (await ProblemOfAsync(missing)).Code);
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal("Confirmed", billing.GetProperty("charges")[0].GetProperty("status").GetString());
        Assert.Equal(1, billing.GetProperty("charges")[0].GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task TwoVoidsAtOnceLeaveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        var ct = TestContext.Current.CancellationToken;
        var connectionString = database.GetConnectionString();

        // Se retiene la fila del cobro: las lecturas de las dos anulaciones no se bloquean (las dos ven la versión 1), pero sus UPDATE esperan.
        // Sin esto, la segunda ya leería la versión 2 y el 412 saldría de la comparación del If-Match, sin ejercitar el token de concurrencia.
        await using var gate = new NpgsqlConnection(connectionString);
        await gate.OpenAsync(ct);
        await using var hold = await gate.BeginTransactionAsync(ct);
        await using (var lockRow = new NpgsqlCommand("SELECT id FROM projects.project_charges WHERE id = @id FOR UPDATE", gate, hold))
        {
            lockRow.Parameters.AddWithValue("id", chargeId);
            await lockRow.ExecuteScalarAsync(ct);
        }

        var first = VoidChargeAsync(biller, projectId, chargeId, new { reason = "Primer motivo" }, "\"1\"");
        var second = VoidChargeAsync(biller, projectId, chargeId, new { reason = "Segundo motivo" }, "\"1\"");
        await WaitForBlockedChargeUpdatesAsync(connectionString, expected: 2, first, second);
        await hold.RollbackAsync(ct);
        var responses = await Task.WhenAll(first, second);
        using var one = responses[0];
        using var two = responses[1];

        // La que pierde es siempre 412: la versión se compara antes de la regla del agregado, así que no puede salir already_voided.
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], responses.Select(response => response.StatusCode).Order());
        var winnerIndex = responses[0].StatusCode == HttpStatusCode.OK ? 0 : 1;
        var winner = responses[winnerIndex];
        var loser = responses[1 - winnerIndex];
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(loser)).Code);
        // El motivo que quedó es el de la petición que ganó, no el de la otra.
        var sentReason = winnerIndex == 0 ? "Primer motivo" : "Segundo motivo";
        var winnerReason = (await JsonOfAsync(winner, HttpStatusCode.OK)).GetProperty("voidReason").GetString();
        Assert.Equal(sentReason, winnerReason);
        var billing = await GetBillingAsync(biller, projectId);
        var listed = Assert.Single(billing.GetProperty("charges").EnumerateArray());
        Assert.Equal("Voided", listed.GetProperty("status").GetString());
        Assert.Equal(2, listed.GetProperty("version").GetInt64());
        Assert.Equal(winnerReason, listed.GetProperty("voidReason").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.charge.voided", chargeId.ToString()));
    }

    // Espera a que las anulaciones estén esperando su UPDATE sobre la fila retenida; en cuanto una de las peticiones termine
    // (no llegó al UPDATE), la prueba falla acá con su status y cuerpo, y no se cuelga.
    private static async Task WaitForBlockedChargeUpdatesAsync(
        string connectionString, int expected, params Task<HttpResponseMessage>[] requests)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var early = requests.FirstOrDefault(request => request.IsCompleted);
            if (early is not null)
            {
                var response = await early;
                Assert.Fail($"A void answered before reaching its UPDATE: {(int)response.StatusCode} " +
                    await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var count = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%UPDATE projects.project_charges%'",
                connection);
            var blocked = (long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
            if (blocked == expected)
            {
                return;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Fail($"The {expected} UPDATEs never blocked on the charge row.");
    }

    [Fact]
    public async Task AnInvoicedPaidOrVoidedChargeCannotBeVoided()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var advanceId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        var deliveryId = (await ChargeAsync(biller, projectId, DiscoveryDeliveryMilestone)).GetProperty("id").GetGuid();

        // Facturado y pagado por las rutas de la tarjeta 635 (antes se ponían por SQL), con la versión al día de cada paso.
        using var invoiceSet = await SendAsync(
            biller, HttpMethod.Put, $"{ProjectsUrl()}/{projectId}/charges/{advanceId}/invoice",
            new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, invoiceSet.StatusCode);
        using var invoiced = await VoidChargeAsync(
            biller, projectId, advanceId, Reason, "\"2\"", "projects_charge_void_invoiced.json");
        using var paymentSet = await SendAsync(
            biller, HttpMethod.Put, $"{ProjectsUrl()}/{projectId}/charges/{advanceId}/payment",
            new { paidOn = "2026-12-21", note = (string?)null }, ifMatch: "\"2\"");
        Assert.Equal(HttpStatusCode.OK, paymentSet.StatusCode);
        using var paid = await VoidChargeAsync(biller, projectId, advanceId, Reason, "\"3\"", "projects_charge_void_paid.json");
        using var firstVoid = await VoidChargeAsync(biller, projectId, deliveryId, Reason, "\"1\"");
        using var alreadyVoided = await VoidChargeAsync(
            biller, projectId, deliveryId, Reason, "\"2\"", "projects_charge_void_already_voided.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, invoiced.StatusCode);
        Assert.Equal("projects.charge.invoiced", (await ProblemOfAsync(invoiced)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, paid.StatusCode);
        Assert.Equal("projects.charge.paid", (await ProblemOfAsync(paid)).Code);
        Assert.Equal(HttpStatusCode.OK, firstVoid.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, alreadyVoided.StatusCode);
        Assert.Equal("projects.charge.already_voided", (await ProblemOfAsync(alreadyVoided)).Code);
        // Pagado: cuenta como cobrado y como pagado, y lo anulado de la entrega no cuenta en ninguno.
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal(4000000m, billing.GetProperty("totals").GetProperty("charged").GetDecimal());
        Assert.Equal(4000000m, billing.GetProperty("totals").GetProperty("paid").GetDecimal());
    }

    [Fact]
    public async Task AnUnknownChargeIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var chargeId = (await ChargeAsync(biller, projectId, AdvanceMilestone)).GetProperty("id").GetGuid();
        // Otro proyecto de la misma empresa: su cobro no se alcanza por la ruta de éste.
        using var manager = CreateManager(factory);
        using var created = await CreateBlankProjectAsync(
            manager, new { name = "Mantenimiento del portal", customerId = setup.CustomerId, responsibleMemberId = setup.Members.Worker.MembershipId });
        var otherProjectId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var unknown = await VoidChargeAsync(
            biller, projectId, Guid.CreateVersion7(), Reason, "\"1\"", "projects_charge_not_found.json");
        using var ofAnotherProject = await VoidChargeAsync(biller, otherProjectId, chargeId, Reason, "\"1\"");
        using var unknownProject = await VoidChargeAsync(biller, Guid.CreateVersion7(), chargeId, Reason, "\"1\"");
        using var unknownMilestone = await SendAsync(
            biller, HttpMethod.Post, VoidMilestoneUrl(projectId, Guid.CreateVersion7()), Reason);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("projects.charge.not_found", (await ProblemOfAsync(unknown)).Code);
        Assert.Equal(HttpStatusCode.NotFound, ofAnotherProject.StatusCode);
        Assert.Equal("projects.charge.not_found", (await ProblemOfAsync(ofAnotherProject)).Code);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(unknownProject)).Code);
        Assert.Equal("projects.milestone.not_found", (await ProblemOfAsync(unknownMilestone)).Code);
        // El cobro sigue vivo.
        var billing = await GetBillingAsync(biller, projectId);
        Assert.Equal("Confirmed", billing.GetProperty("charges")[0].GetProperty("status").GetString());
    }
}
