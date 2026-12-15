using System.Text.Json;
using BuildingBlocks.Domain;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La vista del cliente (spec 2026-12-15 de precio, CA-6): lo que se le muestra y lo que se imprime en el PDF. El backend nunca manda
/// tarifas, sugerido, roles, comentarios, lo que pidió el cliente, el estimador ni los tipos de servicio: esconderlos en la pantalla no
/// alcanza, porque el cliente vería la respuesta.
/// </summary>
public sealed class ProjectClientViewTests
{
    private const string ClientRequest = "Un portal para agendar citas con cinco sedes";

    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly ProjectPricingFixtures _prices = new();

    // El prototipo en «Pricing», con el 40/30/30, sin empresa (IVA del catálogo y moneda del tenant).
    private Quotation Priced(ProjectClientViewSettings? view = null)
    {
        var estimator = Guid.CreateVersion7();
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.CreateVersion7(), "COT-2026-0001", Guid.CreateVersion7(), Lead,
            new ProjectPlanHeader("Portal de pacientes", ClientRequest, estimator, null), "COP", false, [], Lead, Now);
        quotation.ReplaceProjectPlanScope(_prices.UnpricedScope(), new MemberId(estimator), Now);
        quotation.SubmitProjectScope(new MemberId(estimator), Now);
        quotation.ApplyProjectPricing(
            _prices.Edit(
            [
                ProjectPricingFixtures.Percent("Al aprobar", 40m),
                ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _prices.Build),
                ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing),
            ]),
            null,
            new DateOnly(2027, 1, 20),
            MunicipalContext.None,
            _prices.ServiceTypes,
            Lead,
            Now);
        if (view is not null)
        {
            quotation.SetProjectClientView(view, Lead, Now);
        }

        return quotation;
    }

    private static ProjectClientViewDto Build(Quotation quotation) =>
        ProjectClientView.Build(
            quotation,
            "Verde Esencial S.A.S.",
            "Ferretería El Tornillo",
            ProjectMilestoneAllocation.Allocate(quotation.ProjectPlan!, quotation.ProjectPricing!, new HashSet<Guid>(), itemizesVat: true));

    private static readonly string[] Forbidden =
        ["rate", "suggest", "comment", "clientrequest", "estimat", "role", "servicetype", "task"];

    private static IEnumerable<string> PropertyNamesDeep(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .SelectMany(property => PropertyNamesDeep(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNamesDeep),
        _ => [],
    };

    // CA-6: ni una propiedad con esos nombres a ninguna profundidad, ni un valor de texto que sea lo que pidió el cliente.
    [Fact]
    public void NeverCarriesRatesSuggestionsCommentsNorTheRequest()
    {
        var json = JsonSerializer.Serialize(Build(Priced(new ProjectClientViewSettings(true, true))), JsonSerializerOptions.Web);

        var names = PropertyNamesDeep(JsonDocument.Parse(json).RootElement).ToList();

        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, name => Forbidden.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(ClientRequest, json, StringComparison.Ordinal);
    }

    [Fact]
    public void HidesPhasePricesAndHoursWhenAsked()
    {
        var hidden = Build(Priced(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: false)));
        var shown = Build(Priced(new ProjectClientViewSettings(ShowPhasePrices: true, ShowHours: true)));

        // Las fases opcionales traen su precio siempre: el cliente lo necesita para aceptarlas.
        Assert.Equal(
            [null, null, null, null, 9_500_000m], hidden.Phases.Select(phase => phase.Price));
        Assert.All(hidden.Phases, phase => Assert.Null(phase.Hours));
        Assert.All(hidden.Phases.SelectMany(phase => phase.Items), item => Assert.Null(item.Hours));
        Assert.Equal(
            [12_000_000m, 31_000_000m, 16_000_000m, 9_000_000m, 9_500_000m], shown.Phases.Select(phase => phase.Price));
        Assert.Equal([60m, 100m, 60m, 30m, 50m], shown.Phases.Select(phase => phase.Hours));
        Assert.Equal([20m, 40m], shown.Phases[0].Items.Select(item => item.Hours));
        Assert.Equal(["Descubrimiento", "Construcción", "Pruebas", "Salida a producción", "App móvil"], shown.Phases.Select(phase => phase.Name));
        Assert.Equal([false, false, false, false, true], shown.Phases.Select(phase => phase.Optional));
        Assert.Equal(["Talleres", "Levantamiento"], shown.Phases[0].Items.Select(item => item.Text));
        Assert.All(shown.Phases.SelectMany(phase => phase.Items), item => Assert.Null(item.Detail));
    }

    [Fact]
    public void CarriesTheMilestonesAndTotals()
    {
        var view = Build(Priced());

        Assert.Equal(
            ["Al aprobar", "Al entregar construcción", "Al cierre"], view.Milestones.Select(milestone => milestone.Name));
        Assert.Equal(["Approval", "PhaseDelivery", "Closing"], view.Milestones.Select(milestone => milestone.Trigger));
        Assert.Equal([null, "Construcción", null], view.Milestones.Select(milestone => milestone.PhaseName));
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], view.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([532_000m, 399_000m, 399_000m], view.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([27_732_000m, 20_799_000m, 20_799_000m], view.Milestones.Select(milestone => milestone.Total));
        Assert.Equal(
            (68_000_000m, 1_330_000m, 69_330_000m, 77_500_000m),
            (view.Totals.Base, view.Totals.Tax, view.Totals.Total, view.Totals.TotalWithOptional));
        Assert.Equal(("Portal de pacientes", "Verde Esencial S.A.S.", "Ferretería El Tornillo"), (view.ProjectName, view.CompanyName, view.CustomerName));
        Assert.Equal(("COP", "PerPhase", "Fixed"), (view.Currency, view.PricingMode, view.BillingMode));
        Assert.Equal(new DateOnly(2027, 1, 20), view.ValidUntil);
        Assert.Equal(("Supuestos del cliente", "Fuera del alcance: hosting"), (view.Assumptions, view.Exclusions));
        Assert.Equal(new ProjectClientViewSettingsDto(true, false), view.Settings);
        Assert.Equal(new ProjectClientSupportDto(0, null, 0m), view.Support);
    }
}
