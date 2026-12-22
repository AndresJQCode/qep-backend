using System.Globalization;
using System.Net;
using System.Text.Json;
using Modules.Quotations.Application;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El día de corte y exigir el anticipo del precio por HTTP (tarjeta 637), contra Postgres real: guardar, previsualizar y leer, los 422
/// de cada campo, que un cuerpo sin ellos los conserva, que una cotización anterior no exige anticipo y que una aprobada no cambia.
/// Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectPricingTermsApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    // «Por lo ejecutado» con un solo hito, el anticipo del 20 % que se cobra al aprobar.
    private static object[] AdvanceMilestone() => [ProjectPrototype.Milestone("Anticipo", "Approval", null, "Percent", 20m)];

    private static object ExecutedBody(Setup setup, object? billingAccount = null, string? validUntil = null) =>
        setup.Prototype.PricingBody(AdvanceMilestone(), billingAccount, validUntil, billing: ProjectBillingModeBody.Executed);

    private static string PreviewOf(Setup setup, ProjectQuotationDto quotation) =>
        $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/pricing/preview";

    // CA-1 y CA-2, CA-6: la vista previa, el guardado y el detalle devuelven las dos condiciones, la vista previa da lo mismo que el
    // guardado y los totales son los de siempre.
    [Fact]
    public async Task TheCutDayAndTheAdvanceTravelInTheSaveThePreviewAndTheDetail()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var body = WithTerms(ExecutedBody(setup), ("cutDay", 15), ("advanceRequired", true));

        using var previewResponse = await SendAsync(
            setup.Manager, HttpMethod.Post, PreviewOf(setup, quotation), body, "projects_quotation_pricing_terms_preview.json");
        var preview = await JsonOfAsync(previewResponse, HttpStatusCode.OK);
        using var saveResponse = await PutPricingAsync(setup, quotation, body, "projects_quotation_pricing_terms_saved.json");
        var saved = await JsonOfAsync(saveResponse, HttpStatusCode.OK);
        using var detailResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Get,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}",
            evidence: "projects_quotation_pricing_terms_detail.json");
        var detail = await JsonOfAsync(detailResponse, HttpStatusCode.OK);

        foreach (var pricing in new[] { preview, saved.GetProperty("pricing"), detail.GetProperty("pricing") })
        {
            Assert.Equal(15, pricing.GetProperty("cutDay").GetInt32());
            Assert.True(pricing.GetProperty("advanceRequired").GetBoolean());
            Assert.Equal("Executed", pricing.GetProperty("billingMode").GetString());
        }

        Assert.Equal(preview.GetRawText(), saved.GetProperty("pricing").GetRawText());
        var totals = saved.GetProperty("pricing").GetProperty("totals");
        Assert.Equal(68_000_000m, totals.GetProperty("base").GetDecimal());
        Assert.Equal(1_330_000m, totals.GetProperty("tax").GetDecimal());
    }

    // CA-1: el día va de 1 a 28 y sólo con «por lo ejecutado»; la vista previa lo marca igual.
    [Fact]
    public async Task ACutDayOutsideItsRulesMarksCutDay()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);

        using var outOfRange = await PutPricingAsync(
            setup,
            quotation,
            WithTerms(ExecutedBody(setup), ("cutDay", 29)),
            "projects_quotation_pricing_cut_day_out_of_range.json");
        using var fixedBilling = await PutPricingAsync(
            setup,
            quotation,
            WithTerms(setup.Prototype.PricingBody(AdvanceMilestone()), ("cutDay", 15)),
            "projects_quotation_pricing_cut_day_fixed.json");
        using var preview = await SendAsync(
            setup.Manager, HttpMethod.Post, PreviewOf(setup, quotation), WithTerms(ExecutedBody(setup), ("cutDay", 29)));

        foreach (var response in new[] { outOfRange, fixedBilling, preview })
        {
            var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
            Assert.Equal(["cutDay"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        }

        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version, (await ReadAsync(fetched, HttpStatusCode.OK)).Version);
    }

    // CA-2: exigir el anticipo necesita un hito que se cobre al aprobar.
    [Fact]
    public async Task AnAdvanceWithoutAnApprovalMilestoneMarksAdvanceRequired()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        object[] closingOnly = [ProjectPrototype.Milestone("Al cierre", "Closing", null, "Percent", 100m)];

        using var response = await PutPricingAsync(
            setup,
            quotation,
            WithTerms(setup.Prototype.PricingBody(closingOnly), ("advanceRequired", true)),
            "projects_quotation_pricing_advance_without_milestone.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["advanceRequired"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version, (await ReadAsync(fetched, HttpStatusCode.OK)).Version);
    }

    // CA-5: el frontend de hoy no manda los campos y no por eso los borra.
    [Fact]
    public async Task ABodyWithoutTheTermsKeepsThem()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var first = await SavePricingAsync(
            setup, quotation, WithTerms(ExecutedBody(setup), ("cutDay", 15), ("advanceRequired", true)));
        Assert.Equal((15, true), (first.Pricing!.CutDay, first.Pricing.AdvanceRequired));

        using var response = await PutPricingAsync(setup, first, ExecutedBody(setup), "projects_quotation_pricing_terms_kept.json");

        var kept = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal((15, true), (kept.Pricing!.CutDay, kept.Pricing.AdvanceRequired));
    }

    // CA-3: una cotización con el precio guardado antes de esta tarjeta no trae las claves y vale «sin corte, sin anticipo exigido».
    [Fact]
    public async Task AQuotationPricedBeforeTheTermsRequiresNoAdvance()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        await SavePricingAsync(setup, quotation, WithTerms(ExecutedBody(setup), ("cutDay", 15), ("advanceRequired", true)));
        var updated = await ExecuteSqlAsync(
            setup.Factory,
            $"UPDATE quotations.quotations SET project_plan_pricing = project_plan_pricing - 'cutDay' - 'advanceRequired' WHERE id = '{quotation.Id}'");
        Assert.Equal(1, updated);

        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Get,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}",
            evidence: "projects_quotation_pricing_terms_before.json");

        var detail = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal(((int?)null, false), (detail.Pricing!.CutDay, detail.Pricing.AdvanceRequired));
        Assert.Equal("Executed", detail.Pricing.BillingMode);
    }

    // CA-4: una cotización aprobada no cambia sus condiciones; un PUT bien formado responde la misma etapa inválida de hoy.
    [Fact]
    public async Task AnApprovedQuotationKeepsItsTerms()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var saved = await SavePricingAsync(
            setup,
            quotation,
            WithTerms(
                ExecutedBody(setup, AccountOf(company), InDays(30)), ("cutDay", 15), ("advanceRequired", true)));
        using var ready = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/ready",
            ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        var readyQuotation = await ReadAsync(ready, HttpStatusCode.OK);
        using var approve = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/approve",
            new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: readyQuotation.Version.ToString(CultureInfo.InvariantCulture));
        var approved = await ReadAsync(approve, HttpStatusCode.OK);

        using var rejected = await PutPricingAsync(
            setup,
            approved,
            WithTerms(ExecutedBody(setup, AccountOf(company), InDays(30)), ("cutDay", 20), ("advanceRequired", true)),
            "projects_quotation_pricing_terms_approved.json");

        await ProblemAsync(rejected, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        var after = await ReadAsync(fetched, HttpStatusCode.OK);
        Assert.Equal((15, true, approved.Version), (after.Pricing!.CutDay, after.Pricing.AdvanceRequired, after.Version));
    }
}
