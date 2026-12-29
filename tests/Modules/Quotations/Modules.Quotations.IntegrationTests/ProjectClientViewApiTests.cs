using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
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

    // Spec 798: la duración sólo sale si el líder prende `showSchedule`; ausente conserva lo prendido.
    [Fact]
    public async Task TheScheduleIsInTheClientViewOnlyWhenTheLeadTurnsItOn()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await PublicProjectQuotationPreviewApiTests.ReadyWithDurationsAsync(setup, showSchedule: false);
        var url = $"{QuotationUrl(setup, quotation)}/client-view";

        async Task<JsonElement> ViewAsync(object? body, long? version = null)
        {
            using var response = body is null
                ? await SendAsync(setup.Manager, HttpMethod.Get, url)
                : await SendAsync(
                    setup.Manager, HttpMethod.Put, url, body, ifMatch: version!.Value.ToString(CultureInfo.InvariantCulture));
            return await JsonOfAsync(response, HttpStatusCode.OK);
        }

        static IEnumerable<int?> DurationsOf(JsonElement view) =>
            view.GetProperty("phases").EnumerateArray()
                .Select(phase => phase.GetProperty("durationBusinessDays"))
                .Select(value => value.ValueKind == JsonValueKind.Null ? (int?)null : value.GetInt32());

        var off = await ViewAsync(null);
        Assert.False(off.GetProperty("settings").GetProperty("showSchedule").GetBoolean());
        Assert.All(DurationsOf(off), days => Assert.Null(days));
        Assert.Equal(JsonValueKind.Null, off.GetProperty("totals").GetProperty("totalBusinessDays").ValueKind);

        var on = await ViewAsync(new { showPhasePrices = true, showHours = false, showSchedule = true }, quotation.Version);
        Assert.Equal([10, 30, 15, 5, 20], DurationsOf(on));
        Assert.Equal(60, on.GetProperty("totals").GetProperty("totalBusinessDays").GetInt32());

        var kept = await ViewAsync(new { showPhasePrices = true, showHours = true }, quotation.Version + 1);
        Assert.True(kept.GetProperty("settings").GetProperty("showSchedule").GetBoolean());
        Assert.Equal(60, kept.GetProperty("totals").GetProperty("totalBusinessDays").GetInt32());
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

    // CA-6: en `Ready`, el PDF lleva el plan —fases, hitos, soporte, supuestos y exclusiones— y ni tarifas, sugerido, comentarios ni lo
    // que pidió el cliente. Host propio con el borde de `qcode-pdf` falso y el renderizador real, para leer lo que viajaría.
    [Fact]
    public async Task APlanPrintsPhasesMilestonesSupportAndAssumptions()
    {
        await using var ready = await ReadyForExportAsync(
            showPhasePrices: null,
            support: setup => new { days = 30, price = (decimal?)2_000_000m, serviceTypeId = (Guid?)setup.Prototype.ImplantationType });
        var (setup, priced, handler, manager) = (ready.Setup, ready.Priced, ready.Handler, ready.Manager);

        using var response = await SendAsync(
            manager, HttpMethod.Post, $"{QuotationUrl(setup, priced)}/pdf", evidence: "projects_quotation_pdf_exported.json");

        var export = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.False(string.IsNullOrWhiteSpace(export.GetProperty("url").GetString()));
        Assert.Equal(1, handler.Calls);
        var data = handler.Last.Json().GetProperty("data");
        var plan = data.GetProperty("projectPlan");
        Assert.Equal(
            ["Descubrimiento", "Construcción", "Pruebas", "Salida a producción", "App móvil"],
            plan.GetProperty("phases").EnumerateArray().Select(phase => phase.GetProperty("name").GetString()));
        Assert.True(plan.GetProperty("phases")[4].GetProperty("optional").GetBoolean());
        Assert.Equal(
            ["Al aprobar", "Al entregar Construcción", "Al cierre"],
            plan.GetProperty("milestones").EnumerateArray().Select(milestone => milestone.GetProperty("when").GetString()));
        Assert.Equal(30, plan.GetProperty("support").GetProperty("days").GetInt32());
        Assert.Equal(2_000_000m, plan.GetProperty("support").GetProperty("price").GetDecimal());
        Assert.Equal("El cliente entrega los textos.", plan.GetProperty("assumptions").GetString());
        Assert.Equal("Sin hosting.", plan.GetProperty("exclusions").GetString());
        // Ni una propiedad de tarifas, sugerido, roles, estimadores ni comentarios, ni lo que pidió el cliente, en todo lo que viaja.
        AssertNothingForbidden(handler.Last.Json());
        // Una segunda exportación sin cambios no vuelve a renderizar: la versión no cambió.
        using var again = await SendAsync(manager, HttpMethod.Post, $"{QuotationUrl(setup, priced)}/pdf");
        await JsonOfAsync(again, HttpStatusCode.OK);
        Assert.Equal(1, handler.Calls);
    }

    // Tarjeta 554: con una variante por fase, la tabla de líneas deja deducir el precio de cada fase que la vista oculta. Con la vista
    // en `showPhasePrices: false` el PDF viaja sin líneas; la fase opcional conserva su precio y los totales y el plan de pagos siguen.
    // Host propio con el borde de `qcode-pdf` falso y el renderizador real: lee lo que viajaría al PDF.
    [Fact]
    public async Task APlanThatHidesPhasePricesSendsNoLinesToThePdf()
    {
        var data = await ExportedPdfDataAsync(showPhasePrices: false);

        Assert.False(data.GetProperty("showItems").GetBoolean());
        Assert.Equal(0, data.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(
            PropertyNamesDeep(data),
            name => name is "unitPrice" or "discountedUnitPrice" or "lineTotal");
        var phases = data.GetProperty("projectPlan").GetProperty("phases").EnumerateArray().ToList();
        Assert.Equal(
            [JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Number],
            phases.Select(phase => phase.GetProperty("price").ValueKind));
        Assert.Equal(9_500_000m, phases[4].GetProperty("price").GetDecimal());
        Assert.Equal(JsonValueKind.Number, data.GetProperty("total").ValueKind);
        Assert.Equal(3, data.GetProperty("projectPlan").GetProperty("milestones").GetArrayLength());
    }

    // El camino de siempre: con el precio por fase a la vista, las dos líneas del prototipo viajan con sus importes. «Implantación»
    // (19 %): 4.000.000 + 3.000.000 de base, 8.330.000 con IVA. «Desarrollo» (exento): el resto de las cuatro fases, 61.000.000.
    // Host propio con el borde de `qcode-pdf` falso y el renderizador real: lee lo que viajaría al PDF.
    [Fact]
    public async Task APlanThatShowsPhasePricesSendsItsLinesToThePdf()
    {
        var data = await ExportedPdfDataAsync(showPhasePrices: true);

        Assert.True(data.GetProperty("showItems").GetBoolean());
        Assert.Equal(
            [8_330_000m, 61_000_000m],
            data.GetProperty("items").EnumerateArray().Select(line => line.GetProperty("lineTotal").GetDecimal()).Order());
    }

    private static async Task<JsonElement> ExportedPdfDataAsync(bool showPhasePrices)
    {
        await using var ready = await ReadyForExportAsync(showPhasePrices, support: null);

        using var response = await SendAsync(ready.Manager, HttpMethod.Post, $"{QuotationUrl(ready.Setup, ready.Priced)}/pdf");

        await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(1, ready.Handler.Calls);
        return ready.Handler.Last.Json().GetProperty("data").Clone();
    }

    // El montaje común de las pruebas del PDF: cotización con plan en `Ready`, con un `showPhasePrices` opcional y un soporte
    // opcional, y un cliente del dueño con el borde de `qcode-pdf` falso listo para exportar.
    private static async Task<ReadyExport> ReadyForExportAsync(bool? showPhasePrices, Func<Setup, object>? support)
    {
        var database = await StartDatabaseAsync();
        QepApiFactory? seeding = null;
        WebApplicationFactory<Program>? host = null;
        Setup? setup = null;
        try
        {
            seeding = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
            var handler = QCodePdfStubHandler.Returning();
            host = QuotationPdfExportApiTests.WithRealQCodePdf(seeding, handler);
            setup = await ProjectPricingSupport.SetUpAsync(seeding);
            var quotation = await InPricingAsync(setup);
            var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
            var body = setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30), support: support?.Invoke(setup));
            var priced = await SavePricingAsync(setup, quotation, body);
            var version = priced.Version;
            if (showPhasePrices is { } show)
            {
                using var changed = await SendAsync(
                    setup.Manager,
                    HttpMethod.Put,
                    $"{QuotationUrl(setup, priced)}/client-view",
                    new { showPhasePrices = show, showHours = false },
                    ifMatch: version.ToString(CultureInfo.InvariantCulture));
                await ReadAsync(changed, HttpStatusCode.OK);
                version++;
            }

            using var ready = await SendAsync(
                setup.Manager,
                HttpMethod.Post,
                $"{QuotationUrl(setup, priced)}/ready",
                ifMatch: version.ToString(CultureInfo.InvariantCulture));
            await ReadAsync(ready, HttpStatusCode.OK);
            var ownerSubject = Guid.Parse(setup.Manager.DefaultRequestHeaders.GetValues("X-Subject-Id").Single());
            var manager = QuotationPdfExportApiTests.ClientFor(host, ownerSubject, setup.TenantId, ProjectManagerPermissions);
            return new ReadyExport(database, seeding, host, setup, priced, handler, manager);
        }
        catch
        {
            // Sin esto el cupo de la base no vuelve si el montaje lanza a mitad de camino.
            try
            {
                setup?.Estimator.Dispose();
                setup?.Manager.Dispose();
                host?.Dispose();
                seeding?.Dispose();
            }
            finally
            {
                await database.DisposeAsync();
            }

            throw;
        }
    }

    private sealed class ReadyExport(
        IAsyncDisposable database,
        IDisposable seeding,
        IDisposable host,
        Setup setup,
        ProjectQuotationDto priced,
        QCodePdfStubHandler handler,
        HttpClient manager) : IAsyncDisposable
    {
        public Setup Setup { get; } = setup;

        public ProjectQuotationDto Priced { get; } = priced;

        public QCodePdfStubHandler Handler { get; } = handler;

        public HttpClient Manager { get; } = manager;

        public async ValueTask DisposeAsync()
        {
            try
            {
                Manager.Dispose();
                Setup.Estimator.Dispose();
                Setup.Manager.Dispose();
                host.Dispose();
                seeding.Dispose();
            }
            finally
            {
                await database.DisposeAsync();
            }
        }
    }

    // Aprobación (spec 2026-12-15 de aprobación, §2 y CA-2): la vista del cliente y el PDF de una aprobada leen los hitos y totales
    // congelados, con el hito de la fase opcional aceptada, y esa fase ya no sale como opcional. Sin fase aceptada, nada cambia.
    [Fact]
    public async Task AnApprovedQuotationPrintsTheFrozenMilestonesWithTheAcceptedPhase()
    {
        await using var database = await StartDatabaseAsync();
        using var seeding = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var handler = QCodePdfStubHandler.Returning();
        using var host = QuotationPdfExportApiTests.WithRealQCodePdf(seeding, handler);
        var setup = await ProjectPricingSupport.SetUpAsync(seeding);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var ownerSubject = Guid.Parse(setup.Manager.DefaultRequestHeaders.GetValues("X-Subject-Id").Single());
        using var manager = QuotationPdfExportApiTests.ClientFor(host, ownerSubject, setup.TenantId, ProjectManagerPermissions);

        async Task<ProjectQuotationDto> ApprovedAsync(params Guid[] acceptedPhases)
        {
            var quotation = await InPricingAsync(setup);
            var priced = await SavePricingAsync(
                setup,
                quotation,
                setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)));
            using var ready = await SendAsync(
                setup.Manager,
                HttpMethod.Post,
                $"{QuotationUrl(setup, priced)}/ready",
                ifMatch: priced.Version.ToString(CultureInfo.InvariantCulture));
            var readied = await ReadAsync(ready, HttpStatusCode.OK);
            using var approve = await SendAsync(
                setup.Manager,
                HttpMethod.Post,
                $"{QuotationUrl(setup, readied)}/approve",
                new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = acceptedPhases },
                ifMatch: readied.Version.ToString(CultureInfo.InvariantCulture));
            return await ReadAsync(approve, HttpStatusCode.OK);
        }

        var withPhase = await ApprovedAsync(setup.Prototype.Mobile);
        using var viewResponse = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationUrl(setup, withPhase)}/client-view");
        var view = await JsonOfAsync(viewResponse, HttpStatusCode.OK);
        AssertNothingForbidden(view);
        Assert.Equal(
            ["Al aprobar", "Al entregar construcción", "Al cierre", "App móvil"],
            view.GetProperty("milestones").EnumerateArray().Select(milestone => milestone.GetProperty("name").GetString()));
        var totals = view.GetProperty("totals");
        Assert.Equal(
            (78_830_000m, 77_500_000m),
            (totals.GetProperty("total").GetDecimal(), totals.GetProperty("totalWithOptional").GetDecimal()));
        Assert.False(view.GetProperty("phases").EnumerateArray().Single(phase => phase.GetProperty("name").GetString() == "App móvil")
            .GetProperty("optional").GetBoolean());

        using var pdf = await SendAsync(manager, HttpMethod.Post, $"{QuotationUrl(setup, withPhase)}/pdf");
        await JsonOfAsync(pdf, HttpStatusCode.OK);
        var pdfData = handler.Last.Json().GetProperty("data");
        var plan = pdfData.GetProperty("projectPlan");
        var pdfMilestones = plan.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(
            ["Al aprobar", "Al entregar Construcción", "Al cierre", "Al entregar App móvil"],
            pdfMilestones.Select(milestone => milestone.GetProperty("when").GetString()));
        // Los cuatro hitos congelados con su base, IVA y total, y el total del documento: literales del ejemplo resuelto a mano de
        // ProjectPlanQuotationTests.AcceptingTheOptionalPhaseAddsItsOwnMilestone y de la vista del cliente de arriba. El render real
        // contra qcode-pdf queda como prueba manual del owner.
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m, 9_500_000m], pdfMilestones.Select(milestone => milestone.GetProperty("base").GetDecimal()));
        Assert.Equal([532_000m, 399_000m, 399_000m, 0m], pdfMilestones.Select(milestone => milestone.GetProperty("taxAmount").GetDecimal()));
        Assert.Equal(
            [27_732_000m, 20_799_000m, 20_799_000m, 9_500_000m],
            pdfMilestones.Select(milestone => milestone.GetProperty("total").GetDecimal()));
        Assert.Equal(78_830_000m, pdfData.GetProperty("total").GetDecimal());

        // Sin fase aceptada la vista no cambia: tres hitos, la opcional sigue opcional y el total es el de siempre.
        var without = await ApprovedAsync();
        using var plain = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationUrl(setup, without)}/client-view");
        var plainView = await JsonOfAsync(plain, HttpStatusCode.OK);
        Assert.Equal(3, plainView.GetProperty("milestones").GetArrayLength());
        Assert.Equal(69_330_000m, plainView.GetProperty("totals").GetProperty("total").GetDecimal());
        Assert.True(plainView.GetProperty("phases").EnumerateArray().Single(phase => phase.GetProperty("name").GetString() == "App móvil")
            .GetProperty("optional").GetBoolean());
    }

    [Fact]
    public async Task ThePdfNeedsReadyAndManage()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var url = $"{QuotationUrl(setup, quotation)}/pdf";

        using var early = await SendAsync(setup.Manager, HttpMethod.Post, url);
        using var forbidden = await SendAsync(
            setup.Estimator, HttpMethod.Post, url, evidence: "projects_quotation_pdf_reader_forbidden.json");

        await ProblemAsync(early, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
