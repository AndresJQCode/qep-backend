using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Expiration;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Aprobar una cotización de proyecto a mano por HTTP (spec 2026-12-15 de aprobación, CA-1 a CA-5), contra Postgres real: el caso del
/// prototipo con los montos de la tarjeta escritos a mano. Cada prueba lleva su cotización a «lista» en su propio tenant. Datos de
/// seed del harness y textos inventados.
/// </summary>
public sealed class ProjectApprovalApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string ApprovedEvent = "quotations.project-quotation.approved.v1";

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static object ApprovalBody(string approvedOn, string channel = "Meeting", params Guid[] acceptedPhases) =>
        new { approvedOn, channel, acceptedOptionalPhaseIds = acceptedPhases };

    private static Task<HttpResponseMessage> ApproveAsync(
        Setup setup,
        ProjectQuotationDto quotation,
        object? body,
        string? evidence = null,
        HttpClient? client = null,
        string? ifMatch = null) =>
        SendAsync(
            client ?? setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/approve",
            body,
            evidence,
            ifMatch ?? quotation.Version.ToString(CultureInfo.InvariantCulture));

    private static async Task<ProjectQuotationDto> ApprovedAsync(
        Setup setup, ProjectQuotationDto quotation, params Guid[] acceptedPhases)
    {
        using var response = await ApproveAsync(setup, quotation, ApprovalBody(InDays(0), "Meeting", acceptedPhases));
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    private static async Task<int> OrdersOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.Orders.AsNoTracking().CountAsync(order => order.QuotationId == new QuotationId(quotationId), Ct);
    }

    private static readonly decimal[] FrozenBases = [27_200_000m, 20_400_000m, 20_400_000m];
    private static readonly decimal[] FrozenTaxes = [532_000m, 399_000m, 399_000m];

    // CA-1: aprobar desde «lista» congela base gravada, exenta e IVA de cada hito. Desde «enviada» (que hasta la rebanada 6 sólo existe por
    // SQL) es lo mismo.
    [Fact]
    public async Task ApprovingFromReadyAndFromSentFreezesTheMilestones()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        using var response = await ApproveAsync(
            setup, ready, ApprovalBody(InDays(0)), "projects_quotation_approved.json");

        var approved = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal($"\"{ready.Version + 1}\"", response.Headers.ETag?.Tag);
        Assert.Equal(("Approved", "Ready", ready.Version + 1), (approved.Status, approved.Stage, approved.Version));
        var approval = Assert.IsType<ProjectQuotationApprovalDto>(approved.Approval);
        Assert.Equal((DateOnly.Parse(InDays(0), CultureInfo.InvariantCulture), "Meeting", (Guid?)setup.LeadId), (approval.ApprovedOn, approval.Channel, approval.RecordedBy));
        Assert.Empty(approval.AcceptedOptionalPhaseIds);
        var milestones = approved.Pricing!.Milestones;
        Assert.Equal(["Al aprobar", "Al entregar construcción", "Al cierre"], milestones.Select(milestone => milestone.Name));
        Assert.Equal(FrozenBases, milestones.Select(milestone => milestone.Base));
        Assert.Equal([2_800_000m, 2_100_000m, 2_100_000m], milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([24_400_000m, 18_300_000m, 18_300_000m], milestones.Select(milestone => milestone.ExemptBase));
        Assert.Equal(FrozenTaxes, milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(
            (68_000_000m, 7_000_000m, 1_330_000m, 69_330_000m, 77_500_000m),
            (approved.Pricing.Totals.Base, approved.Pricing.Totals.TaxableBase, approved.Pricing.Totals.Tax, approved.Pricing.Totals.Total, approved.Pricing.Totals.TotalWithOptional));
        Assert.Equal(["Comment", "ExportPdf", "Duplicate"], approved.AllowedActions);
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Approved"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Contains("quotation.project.approved", await AuditActionsOfAsync(setup.Factory, ready.Id));
        var published = Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, ready.Id));
        Assert.Equal(setup.TenantId, published.GetProperty("tenantId").GetGuid());
        Assert.Equal(ready.QuotationNumber, published.GetProperty("quotationNumber").GetString());
        Assert.Equal(setup.ClientId, published.GetProperty("clientId").GetGuid());
        Assert.Equal(setup.LeadId, published.GetProperty("advisorMemberId").GetGuid());
        Assert.Equal((69_330_000m, "COP"), (published.GetProperty("total").GetDecimal(), published.GetProperty("currency").GetString()));
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Approved, ready.Version + 1), (stored.Status, stored.Version));

        // Desde «enviada»: la cotización en «lista» se pone en Sent por SQL (la rebanada 6 es la que la envía de verdad).
        var other = await ReadyAsync(setup);
        Assert.Equal(1, await ExecuteSqlAsync(setup.Factory, $"UPDATE quotations.quotations SET status = 'Sent' WHERE id = '{other.Id}'"));
        using var fromSent = await ApproveAsync(
            setup, other, ApprovalBody(InDays(0), "Phone"), "projects_quotation_approved_from_sent.json");

        var approvedFromSent = await ReadAsync(fromSent, HttpStatusCode.OK);
        Assert.Equal(("Approved", "Phone"), (approvedFromSent.Status, approvedFromSent.Approval!.Channel));
        Assert.Equal(FrozenBases, approvedFromSent.Pricing!.Milestones.Select(milestone => milestone.Base));
    }

    // CA-2: la fase opcional aceptada suma su propio hito, con la entrega de esa fase, y los demás no cambian.
    [Fact]
    public async Task AcceptingTheOptionalPhaseAddsItsMilestone()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        using var response = await ApproveAsync(
            setup,
            ready,
            ApprovalBody(InDays(0), "Meeting", setup.Prototype.Mobile),
            "projects_quotation_approved_with_optional_phase.json");

        var approved = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal([setup.Prototype.Mobile], approved.Approval!.AcceptedOptionalPhaseIds);
        var milestones = approved.Pricing!.Milestones;
        Assert.Equal(4, milestones.Count);
        Assert.Equal([.. FrozenBases, 9_500_000m], milestones.Select(milestone => milestone.Base));
        Assert.Equal([.. FrozenTaxes, 0m], milestones.Select(milestone => milestone.TaxAmount));
        var phase = milestones[3];
        Assert.Equal(("App móvil", "PhaseDelivery", setup.Prototype.Mobile, "Amount"), (phase.Name, phase.Trigger, phase.PhaseId, phase.Unit));
        Assert.Equal((0m, 9_500_000m), (phase.TaxableBase, phase.ExemptBase));
        Assert.Equal(
            (77_500_000m, 1_330_000m, 78_830_000m),
            (approved.Pricing.Totals.Base, approved.Pricing.Totals.Tax, approved.Pricing.Totals.Total));
        var published = Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, ready.Id));
        Assert.Equal(78_830_000m, published.GetProperty("total").GetDecimal());
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((77_500_000m, 1_330_000m, 78_830_000m), (stored.Subtotal, stored.TaxAmount, stored.Total));
    }

    // CA-1: la foto de tarifas y tasas vale aunque el catálogo y la configuración cambien después, antes y después de aprobar.
    [Fact]
    public async Task ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);
        var prototype = setup.Prototype;

        await ChangeCatalogAsync(setup, ivaPercentage: 5m, developmentRate: 250_000m);
        using var response = await ApproveAsync(setup, ready, ApprovalBody(InDays(0)));

        var approved = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal(FrozenTaxes, approved.Pricing!.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(1_330_000m, approved.Pricing.Totals.Tax);
        Assert.Equal(120_000m, approved.Pricing.Rates.Single(rate => rate.RoleId == prototype.Development).HourlyRate);

        await ChangeCatalogAsync(setup, ivaPercentage: 1m, developmentRate: 300_000m);
        using var fetched = await SendAsync(
            setup.Manager,
            HttpMethod.Get,
            $"{QuotationsOf(setup.TenantId)}/{ready.Id}",
            evidence: "projects_quotation_approved_snapshot.json");

        var later = await ReadAsync(fetched, HttpStatusCode.OK);
        Assert.Equal(FrozenBases, later.Pricing!.Milestones.Select(milestone => milestone.Base));
        Assert.Equal(FrozenTaxes, later.Pricing.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(1_330_000m, later.Pricing.Totals.Tax);
        Assert.Equal(120_000m, later.Pricing.Rates.Single(rate => rate.RoleId == prototype.Development).HourlyRate);
    }

    private static async Task ChangeCatalogAsync(Setup setup, decimal ivaPercentage, decimal developmentRate)
    {
        var prototype = setup.Prototype;
        using var tax = await setup.Manager.PutAsJsonAsync(
            $"/api/v1/tenants/{setup.TenantId}/catalog/tax-rates/{prototype.TaxRateId}",
            new { name = "IVA 19 %", percentage = ivaPercentage },
            Ct);
        Assert.True(tax.IsSuccessStatusCode, await tax.Content.ReadAsStringAsync(Ct));
        using var roles = await setup.Manager.PutAsJsonAsync(
            $"{ProjectsUrl(setup.TenantId)}/roles",
            new
            {
                roles = new[]
                {
                    new { id = prototype.Development, name = "Desarrollo", hourlyRate = developmentRate, archived = false },
                    new { id = prototype.Design, name = "Diseño", hourlyRate = 110_000m, archived = false },
                },
            },
            Ct);
        Assert.True(roles.IsSuccessStatusCode, await roles.Content.ReadAsStringAsync(Ct));
    }

    // CA-3: aprobar no crea pedido ni publica nada de pedido.
    [Fact]
    public async Task ApprovingCreatesNoOrder()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        await ApprovedAsync(setup, ready);

        Assert.Equal(0, await OrdersOfAsync(setup.Factory, ready.Id));
        Assert.Empty(await EventsOfAsync(setup.Factory, "quotations.quotation.converted.v1", ready.Id));
        Assert.Empty(await EventsOfAsync(setup.Factory, "quotations.order.created.v1", ready.Id));
        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, ready.Id));
    }

    // CA-4: dos aprobaciones a la vez dejan una; la que cae no deja historial, auditoría ni evento.
    [Fact]
    public async Task TwoApprovalsAtOnceLeaveOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        var both = await Task.WhenAll(
            ApproveAsync(setup, ready, ApprovalBody(InDays(0))),
            ApproveAsync(setup, ready, ApprovalBody(InDays(0), "Phone")));

        try
        {
            Assert.Equal(
                [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed],
                both.Select(response => response.StatusCode).Order());
            var rejected = both.Single(response => response.StatusCode == HttpStatusCode.PreconditionFailed);
            await ProblemAsync(rejected, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        }
        finally
        {
            foreach (var response in both)
            {
                response.Dispose();
            }
        }

        Assert.Equal(
            ["Created", "ScopeSubmitted", "MarkedReady", "Approved"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Single(await AuditActionsOfAsync(setup.Factory, ready.Id), action => action == "quotation.project.approved");
        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, ready.Id));
        Assert.Equal(ready.Version + 1, (await StoredAsync(setup.Factory, ready.Id)).Version);

        // La respuesta que ve la pantalla que llegó tarde, con la versión que cargó y sin la cabecera: 412 y 428.
        using var stale = await ApproveAsync(
            setup, ready, ApprovalBody(InDays(0)), "projects_quotation_approve_twice_412.json");
        await ProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        using var withoutIfMatch = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{ready.Id}/approve", ApprovalBody(InDays(0)));
        await ProblemAsync(withoutIfMatch, HttpStatusCode.PreconditionRequired, "precondition.if_match_required");
    }

    // CA-4: una aprobada no se edita, anula, vence ni convierte.
    [Fact]
    public async Task AnApprovedQuotationCannotBeEditedVoidedExpiredNorConverted()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);
        var approved = await ApprovedAsync(setup, ready);
        var url = $"{QuotationsOf(setup.TenantId)}/{ready.Id}";
        var version = approved.Version.ToString(CultureInfo.InvariantCulture);

        using var edit = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            url,
            new
            {
                name = "Otro nombre",
                clientRequest = "Otro pedido",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-03-01",
            },
            ifMatch: version);
        using var pricing = await PutPricingAsync(setup, approved, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty()));
        using var voided = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/void", evidence: "projects_quotation_approved_not_editable.json", ifMatch: version);
        using var again = await ApproveAsync(setup, approved, ApprovalBody(InDays(0)));
        await ExecuteSqlAsync(
            setup.Factory, $"UPDATE quotations.quotations SET valid_until = '2020-01-01' WHERE id = '{ready.Id}'");
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IQuotationExpirationProcessor>().ExpirePastDueQuotationsAsync(Ct);
        }

        using var convert = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsUrl(setup.TenantId)}/{ready.Id}/order", new ConvertQuotationToOrderRequest(null, []));

        await ProblemAsync(edit, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");
        await ProblemAsync(pricing, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        await ProblemAsync(voided, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");
        await ProblemAsync(again, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");
        await ProblemAsync(convert, HttpStatusCode.UnprocessableEntity, "quotation.project.plan_required");
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Approved, approved.Version), (stored.Status, stored.Version));
        Assert.Equal(0, await OrdersOfAsync(setup.Factory, ready.Id));
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Approved"], await HistoryOfAsync(setup.Factory, ready.Id));
    }

    // CA-5: una fecha futura, en la zona de la empresa, marca su campo y no guarda nada.
    [Fact]
    public async Task AFutureDateMarksItsField()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        using var response = await ApproveAsync(
            setup, ready, ApprovalBody(InDays(1)), "projects_quotation_approve_future_date.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["approvedOn"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Draft, ready.Version), (stored.Status, stored.Version));
        Assert.Empty(await EventsOfAsync(setup.Factory, ApprovedEvent, ready.Id));

        // Hoy en la zona de la empresa sí vale.
        await ApprovedAsync(setup, ready);
    }

    [Fact]
    public async Task LinkIsNotAChannelForAPerson()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        using var response = await ApproveAsync(
            setup, ready, ApprovalBody(InDays(0), "Link"), "projects_quotation_approve_link_channel.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["channel"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        Assert.Equal(QuotationStatus.Draft, (await StoredAsync(setup.Factory, ready.Id)).Status);
    }

    [Fact]
    public async Task ApprovingOutsideReadyOrSentIsRejected()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var pricing = await InPricingAsync(setup);

        using var response = await ApproveAsync(
            setup, pricing, ApprovalBody(InDays(0)), "projects_quotation_approve_stage_invalid.json");

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        var stored = await StoredAsync(setup.Factory, pricing.Id);
        Assert.Equal((QuotationStatus.Draft, pricing.Version), (stored.Status, stored.Version));
    }

    [Fact]
    public async Task ApprovingWithGapsIsPricingIncomplete()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var pricing = await InPricingAsync(setup);
        var saved = await SavePricingAsync(setup, pricing, setup.Prototype.PricingBody());
        // «Lista» con huecos sólo existe por SQL: el guardado de precio con huecos en «lista» la devuelve a «precio».
        var plan = (await StoredAsync(setup.Factory, saved.Id)).ProjectPlan!;
        await SeedProjectPlanAsync(setup.Factory, saved.Id, plan with { Stage = ProjectQuotationStage.Ready });

        using var response = await ApproveAsync(
            setup, saved, ApprovalBody(InDays(0)), "projects_quotation_approve_pricing_incomplete.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.pricing_incomplete");
        var missing = problem.GetProperty("missing").EnumerateArray().Select(gap => gap.GetProperty("code").GetString()).ToList();
        Assert.Contains("MilestonesMissing", missing);
        Assert.Contains("BillingAccountMissing", missing);
        Assert.Equal(QuotationStatus.Draft, (await StoredAsync(setup.Factory, saved.Id)).Status);
    }

    // Tarjeta 526, CA-5: el detalle dice quién registró la aprobación, para todo lector.
    [Fact]
    public async Task TheApprovalCarriesTheNameOfWhoRecordedIt()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);
        var (memberId, userId) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Laura Lider");
        using var second = CreateClient(setup.Factory, userId.ToString(), setup.TenantId.ToString(), ProjectManagerPermissions);

        using var response = await ApproveAsync(
            setup, ready, ApprovalBody(InDays(0)), "projects_quotation_approved_recorded_by_name.json", second);

        var approved = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal($"\"{ready.Version + 1}\"", response.Headers.ETag?.Tag);
        Assert.Equal(((Guid?)memberId, "Laura Lider"), (approved.Approval!.RecordedBy, approved.Approval.RecordedByName));

        using var read = await SendAsync(setup.Estimator, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{ready.Id}");
        var detail = await ReadAsync(read, HttpStatusCode.OK);
        Assert.Equal("Laura Lider", detail.Approval!.RecordedByName);
    }

    [Fact]
    public async Task OnlyWhoManagesApproves()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        using var estimator = await ApproveAsync(setup, ready, ApprovalBody(InDays(0)), client: setup.Estimator);
        using var otherTenant = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(Guid.CreateVersion7())}/{ready.Id}/approve",
            ApprovalBody(InDays(0)),
            ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));

        Assert.Equal(HttpStatusCode.Forbidden, estimator.StatusCode);
        await ProblemAsync(otherTenant, HttpStatusCode.Forbidden, "authorization.denied");
        Assert.Equal(QuotationStatus.Draft, (await StoredAsync(setup.Factory, ready.Id)).Status);

        // El estimador lee la aprobación pero no los montos: approval viaja a todo lector y pricing es null.
        await ApprovedAsync(setup, ready);
        using var read = await SendAsync(setup.Estimator, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{ready.Id}");
        var detail = await JsonOfAsync(read, HttpStatusCode.OK);
        Assert.Equal("Approved", detail.GetProperty("status").GetString());
        Assert.Equal("Meeting", detail.GetProperty("approval").GetProperty("channel").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("pricing").ValueKind);
        Assert.DoesNotContain("Approve", detail.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));

        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Projects);
        using var moduleOff = await ApproveAsync(setup, ready, ApprovalBody(InDays(0)));
        await ProblemAsync(moduleOff, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
    }
}
