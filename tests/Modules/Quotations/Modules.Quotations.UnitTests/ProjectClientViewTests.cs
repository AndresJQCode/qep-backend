using System.Text.Json;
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
    private readonly ProjectPricingFixtures _prices = new();

    private Quotation Priced(ProjectClientViewSettings? view = null) => _prices.PricedQuotation(view);

    private static ProjectClientViewDto Build(Quotation quotation) => ProjectPricingFixtures.ClientViewOf(quotation);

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
        var json = JsonSerializer.Serialize(Build(Priced(new ProjectClientViewSettings(true, true, true))), JsonSerializerOptions.Web);

        var names = PropertyNamesDeep(JsonDocument.Parse(json).RootElement).ToList();

        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, name => Forbidden.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(ProjectPricingFixtures.ClientRequest, json, StringComparison.Ordinal);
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
        Assert.Equal(new ProjectClientViewSettingsDto(true, false, false), view.Settings);
        Assert.Equal(new ProjectClientSupportDto(0, null, 0m), view.Support);
    }

    // Spec 798: las duraciones del prototipo. La opcional (App móvil, 20 días) no suma sin aceptarla: 10 + 30 + 15 + 5 = 60.
    private static ProjectClientViewSettings WithSchedule { get; } = new(true, false, ShowSchedule: true);

    [Fact]
    public void ShowsTheDurationOfEachPhaseAndTheTotal()
    {
        var view = Build(_prices.PricedQuotation(WithSchedule, durations: ProjectPricingFixtures.PrototypeDurations));

        Assert.Equal(ProjectPricingFixtures.PrototypeDurations, view.Phases.Select(phase => phase.DurationBusinessDays));
        Assert.Equal(60, view.Totals.TotalBusinessDays);
        Assert.True(view.Settings.ShowSchedule);
    }

    [Fact]
    public void APhaseWithoutDurationLeavesNoTotal()
    {
        var view = Build(_prices.PricedQuotation(WithSchedule, durations: [10, 30, null, 5, 20]));

        Assert.Equal([10, 30, null, 5, 20], view.Phases.Select(phase => phase.DurationBusinessDays));
        Assert.Null(view.Totals.TotalBusinessDays);
    }

    [Fact]
    public void WithTheScheduleOffNoDurationTravels()
    {
        var quotation = _prices.PricedQuotation(durations: ProjectPricingFixtures.PrototypeDurations);
        var json = JsonSerializer.Serialize(Build(quotation), JsonSerializerOptions.Web);

        var durations = PropertiesNamed(JsonDocument.Parse(json).RootElement, "durationBusinessDays", "totalBusinessDays").ToList();

        Assert.Equal(6, durations.Count);
        Assert.All(durations, value => Assert.Equal(JsonValueKind.Null, value.ValueKind));
    }

    [Theory]
    [InlineData(true, 80)]
    [InlineData(false, 60)]
    public void AnApprovedQuotationAddsTheAcceptedOptionalPhase(bool acceptsTheApp, int total)
    {
        var quotation = ProjectClientResponseTests.Sent(ProjectPricingFixtures.PrototypeDurations, WithSchedule);
        var app = quotation.ProjectPlan!.Scope.Phases[4].Id;
        quotation.ApproveProject(
            new DateOnly(2026, 12, 15), ProjectApprovalChannel.Phone,
            acceptsTheApp ? new HashSet<Guid> { app } : [], new MemberId(Guid.CreateVersion7()),
            new DateTimeOffset(2026, 12, 15, 16, 0, 0, TimeSpan.Zero));

        Assert.Equal(total, Build(quotation).Totals.TotalBusinessDays);
    }

    private static IEnumerable<JsonElement> PropertiesNamed(JsonElement element, params string[] names) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property =>
            names.Contains(property.Name) ? [property.Value] : PropertiesNamed(property.Value, names)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(item => PropertiesNamed(item, names)),
        _ => [],
    };
}
