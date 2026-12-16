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
}
