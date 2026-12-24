using System.Globalization;
using System.Net;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La vista previa de la aprobación de una cotización de proyecto por HTTP (tarjeta 526, CA-1 a CA-4 y CA-6), contra Postgres real: el
/// total que quedaría congelado según las fases opcionales aceptadas, sin escribir nada. Los montos esperados van escritos a mano y se
/// comparan además con lo que congela aprobar. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectApprovalPreviewApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string ApprovedEvent = "quotations.project-quotation.approved.v1";

    private static readonly decimal[] FrozenBases = [27_200_000m, 20_400_000m, 20_400_000m];
    private static readonly decimal[] FrozenTaxes = [532_000m, 399_000m, 399_000m];

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static Task<HttpResponseMessage> PreviewAsync(
        Setup setup, Guid quotationId, object body, string? evidence = null, HttpClient? client = null) =>
        SendAsync(
            client ?? setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotationId}/approve/preview",
            body,
            evidence);

    private static PreviewProjectApprovalRequest Accepting(params Guid[] phases) => new(phases);

    // CA-1, CA-2 y CA-3: la vista previa es lo que congela aprobar con la misma selección, y no escribe.
    [Fact]
    public async Task ThePreviewEqualsWhatTheApprovalFreezes()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{ready.Id}";

        using var previewResponse = await PreviewAsync(
            setup, ready.Id, Accepting(setup.Prototype.Mobile), "projects_quotation_approve_preview.json");

        var preview = await JsonOfAsync(previewResponse, HttpStatusCode.OK);
        Assert.Null(previewResponse.Headers.ETag);
        var pricing = JsonSerializer.Deserialize<ProjectPlanPricingDto>(preview.GetRawText(), JsonSerializerOptions.Web)!;
        Assert.Equal(["Al aprobar", "Al entregar construcción", "Al cierre", "App móvil"], pricing.Milestones.Select(m => m.Name));
        Assert.Equal([.. FrozenBases, 9_500_000m], pricing.Milestones.Select(m => m.Base));
        Assert.Equal([.. FrozenTaxes, 0m], pricing.Milestones.Select(m => m.TaxAmount));
        Assert.Equal(
            ("PhaseDelivery", (Guid?)setup.Prototype.Mobile), (pricing.Milestones[3].Trigger, pricing.Milestones[3].PhaseId));
        Assert.Equal(
            (77_500_000m, 1_330_000m, 78_830_000m), (pricing.Totals.Base, pricing.Totals.Tax, pricing.Totals.Total));

        using var afterPreview = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var unchanged = await ReadAsync(afterPreview, HttpStatusCode.OK);
        Assert.Equal((ready.Version, "Draft"), (unchanged.Version, unchanged.Status));
        Assert.Null(unchanged.Approval);
        Assert.DoesNotContain("Approved", await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.DoesNotContain("quotation.project.approved", await AuditActionsOfAsync(setup.Factory, ready.Id));
        Assert.Empty(await EventsOfAsync(setup.Factory, ApprovedEvent, ready.Id));

        using var approveResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/approve",
            new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = new[] { setup.Prototype.Mobile } },
            ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        var approved = await JsonOfAsync(approveResponse, HttpStatusCode.OK);
        Assert.Equal(preview.GetRawText(), approved.GetProperty("pricing").GetRawText());

        using var reread = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var stored = await ReadAsync(reread, HttpStatusCode.OK);
        Assert.Equal(pricing.Totals, stored.Pricing!.Totals);
    }

    // CA-1: sin opcionales, el total es el del documento; desde «enviada» (que aquí se pone por SQL) es lo mismo.
    [Fact]
    public async Task WithoutOptionalPhasesThePreviewIsTheDocumentTotal()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        await AssertDocumentTotalAsync();
        Assert.Equal(1, await ExecuteSqlAsync(setup.Factory, $"UPDATE quotations.quotations SET status = 'Sent' WHERE id = '{ready.Id}'"));
        await AssertDocumentTotalAsync();

        async Task AssertDocumentTotalAsync()
        {
            using var response = await PreviewAsync(setup, ready.Id, Accepting());
            var preview = await JsonOfAsync(response, HttpStatusCode.OK);
            var pricing = JsonSerializer.Deserialize<ProjectPlanPricingDto>(preview.GetRawText(), JsonSerializerOptions.Web)!;
            Assert.Equal(FrozenBases, pricing.Milestones.Select(m => m.Base));
            Assert.Equal(FrozenTaxes, pricing.Milestones.Select(m => m.TaxAmount));
            Assert.Equal(
                (68_000_000m, 1_330_000m, 69_330_000m, 77_500_000m),
                (pricing.Totals.Base, pricing.Totals.Tax, pricing.Totals.Total, pricing.Totals.TotalWithOptional));
        }
    }

    // Tarjeta 753: las obligatorias (600.000.000.000) caben y el precio se guarda; con la opcional (500.000.000.000) el total ya no
    // cabe, y aprobarla y previsualizarla dan el mismo 422. Sin ella se aprueba.
    [Fact]
    public async Task OptionalPhasesThatDoNotFitAreRejectedInThePreviewAndTheApproval()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var prototype = setup.Prototype;
        var ready = await ReadyWithAnOptionalThatDoesNotFitAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{ready.Id}";

        Task<HttpResponseMessage> ApproveAsync(params Guid[] phases) => SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/approve",
            new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = phases },
            ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));

        using var previewWith = await PreviewAsync(setup, ready.Id, Accepting(prototype.Mobile));
        using var approveWith = await ApproveAsync(prototype.Mobile);

        await ProblemAsync(previewWith, HttpStatusCode.UnprocessableEntity, "quotation.quotation.total_too_large");
        await ProblemAsync(approveWith, HttpStatusCode.UnprocessableEntity, "quotation.quotation.total_too_large");
        await AssertUnchangedAsync(setup, ready);

        using var previewWithout = await PreviewAsync(setup, ready.Id, Accepting());
        using var approveWithout = await ApproveAsync();

        Assert.Equal(HttpStatusCode.OK, previewWithout.StatusCode);
        await ReadAsync(approveWithout, HttpStatusCode.OK);
        Assert.Equal(600_000_000_000m, (await StoredAsync(setup.Factory, ready.Id)).Total);
    }

    /// <summary>Una «lista» cuyas fases obligatorias suman 600.000.000.000 y caben, con la opcional «App móvil» de 500.000.000.000 que
    /// ya no cabe junto a ellas. La comparten las pruebas de aprobar a mano y por el enlace público (tarjeta 753).</summary>
    internal static async Task<ProjectQuotationDto> ReadyWithAnOptionalThatDoesNotFitAsync(Setup setup)
    {
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        // La opcional va en otro servicio exento: así es otra línea, cada una cabe y la que no cabe es la suma.
        var mobileType = await SaveProjectServiceTypeAsync(
            setup.Manager,
            setup.TenantId,
            "Aplicaciones",
            await CreateServiceVariantAsync(setup.Manager, setup.TenantId, "App a la medida"),
            isDefault: false);
        Guid[] mandatory =
        [
            prototype.Workshops, prototype.Survey, prototype.Modules, prototype.TestPlan, prototype.Training, prototype.InitialSupport,
        ];
        object[] items =
        [
            new { id = prototype.App, serviceTypeId = (Guid?)mobileType, value = (decimal?)null },
            .. mandatory.Select(id => new { id, serviceTypeId = (Guid?)null, value = (decimal?)null }),
        ];
        var body = WithTerms(
            prototype.PricingBody(prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)),
            ("phases", new[]
            {
                new { id = prototype.Discovery, optional = false, price = 150_000_000_000m },
                new { id = prototype.Build, optional = false, price = 150_000_000_000m },
                new { id = prototype.Testing, optional = false, price = 150_000_000_000m },
                new { id = prototype.GoLive, optional = false, price = 150_000_000_000m },
                new { id = prototype.Mobile, optional = true, price = 500_000_000_000m },
            }),
            ("items", items));
        var saved = await SavePricingAsync(setup, quotation, body);
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";
        using var readied = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/ready", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        return await ReadAsync(readied, HttpStatusCode.OK);
    }

    private static async Task AssertUnchangedAsync(Setup setup, ProjectQuotationDto quotation, QuotationStatus status = QuotationStatus.Draft)
    {
        var stored = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal((status, quotation.Version), (stored.Status, stored.Version));
    }

    // CA-4: los errores de estado son los de aprobar.
    [Fact]
    public async Task PreviewingOutsideReadyOrSentIsStageInvalid()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var pricing = await InPricingAsync(setup);

        using var response = await PreviewAsync(
            setup, pricing.Id, Accepting(), "projects_quotation_approve_preview_stage_invalid.json");

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        await AssertUnchangedAsync(setup, pricing);
    }

    [Fact]
    public async Task PreviewingWithGapsIsPricingIncomplete()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var pricing = await InPricingAsync(setup);
        var saved = await SavePricingAsync(setup, pricing, setup.Prototype.PricingBody());
        // «Lista» con huecos sólo existe por SQL: el guardado de precio con huecos en «lista» la devuelve a «precio».
        var plan = (await StoredAsync(setup.Factory, saved.Id)).ProjectPlan!;
        await SeedProjectPlanAsync(setup.Factory, saved.Id, plan with { Stage = ProjectQuotationStage.Ready });

        using var response = await PreviewAsync(setup, saved.Id, Accepting());

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.pricing_incomplete");
        var missing = problem.GetProperty("missing").EnumerateArray().Select(gap => gap.GetProperty("code").GetString()).ToList();
        Assert.Contains("MilestonesMissing", missing);
        Assert.Contains("BillingAccountMissing", missing);
        await AssertUnchangedAsync(setup, saved);
    }

    [Fact]
    public async Task PreviewingAnApprovedQuotationIsNotEditable()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);
        using var approveResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{ready.Id}/approve",
            new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        var approved = await ReadAsync(approveResponse, HttpStatusCode.OK);

        using var response = await PreviewAsync(setup, ready.Id, Accepting());

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");
        await AssertUnchangedAsync(setup, approved, QuotationStatus.Approved);
    }

    [Fact]
    public async Task TheStateIsRejectedBeforeThePhases()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var pricing = await InPricingAsync(setup);

        using var response = await PreviewAsync(setup, pricing.Id, Accepting(setup.Prototype.Build));

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        await AssertUnchangedAsync(setup, pricing);
    }

    [Fact]
    public async Task AnInvalidPhaseListMarksAcceptedOptionalPhaseIds()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);
        var mobile = setup.Prototype.Mobile;
        (string Case, object Body, string? Evidence)[] cases =
        [
            ("fase obligatoria", Accepting(setup.Prototype.Build), "projects_quotation_approve_preview_phase_invalid.json"),
            ("fase de otra cotización", Accepting(Guid.CreateVersion7()), null),
            ("id vacío", Accepting(Guid.Empty), null),
            ("repetida", Accepting(mobile, mobile), null),
            ("lista que falta", new { }, null),
        ];

        foreach (var (name, body, evidence) in cases)
        {
            using var response = await PreviewAsync(setup, ready.Id, body, evidence);

            var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
            var fields = problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name).ToArray();
            Assert.True(fields is ["acceptedOptionalPhaseIds"], $"{name}: {string.Join(", ", fields)}");
        }

        await AssertUnchangedAsync(setup, ready);
    }

    [Fact]
    public async Task AnUnknownQuotationIs404()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;

        using var response = await PreviewAsync(setup, Guid.CreateVersion7(), Accepting());

        await ProblemAsync(response, HttpStatusCode.NotFound, "quotation.quotation.not_found");
    }

    [Fact]
    public async Task OnlyWhoManagesPreviews()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var ready = await ReadyAsync(setup);

        using var estimator = await PreviewAsync(setup, ready.Id, Accepting(), client: setup.Estimator);
        using var otherTenant = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(Guid.CreateVersion7())}/{ready.Id}/approve/preview", Accepting());

        Assert.Equal(HttpStatusCode.Forbidden, estimator.StatusCode);
        await ProblemAsync(otherTenant, HttpStatusCode.Forbidden, "authorization.denied");

        await DisableModuleAsync(setup.Factory, setup.TenantId, Modules.Tenancy.Domain.TenantModuleKeys.Projects);
        using var moduleOff = await PreviewAsync(setup, ready.Id, Accepting());
        await ProblemAsync(moduleOff, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
        await AssertUnchangedAsync(setup, ready);
    }
}
