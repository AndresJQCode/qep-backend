using System.Globalization;
using System.Net;
using System.Text.Json;
using Modules.Quotations.Application;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La vista del cliente y el PDF de la cotización con plan por HTTP (spec 2026-12-15 de precio, CA-6), contra Postgres real: lo que
/// ve el cliente nunca trae tarifas, sugerido, comentarios ni lo que pidió el cliente. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectClientViewApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    // El texto con que InPricingAsync crea la cotización: lo que pidió el cliente, que la vista nunca repite.
    private const string ClientRequest = "Un portal para que los pacientes agenden y consulten sus citas.";

    private static readonly string[] Forbidden = ["rate", "suggest", "comment", "clientrequest", "estimat", "role", "servicetype"];

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static string QuotationUrl(Setup setup, ProjectQuotationDto quotation) =>
        $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";

    private static void AssertNothingForbidden(JsonElement element)
    {
        Assert.DoesNotContain(
            PropertyNamesDeep(element),
            name => Forbidden.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(ClientRequest, element.GetRawText(), StringComparison.Ordinal);
    }

    // CA-6: el líder lee y cambia lo que ve el cliente; el JSON crudo no trae tarifas, sugerido ni lo que pidió el cliente.
    [Fact]
    public async Task TheLeadReadsAndChangesTheClientView()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var saved = await SavePricingAsync(setup, quotation, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty()));
        var url = $"{QuotationUrl(setup, saved)}/client-view";

        using var read = await SendAsync(setup.Manager, HttpMethod.Get, url, evidence: "projects_quotation_client_view.json");

        var view = await JsonOfAsync(read, HttpStatusCode.OK);
        Assert.Equal($"\"{saved.Version}\"", read.Headers.ETag?.Tag);
        AssertNothingForbidden(view);
        Assert.Equal("Portal de pacientes", view.GetProperty("projectName").GetString());
        Assert.Equal(5, view.GetProperty("phases").GetArrayLength());
        Assert.Equal(3, view.GetProperty("milestones").GetArrayLength());
        Assert.Equal(69_330_000m, view.GetProperty("totals").GetProperty("total").GetDecimal());
        Assert.Equal(77_500_000m, view.GetProperty("totals").GetProperty("totalWithOptional").GetDecimal());
        Assert.True(view.GetProperty("settings").GetProperty("showPhasePrices").GetBoolean());
        Assert.False(view.GetProperty("settings").GetProperty("showHours").GetBoolean());

        using var changed = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            url,
            new { showPhasePrices = false, showHours = true },
            "projects_quotation_client_view_updated.json",
            ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));

        var updated = await JsonOfAsync(changed, HttpStatusCode.OK);
        Assert.Equal($"\"{saved.Version + 1}\"", changed.Headers.ETag?.Tag);
        AssertNothingForbidden(updated);
        Assert.False(updated.GetProperty("settings").GetProperty("showPhasePrices").GetBoolean());
        Assert.True(updated.GetProperty("settings").GetProperty("showHours").GetBoolean());
        // Sin el precio de las fases, y con las horas, salvo la opcional que siempre trae su precio.
        var phases = updated.GetProperty("phases").EnumerateArray().ToList();
        Assert.Equal(
            [JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Number],
            phases.Select(phase => phase.GetProperty("price").ValueKind));
        Assert.All(phases, phase => Assert.Equal(JsonValueKind.Number, phase.GetProperty("hours").ValueKind));
        Assert.Contains("quotation.project.client_view_changed", await AuditActionsOfAsync(setup.Factory, saved.Id));

        // Un lector no lo lee ni lo cambia; sin If-Match, 428.
        using var readerGet = await SendAsync(setup.Estimator, HttpMethod.Get, url);
        using var readerPut = await SendAsync(
            setup.Estimator, HttpMethod.Put, url, new { showPhasePrices = true, showHours = true },
            ifMatch: (saved.Version + 1).ToString(CultureInfo.InvariantCulture));
        using var withoutIfMatch = await SendAsync(setup.Manager, HttpMethod.Put, url, new { showPhasePrices = true, showHours = true });
        Assert.Equal(HttpStatusCode.Forbidden, readerGet.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, readerPut.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutIfMatch.StatusCode);
    }

    [Fact]
    public async Task AClientViewWithoutBothFlagsIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{QuotationUrl(setup, quotation)}/client-view", new { showHours = true },
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["showPhasePrices"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
    }
}
