using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El precio del líder, su vista previa y «lista para enviar» por HTTP (spec 2026-12-15 de precio), contra Postgres real: el caso del
/// prototipo (CA-1 a CA-5) con los montos de la tarjeta escritos a mano. Cada prueba prende <c>projects</c> en su propio tenant (la de
/// la tarifa cambia la de Configuración, que es de todo el tenant). Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectPricingApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    // CA-1: el caso del prototipo. Total 68.000.000, con opcional 77.500.000, gravado 7.000.000, exento 61.000.000, IVA 1.330.000 y
    // con IVA 69.330.000; las fases traen precio y sugerido, y los ítems sin valor lo reciben repartido.
    [Fact]
    public async Task SavingTheCanvasPlanReturnsItsTotals()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;

        using var response = await PutPricingAsync(
            setup, quotation, prototype.PricingBody(prototype.FortyThirtyThirty()), "projects_quotation_pricing_saved.json");

        var saved = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal($"\"{quotation.Version + 1}\"", response.Headers.ETag?.Tag);
        Assert.Equal(quotation.Version + 1, saved.Version);
        var totals = saved.Pricing!.Totals;
        Assert.Equal(
            (68_000_000m, 7_000_000m, 61_000_000m, 1_330_000m, 69_330_000m, 77_500_000m),
            (totals.Base, totals.TaxableBase, totals.ExemptBase, totals.Tax, totals.Total, totals.TotalWithOptional));
        Assert.Equal(("PerPhase", "Fixed", "COP"), (saved.Pricing.PricingMode, saved.Pricing.BillingMode, saved.Pricing.PricesCurrency));
        var phases = saved.Pricing.Phases.ToDictionary(phase => phase.PhaseId);
        Assert.Equal(31_000_000m, phases[prototype.Build].Price);
        Assert.Equal(12_000_000m, phases[prototype.Build].Suggested);
        Assert.Equal(7_200_000m, phases[prototype.Discovery].Suggested);
        Assert.True(phases[prototype.Mobile].Optional);
        var items = saved.Pricing.Items.ToDictionary(item => item.ItemId);
        Assert.Equal(31_000_000m, items[prototype.Modules].Value);
        Assert.Equal(16_000_000m, items[prototype.TestPlan].Value);
        Assert.Equal(9_500_000m, items[prototype.App].Value);
        Assert.Equal(4_000_000m, items[prototype.Workshops].Value);
        Assert.Equal(prototype.ImplantationType, items[prototype.Workshops].ServiceTypeId);
        Assert.Equal((100m, 12_000_000m), (items[prototype.Modules].Hours, items[prototype.Modules].Suggested));

        // El documento: una línea por variante, antes de IVA, con el IVA que el catálogo dice (sólo el servicio gravado).
        var stored = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal((68_000_000m, 1_330_000m, 69_330_000m), (stored.Subtotal, stored.TaxAmount, stored.Total));
        Guid[] variants = [prototype.DevelopmentVariant, prototype.ImplantationVariant];
        Assert.Equal(variants.Order(), stored.Items.Select(item => item.VariantId).Order());
        Assert.Equal(quotation.Version + 1, stored.Version);
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version + 1, (await ReadAsync(fetched, HttpStatusCode.OK)).Version);
        Assert.Contains("quotation.project.pricing_saved", await AuditActionsOfAsync(setup.Factory, quotation.Id));
        // Guardar el precio no deja fila de historial (D-12): se guarda mientras se trabaja.
        Assert.Equal(["Created", "ScopeSubmitted"], await HistoryOfAsync(setup.Factory, quotation.Id));
    }

    // CA-2: 40/30/30 sobre el total antes de IVA; el IVA de cada hito sale de lo que falta por asignar.
    [Fact]
    public async Task FortyThirtyThirtyCarriesTheVatOfEachMilestone()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);

        var saved = await SavePricingAsync(setup, quotation, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty()));

        var milestones = saved.Pricing!.Milestones;
        Assert.Equal(["Al aprobar", "Al entregar construcción", "Al cierre"], milestones.Select(milestone => milestone.Name));
        Assert.Equal(["Approval", "PhaseDelivery", "Closing"], milestones.Select(milestone => milestone.Trigger));
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], milestones.Select(milestone => milestone.Base));
        Assert.Equal([532_000m, 399_000m, 399_000m], milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([2_800_000m, 2_100_000m, 2_100_000m], milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([24_400_000m, 18_300_000m, 18_300_000m], milestones.Select(milestone => milestone.ExemptBase));
        Assert.Null(saved.Pricing.Support.Milestone);
    }

    // CA-3: la fase 1 por 12.000.000 y el resto al 82,35 %: el IVA de los dos suma el del documento, no 1.855.294.
    [Fact]
    public async Task APhaseAmountAndTheRestByPercent()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;
        object[] milestones =
        [
            ProjectPrototype.Milestone("Entrega de descubrimiento", "PhaseDelivery", prototype.Discovery, "Amount", 12_000_000m),
            ProjectPrototype.Milestone("Al cierre", "Closing", null, "Percent", 82.35m),
        ];

        using var response = await PutPricingAsync(
            setup, quotation, prototype.PricingBody(milestones), "projects_quotation_pricing_phase_amount_and_percent.json");

        var saved = await ReadAsync(response, HttpStatusCode.OK);
        var rows = saved.Pricing!.Milestones;
        Assert.Equal([12_000_000m, 56_000_000m], rows.Select(milestone => milestone.Base));
        Assert.Equal([760_000m, 570_000m], rows.Select(milestone => milestone.TaxAmount));
        Assert.Equal(1_330_000m, saved.Pricing.Totals.Tax);
    }

    // CA-4: la vista previa da lo mismo que el guardado que le sigue, campo a campo, y no escribe nada.
    [Fact]
    public async Task ThePreviewEqualsTheSave()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var body = setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty());

        using var previewResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/pricing/preview",
            body,
            "projects_quotation_pricing_preview.json");

        var preview = await JsonOfAsync(previewResponse, HttpStatusCode.OK);
        using var afterPreview = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        var unchanged = await ReadAsync(afterPreview, HttpStatusCode.OK);
        Assert.Equal(quotation.Version, unchanged.Version);
        Assert.Null(unchanged.Pricing!.PricingMode);
        Assert.DoesNotContain("quotation.project.pricing_saved", await AuditActionsOfAsync(setup.Factory, quotation.Id));
        Assert.Empty((await StoredAsync(setup.Factory, quotation.Id)).Items);

        using var saveResponse = await PutPricingAsync(setup, quotation, body);
        var saved = await JsonOfAsync(saveResponse, HttpStatusCode.OK);
        Assert.Equal(preview.GetProperty("totals").GetRawText(), saved.GetProperty("pricing").GetProperty("totals").GetRawText());
        Assert.Equal(
            preview.GetRawText(),
            saved.GetProperty("pricing").GetRawText());
    }

    // Tarjeta 753: 900.000.000.000 caben, pero con el IVA del 19 % el total no. La vista previa y el guardado dan el mismo 422 y no
    // queda nada guardado. Con todo en un servicio gravado la que no cabe es la línea; repartido entre dos, cada línea cabe
    // (714.000.000.000 gravados y 300.000.000.000 exentos) y la que no cabe es la suma.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APriceThatDoesNotFitWithItsVatIs422InThePreviewAndTheSave(bool oneServiceType)
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;
        Guid[] others =
        [
            prototype.Workshops, prototype.Survey, prototype.TestPlan, prototype.Training, prototype.InitialSupport, prototype.App,
        ];
        object[] items =
        [
            new
            {
                id = prototype.Modules,
                serviceTypeId = (Guid?)prototype.ImplantationType,
                value = (decimal?)(oneServiceType ? 450_000_000_000m : 600_000_000_000m),
            },
            .. others.Select(id => new
            {
                id,
                serviceTypeId = oneServiceType ? (Guid?)prototype.ImplantationType : null,
                value = (decimal?)(oneServiceType ? 75_000_000_000m : 50_000_000_000m),
            }),
        ];
        var body = WithTerms(prototype.GlobalPricingBody(), ("globalPrice", 900_000_000_000m), ("items", items));
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";

        using var preview = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/pricing/preview", body);
        using var save = await PutPricingAsync(setup, quotation, body);

        await ProblemAsync(preview, HttpStatusCode.UnprocessableEntity, "quotation.quotation.total_too_large");
        await ProblemAsync(save, HttpStatusCode.UnprocessableEntity, "quotation.quotation.total_too_large");
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var unchanged = await ReadAsync(fetched, HttpStatusCode.OK);
        Assert.Equal(quotation.Version, unchanged.Version);
        Assert.Null(unchanged.Pricing!.PricingMode);
        Assert.Empty((await StoredAsync(setup.Factory, quotation.Id)).Items);
    }

    // CA-4: cambiar la tarifa en Configuración no mueve una cotización con precio guardado; una sin precio guardado sí la ve.
    [Fact]
    public async Task ARoleRateChangedInSettingsDoesNotMoveTheQuotation()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var priced = await InPricingAsync(setup);
        var unpriced = await InPricingAsync(setup);
        var pricedAfterSave = await SavePricingAsync(setup, priced, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty()));
        var before = pricedAfterSave.Pricing!;

        using var roles = await setup.Manager.PutAsJsonAsync(
            $"{ProjectsUrl(setup.TenantId)}/roles",
            new
            {
                roles = new[]
                {
                    new { id = setup.Prototype.Development, name = "Desarrollo", hourlyRate = 150_000m, archived = false },
                    new { id = setup.Prototype.Design, name = "Diseño", hourlyRate = 110_000m, archived = false },
                },
            },
            Ct);
        Assert.True(roles.IsSuccessStatusCode, await roles.Content.ReadAsStringAsync(Ct));

        using var pricedDetail = await SendAsync(
            setup.Manager,
            HttpMethod.Get,
            $"{QuotationsOf(setup.TenantId)}/{priced.Id}",
            evidence: "projects_quotation_pricing_rates_frozen.json");
        var after = (await ReadAsync(pricedDetail, HttpStatusCode.OK)).Pricing!;
        using var unpricedDetail = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{unpriced.Id}");
        var fresh = (await ReadAsync(unpricedDetail, HttpStatusCode.OK)).Pricing!;

        Assert.Equal(120_000m, after.Rates.Single(rate => rate.RoleId == setup.Prototype.Development).HourlyRate);
        Assert.Equal(before.Rates, after.Rates);
        Assert.Equal(before.SuggestedTotal, after.SuggestedTotal);
        Assert.Equal(before.Items.Select(item => item.Suggested), after.Items.Select(item => item.Suggested));
        Assert.Equal(150_000m, fresh.Rates.Single(rate => rate.RoleId == setup.Prototype.Development).HourlyRate);
        Assert.Equal(300m * 150_000m, fresh.SuggestedTotal);
    }

    // Tarjeta 713 (A-1, A-2, A-5): la cotización en dólares sugiere con la tarifa en dólares del rol (35 por hora), un rol sin ella sale en 0 y marcado, y
    // lo ya guardado no cambia. La moneda de la empresa es pesos: el adaptador lee las tarifas de Proyectos y no mezcla una con otra.
    [Fact]
    public async Task ADollarQuotationSuggestsWithTheDollarRateAndMarksARoleWithoutOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var updated = await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE quotations.quotations SET currency = 'USD' WHERE id = {quotation.Id}", Ct);
            Assert.Equal(1, updated);
        }

        async Task PutRolesAsync(object[] roles)
        {
            using var response = await setup.Manager.PutAsJsonAsync($"{ProjectsUrl(setup.TenantId)}/roles", new { roles }, Ct);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        async Task<ProjectPlanPricingDto> PricingAsync()
        {
            using var detail = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
            return (await ReadAsync(detail, HttpStatusCode.OK)).Pricing!;
        }

        await PutRolesAsync(
        [
            new { id = setup.Prototype.Development, name = "Desarrollo", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 120_000m }, new { currency = "USD", hourlyRate = 35m } } },
            new { id = setup.Prototype.Design, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 110_000m } } },
        ]);

        var withDollars = await PricingAsync();

        var development = withDollars.Rates.Single(rate => rate.RoleId == setup.Prototype.Development);
        Assert.Equal((35m, false), (development.HourlyRate, development.RateMissing));
        Assert.Equal(300m * 35m, withDollars.SuggestedTotal);
        Assert.DoesNotContain(withDollars.Rates, rate => rate.HourlyRate is 120_000m or 110_000m);

        // Un rol con horas y sin tarifa en dólares: 0 y marcado, nunca la de pesos.
        await PutRolesAsync(
        [
            new { id = setup.Prototype.Development, name = "Desarrollo", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 120_000m } } },
            new { id = setup.Prototype.Design, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 110_000m } } },
        ]);

        var without = await PricingAsync();

        var missing = without.Rates.Single(rate => rate.RoleId == setup.Prototype.Development);
        Assert.Equal((0m, 0m, true), (missing.HourlyRate, missing.Suggested, missing.RateMissing));
        Assert.Equal(0m, without.SuggestedTotal);
    }

    // Tarjeta 713: una tarifa en 0 que nadie configuró en la moneda del documento no se congela: 422 en la fila de la tarifa y no se guarda nada.
    [Fact]
    public async Task AZeroRateWithoutOneInTheDocumentCurrencyIs422OnThatRate()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var updated = await scope.ServiceProvider.GetRequiredService<QuotationsDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE quotations.quotations SET currency = 'USD' WHERE id = {quotation.Id}", Ct);
            Assert.Equal(1, updated);
        }

        using var response = await PutPricingAsync(
            setup, quotation, setup.Prototype.PricingBody(currency: "USD", developmentRate: 0m));

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        var errors = problem.GetProperty("errors");
        Assert.Equal(["rates[0].hourlyRate"], errors.EnumerateObject().Select(entry => entry.Name));
        Assert.Equal(
            "Escribe la tarifa de este rol en USD: la configuración no tiene una en esa moneda.",
            errors.GetProperty("rates[0].hourlyRate")[0].GetString());
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version, (await ReadAsync(fetched, HttpStatusCode.OK)).Version);
    }

    // CA-5: un plan que no cuadra marca `milestones` y no guarda nada.
    [Fact]
    public async Task AnUnbalancedPlanMarksMilestones()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        object[] milestones =
        [
            ProjectPrototype.Milestone("Al aprobar", "Approval", null, "Percent", 40m),
            ProjectPrototype.Milestone("Al entregar", "Closing", null, "Percent", 30m),
            ProjectPrototype.Milestone("Al cierre", "Closing", null, "Percent", 29m),
        ];

        using var response = await PutPricingAsync(
            setup, quotation, setup.Prototype.PricingBody(milestones), "projects_quotation_pricing_milestones_unbalanced.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["milestones"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version, (await ReadAsync(fetched, HttpStatusCode.OK)).Version);
        Assert.Empty((await StoredAsync(setup.Factory, quotation.Id)).Items);
    }

    // CA-5: precios en otra moneda marcan `pricesCurrency`; no se convierten ni se guardan.
    [Fact]
    public async Task PricesInAnotherCurrencyMarkPricesCurrency()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var usd = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId, "USD");

        using var response = await PutPricingAsync(
            setup,
            quotation,
            setup.Prototype.PricingBody(billingAccount: AccountOf(usd), currency: "COP"),
            "projects_quotation_pricing_prices_currency.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["pricesCurrency"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        var detail = await ReadAsync(fetched, HttpStatusCode.OK);
        Assert.Equal(quotation.Version, detail.Version);
        Assert.Equal("COP", detail.Pricing!.PricesCurrency);
        Assert.Null(detail.Pricing.BillingAccount);
    }

    [Fact]
    public async Task PricesInTheCurrencyOfTheAccountChangeTheDocumentCurrency()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var usd = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId, "USD");

        var saved = await SavePricingAsync(
            setup, quotation, setup.Prototype.PricingBody(billingAccount: AccountOf(usd), currency: "USD"));

        Assert.Equal("USD", saved.Pricing!.PricesCurrency);
        Assert.Equal(usd.CompanyId, saved.Pricing.BillingAccount!.CompanyId);
        // En dólares el IVA no se discrimina: el total es la base.
        Assert.Equal((68_000_000m, 0m, 68_000_000m), (saved.Pricing.Totals.Base, saved.Pricing.Totals.Tax, saved.Pricing.Totals.Total));
        var stored = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal(("USD", 68_000_000m, 0m), (stored.Currency, stored.Subtotal, stored.TaxAmount));
    }

    [Fact]
    public async Task AnUnavailableServiceTypeIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        using var archived = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{ProjectsUrl(setup.TenantId)}/service-types/{setup.Prototype.ImplantationType}/archive");
        Assert.True(archived.IsSuccessStatusCode, await archived.Content.ReadAsStringAsync(Ct));

        using var response = await PutPricingAsync(
            setup, quotation, setup.Prototype.PricingBody(), "projects_quotation_pricing_service_type_invalid.json");

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.service_type_invalid");
        Assert.Equal(
            ["items[0].serviceTypeId", "items[4].serviceTypeId"],
            problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Empty((await StoredAsync(setup.Factory, quotation.Id)).Items);
    }

    [Fact]
    public async Task PricingInEstimationIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup, submit: false);

        using var response = await PutPricingAsync(
            setup, quotation, setup.Prototype.PricingBody(), "projects_quotation_pricing_in_estimation.json");

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        using var preview = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/pricing/preview",
            setup.Prototype.PricingBody());
        await ProblemAsync(preview, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
    }

    // Quien sólo lee (el estimador) no precia ni por la vista previa ni dejando «lista»; otro tenant tampoco; el If-Match es obligatorio.
    [Fact]
    public async Task TheEstimatorCannotPrice()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";
        var body = setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty());

        using var forbidden = await PutPricingAsync(
            setup, quotation, body, "projects_quotation_pricing_estimator_forbidden.json", setup.Estimator);
        using var preview = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/pricing/preview", body);
        using var ready = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/ready", ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));
        var (otherTenantId, otherUserId, otherManager) = await RegisterTenantAsync(setup.Factory, ProjectManagerPermissions);
        using var ___ = otherManager;
        using var elsewhere = await PutPricingAsync(setup, quotation, body, client: otherManager);

        // La política de la ruta frena a quien no tiene `projects.manage`; el handler revalida el tenant de quien sí lo tiene (403, nunca 404).
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, ready.StatusCode);
        using var viewRead = await SendAsync(setup.Estimator, HttpMethod.Get, $"{url}/client-view");
        using var viewWrite = await SendAsync(
            setup.Estimator, HttpMethod.Put, $"{url}/client-view", new { showPhasePrices = true, showHours = true },
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.Forbidden, viewRead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewWrite.StatusCode);
        using var pdf = await SendAsync(setup.Estimator, HttpMethod.Post, $"{url}/pdf");
        Assert.Equal(HttpStatusCode.Forbidden, pdf.StatusCode);
        await ProblemAsync(elsewhere, HttpStatusCode.Forbidden, "authorization.denied");
        Assert.NotEqual(setup.TenantId, otherTenantId);
        Assert.NotEqual(Guid.Empty, otherUserId);
        using var withoutIfMatch = await SendAsync(setup.Manager, HttpMethod.Put, $"{url}/pricing", body);
        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutIfMatch.StatusCode);
        using var stale = await SendAsync(setup.Manager, HttpMethod.Put, $"{url}/pricing", body, ifMatch: (quotation.Version - 1).ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Empty((await StoredAsync(setup.Factory, quotation.Id)).Items);
    }

    // Una empresa que no cobra IVA: la tasa efectiva es 0 y la línea vale su base.
    [Fact]
    public async Task ACompanyWithoutVatChargesNoVat()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var cityId = await EnsureCityIdAsync(setup.Manager);
        const string bank = "Bancolombia";
        var account = $"{Random.Shared.Next(100000000, 999999999)}";
        using var created = await setup.Manager.PostAsJsonAsync(
            $"/api/v1/tenants/{setup.TenantId}/companies",
            new
            {
                name = "Régimen Simple S.A.S.",
                bankAccounts = new[] { new { bankName = bank, accountNumber = account, currency = "COP" } },
                taxId = "901.555.444-2",
                country = "CO",
                documentType = "NIT",
                cityId,
                chargesVat = false,
            },
            Ct);
        var companyText = await created.Content.ReadAsStringAsync(Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, companyText);
        var companyId = JsonDocument.Parse(companyText).RootElement.GetProperty("id").GetGuid();

        var saved = await SavePricingAsync(
            setup,
            quotation,
            setup.Prototype.PricingBody(billingAccount: new { companyId, bankName = bank, accountNumber = account, currency = "COP" }));

        Assert.Equal((0m, 68_000_000m), (saved.Pricing!.Totals.Tax, saved.Pricing.Totals.Total));
        Assert.Equal((68_000_000m, 0m, 0m), (saved.Pricing.Totals.Base, saved.Pricing.Totals.TaxableBase, saved.Pricing.Totals.Tax));
        var stored = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal((68_000_000m, 0m), (stored.Subtotal, stored.TaxAmount));
        Assert.Equal(7_000_000m, stored.Items.Single(item => item.VariantId == setup.Prototype.ImplantationVariant).Subtotal);
    }

    // CA-2 de la rebanada 2 sigue en pie: con precio guardado, quien sólo lee recibe `pricing: null` y ningún nombre de propiedad de
    // dinero.
    [Fact]
    public async Task WithOnlyReadThePricingStaysNull()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        await SavePricingAsync(setup, quotation, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty()));

        using var detailResponse = await SendAsync(setup.Estimator, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        using var listResponse = await SendAsync(setup.Estimator, HttpMethod.Get, QuotationsOf(setup.TenantId));

        var detail = await JsonOfAsync(detailResponse, HttpStatusCode.OK);
        var list = await JsonOfAsync(listResponse, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("pricing").ValueKind);
        var rows = list.GetProperty("items").EnumerateArray().ToList();
        // La fila trae `total` siempre, nulo sin projects.manage (spec 777): es el único nombre exceptuado, y sólo en la fila.
        Assert.All(rows, row => Assert.Equal(JsonValueKind.Null, row.GetProperty("total").ValueKind));
        var rowNames = rows
            .SelectMany(row => row.EnumerateObject())
            .Where(property => property.Name != "total")
            .SelectMany(property => PropertyNamesDeep(property.Value).Prepend(property.Name));
        Assert.DoesNotContain(
            // De la lista, las filas: su página trae `total`, que cuenta cotizaciones y no dinero.
            PropertyNamesDeep(detail).Concat(rowNames),
            name => PricingWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        var raw = detail.GetRawText() + list.GetRawText();
        foreach (var amount in new[] { "68000000", "31000000", "27200000", "120000" })
        {
            Assert.DoesNotContain(amount, raw, StringComparison.Ordinal);
        }
    }

    // «Lista para enviar» con huecos: el 422 nombra qué falta, con la misma lista que el detalle trae en `missing[]`.
    [Fact]
    public async Task ReadyNamesWhatIsMissing()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var saved = await SavePricingAsync(setup, quotation, setup.Prototype.PricingBody());
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/ready", evidence: "projects_quotation_ready_incomplete.json", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.pricing_incomplete");
        var missing = problem.GetProperty("missing").EnumerateArray().Select(gap => gap.GetProperty("code").GetString()).ToList();
        Assert.Equal(["BillingAccountMissing", "ValidUntilMissing", "MilestonesMissing"], missing);
        Assert.Equal(
            missing,
            saved.Missing.Select(gap => gap.Code));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await ReadAsync(fetched, HttpStatusCode.OK);
        Assert.Equal((saved.Version, "Pricing"), (detail.Version, detail.Stage));
        Assert.Contains("MarkReady", detail.AllowedActions);
    }

    [Fact]
    public async Task ACompletePlanGoesReady()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var saved = await SavePricingAsync(
            setup,
            quotation,
            setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)));
        Assert.Empty(saved.Missing);
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";

        using var response = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/ready", evidence: "projects_quotation_ready.json", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));

        var ready = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal(("Ready", "Draft", saved.Version + 1), (ready.Stage, ready.Status, ready.Version));
        Assert.Contains("ExportPdf", ready.AllowedActions);
        Assert.DoesNotContain("MarkReady", ready.AllowedActions);
        Assert.Contains("SavePricing", ready.AllowedActions);
        Assert.Empty(ready.Missing);
        Assert.Equal(69_330_000m, ready.Pricing!.Totals.Total);
        Assert.Equal(InDays(30), ready.Pricing.ValidUntil!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Assert.Equal(company.CompanyId, ready.Pricing.BillingAccount!.CompanyId);
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady"], await HistoryOfAsync(setup.Factory, quotation.Id));
        Assert.Contains("quotation.project.marked_ready", await AuditActionsOfAsync(setup.Factory, quotation.Id));
        var stored = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal((68_000_000m, 1_330_000m), (stored.Subtotal, stored.TaxAmount));
    }

    // «Lista» revalida el plan de pagos: tras devolver a estimación y quitar la fase que un hito nombra, el plan ya no cuadra y el 422
    // lo dice con el valor nuevo de `missing[]`, el mismo que el detalle trae para dejarla lista.
    [Fact]
    public async Task ReadyRejectsAPaymentPlanThatNoLongerFitsTheScope()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        object[] milestones =
        [
            ProjectPrototype.Milestone("Entrega de descubrimiento", "PhaseDelivery", prototype.Discovery, "Amount", 12_000_000m),
            ProjectPrototype.Milestone("Al cierre", "Closing", null, "Amount", 56_000_000m),
        ];
        var saved = await SavePricingAsync(setup, quotation, prototype.PricingBody(milestones, AccountOf(company), InDays(30)));
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";
        using var readied = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/ready", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        var ready = await ReadAsync(readied, HttpStatusCode.OK);
        using var returned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", new { note = "Se quita el descubrimiento" }, ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        var estimating = await ReadAsync(returned, HttpStatusCode.OK);
        using var rescoped = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{url}/scope", prototype.ScopeBody(withoutDiscovery: true), ifMatch: estimating.Version.ToString(CultureInfo.InvariantCulture));
        var scoped = await ReadAsync(rescoped, HttpStatusCode.OK);
        using var submitted = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: scoped.Version.ToString(CultureInfo.InvariantCulture));
        var pricing = await ReadAsync(submitted, HttpStatusCode.OK);
        var rowBefore = await StoredAsync(setup.Factory, quotation.Id);

        using var response = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{url}/ready",
            evidence: "projects_quotation_ready_milestones_invalid.json",
            ifMatch: pricing.Version.ToString(CultureInfo.InvariantCulture));

        var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.pricing_incomplete");
        Assert.Equal(["MilestonesInvalid"], problem.GetProperty("missing").EnumerateArray().Select(gap => gap.GetProperty("code").GetString()));
        Assert.Equal(["MilestonesInvalid"], pricing.Missing.Select(gap => gap.Code));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await ReadAsync(fetched, HttpStatusCode.OK);
        Assert.Equal((pricing.Version, "Pricing"), (detail.Version, detail.Stage));
        Assert.Equal(["MilestonesInvalid"], detail.Missing.Select(gap => gap.Code));
        var rowAfter = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal((rowBefore.Version, rowBefore.Items.Count, rowBefore.Subtotal), (rowAfter.Version, rowAfter.Items.Count, rowAfter.Subtotal));
    }

    // D-13: una vigencia anterior a hoy en la zona del tenant marca `validUntil` y no guarda nada; la de hoy sí se guarda.
    [Fact]
    public async Task AValidUntilBeforeTodayInTheTenantZoneMarksValidUntil()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;

        using var yesterday = await PutPricingAsync(
            setup, quotation, prototype.PricingBody(prototype.FortyThirtyThirty(), validUntil: InDays(-1)));

        var problem = await ProblemAsync(yesterday, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["validUntil"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        using var fetched = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version, (await ReadAsync(fetched, HttpStatusCode.OK)).Version);
        Assert.Empty((await StoredAsync(setup.Factory, quotation.Id)).Items);

        var today = await SavePricingAsync(setup, quotation, prototype.PricingBody(prototype.FortyThirtyThirty(), validUntil: InDays(0)));

        Assert.Equal(InDays(0), today.Pricing!.ValidUntil!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    // Con el módulo `projects` apagado, todas las rutas del precio responden 403 `tenancy.module_not_enabled` y no cambian nada.
    [Fact]
    public async Task EveryPricingRouteWithTheModuleOffIs403ModuleNotEnabled()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var saved = await SavePricingAsync(
            setup, quotation, setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)));
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";
        var version = saved.Version.ToString(CultureInfo.InvariantCulture);
        var body = setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30));
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Projects);

        using var save = await SendAsync(setup.Manager, HttpMethod.Put, $"{url}/pricing", body, ifMatch: version);
        using var preview = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/pricing/preview", body);
        using var ready = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/ready", ifMatch: version);
        using var viewRead = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/client-view");
        using var viewWrite = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{url}/client-view", new { showPhasePrices = true, showHours = true }, ifMatch: version);
        using var pdf = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/pdf");
        using var billingOptions = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/billing-options");

        foreach (var response in new[] { save, preview, ready, viewRead, viewWrite, pdf, billingOptions })
        {
            await ProblemAsync(response, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
        }

        var stored = await StoredAsync(setup.Factory, quotation.Id);
        Assert.Equal(saved.Version, stored.Version);
        Assert.Equal(ProjectQuotationStage.Pricing, stored.ProjectStage);
    }

    // La modalidad `Global`: el precio de todo el alcance y los hitos se reparten sobre él, sin precio por fase.
    [Fact]
    public async Task AGlobalPriceSplitsTheMilestonesOverTheWholeScope()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;
        object[] milestones =
        [
            ProjectPrototype.Milestone("Al aprobar", "Approval", null, "Percent", 50m),
            ProjectPrototype.Milestone("Al cierre", "Closing", null, "Percent", 50m),
        ];

        var saved = await SavePricingAsync(setup, quotation, prototype.GlobalPricingBody(milestones));

        var pricing = saved.Pricing!;
        Assert.Equal(("Global", 77_500_000m), (pricing.PricingMode, pricing.GlobalPrice));
        Assert.All(pricing.Phases, phase => Assert.Null(phase.Price));
        Assert.Equal(
            (77_500_000m, 7_000_000m, 70_500_000m, 1_330_000m, 78_830_000m, 77_500_000m),
            (pricing.Totals.Base, pricing.Totals.TaxableBase, pricing.Totals.ExemptBase, pricing.Totals.Tax, pricing.Totals.Total, pricing.Totals.TotalWithOptional));
        Assert.Equal([38_750_000m, 38_750_000m], pricing.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([3_500_000m, 3_500_000m], pricing.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([665_000m, 665_000m], pricing.Milestones.Select(milestone => milestone.TaxAmount));
    }

    // El cobro por lo ejecutado: sólo cabe un anticipo, que cobra su parte con su IVA; el documento sigue siendo el del caso 1.
    [Fact]
    public async Task ExecutedBillingChargesOnlyTheAdvance()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var prototype = setup.Prototype;
        object[] advance = [ProjectPrototype.Milestone("Anticipo", "Approval", null, "Percent", 20m)];
        object[] two =
        [
            ProjectPrototype.Milestone("Anticipo", "Approval", null, "Percent", 20m),
            ProjectPrototype.Milestone("Cierre", "Closing", null, "Percent", 10m),
        ];

        using var rejected = await PutPricingAsync(
            setup, quotation, prototype.PricingBody(two, billing: ProjectBillingModeBody.Executed));
        var problem = await ProblemAsync(rejected, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["milestones"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        var saved = await SavePricingAsync(setup, quotation, prototype.PricingBody(advance, billing: ProjectBillingModeBody.Executed));

        var pricing = saved.Pricing!;
        Assert.Equal("Executed", pricing.BillingMode);
        var milestone = Assert.Single(pricing.Milestones);
        Assert.Equal((13_600_000m, 1_400_000m, 266_000m), (milestone.Base, milestone.TaxableBase, milestone.TaxAmount));
        Assert.Equal((68_000_000m, 1_330_000m), (pricing.Totals.Base, pricing.Totals.Tax));
    }

    // Devolver a estimación no pierde el precio guardado, y volver a pasar a precio lo encuentra.
    [Fact]
    public async Task ReturningFromReadyKeepsThePricing()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var saved = await SavePricingAsync(
            setup,
            quotation,
            setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)));
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}";
        using var readied = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/ready", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        var ready = await ReadAsync(readied, HttpStatusCode.OK);

        using var returned = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/return-to-estimation", new { note = "Falta un ítem" }, ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        var estimating = await ReadAsync(returned, HttpStatusCode.OK);
        using var submitted = await SendAsync(setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: estimating.Version.ToString(CultureInfo.InvariantCulture));
        var pricing = await ReadAsync(submitted, HttpStatusCode.OK);

        Assert.Equal(("Estimating", "Pricing"), (estimating.Stage, pricing.Stage));
        Assert.Equal(68_000_000m, pricing.Pricing!.Totals.Base);
        Assert.Equal(120_000m, pricing.Pricing.Rates.Single(rate => rate.RoleId == setup.Prototype.Development).HourlyRate);
        Assert.Empty(pricing.Missing);
    }
}
