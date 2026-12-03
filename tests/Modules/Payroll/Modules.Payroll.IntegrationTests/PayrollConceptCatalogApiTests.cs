using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollInputsApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// El catálogo de 43 conceptos de fábrica (spec 2026-12-02 «catálogo de conceptos listo de fábrica»): lo que ve una empresa nueva, los
/// nombres que ya no se pueden usar, los ocasionales y el propio homónimo, que sigue liquidando igual. Un homónimo no se puede crear por
/// la API (409), así que se siembra por el repositorio, como lo dejaría una empresa que lo creó antes de este cambio.
/// </summary>
public sealed class PayrollConceptCatalogApiTests : IClassFixture<PayrollApiFixture>
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly Guid Celular = Guid.Parse("00000000-0000-0000-0003-000000000006");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollConceptCatalogApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static Guid IdOf(SystemConceptKey key) => SystemConcepts.All.Single(concept => concept.Key == key).Id;

    private static string ConceptsUrl(Scene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/concepts";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<List<JsonElement>> ConceptsAsync(Scene scene) =>
        (await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/settings", Ct)))
        .GetProperty("concepts").EnumerateArray().ToList();

    private static async Task<JsonElement> EmployeeAsync(Scene scene) =>
        await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.EmployeeUrl(), Ct));

    private async Task<Guid> SeedOwnAsync(Scene scene, ConceptKind kind, string name, bool? constitutive, bool archived = false)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var now = DateTimeOffset.UtcNow;
        var concept = PayrollConcept.Create(
            PayrollConceptId.New(), scene.Tenant.Id, scene.Setup.Company.Id, kind, name, constitutive, null, now);
        if (archived)
        {
            concept.Archive(now);
        }

        scope.ServiceProvider.GetRequiredService<IPayrollConceptRepository>().Add(concept);
        await scope.ServiceProvider.GetRequiredService<IPayrollUnitOfWork>().SaveChangesAsync(Ct);
        return concept.Id.Value;
    }

    private static async Task<JsonElement> CaptureAsync(Scene scene, object[]? incomes = null, object[]? deductions = null) =>
        await OkAsync(await PutInputsAsync(
            scene, InputsBody(incomes: incomes, deductions: deductions), $"\"{await VersionOfAsync(scene)}\""));

    private static async Task<JsonElement> LiquidateAsync(Scene scene) => await OkAsync(await PostAsync(
        scene.Tenant.Payroll, $"{scene.Tenant.Url}/periods/{scene.PeriodId}/liquidate", $"\"{await VersionOfAsync(scene)}\"",
        new { confirmNoAbsences = true }));

    private static JsonElement Line(JsonElement employee, string code) =>
        employee.GetProperty("result").GetProperty("lines").EnumerateArray().Single(line => line.GetProperty("code").GetString() == code);

    private static async Task<List<string>> TemplateNamesAsync(Scene scene)
    {
        var response = await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{scene.PeriodId}/inputs/template", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(Ct);
        using var workbook = new XLWorkbook(stream);
        return workbook.Worksheet("Valores válidos").Column(1).CellsUsed().Skip(1).Select(cell => cell.GetString()).ToList();
    }

    // The employee of the scene is hired with the default document number.
    private static async Task ImportAsync(Scene scene, string concept, string amount)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(InputsImportColumns.DataSheetName);
        for (var column = 0; column < InputsImportColumns.Ordered.Count; column++)
        {
            sheet.Cell(1, column + 1).Value = InputsImportColumns.Ordered[column];
        }

        var row = new Dictionary<string, string>
        {
            [InputsImportColumns.DocumentNumber] = "1020304050",
            [InputsImportColumns.Concept] = concept,
            [InputsImportColumns.Amount] = amount,
        };
        for (var column = 0; column < InputsImportColumns.Ordered.Count; column++)
        {
            if (row.TryGetValue(InputsImportColumns.Ordered[column], out var value))
            {
                sheet.Cell(2, column + 1).Value = value;
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(stream.ToArray());
        file.Headers.ContentType = new(ExcelContentType);
        form.Add(file, "file", "novedades.xlsx");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{scene.Tenant.Url}/periods/{scene.PeriodId}/inputs/import") { Content = form };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{await VersionOfAsync(scene)}\"");
        await OkAsync(await scene.Tenant.Payroll.SendAsync(request, Ct));
    }

    [Fact]
    public async Task ANewCompanyOffersTheFortyThreeInTheContractOrderWithoutCreatingAnything()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var concepts = await ConceptsAsync(scene);

        Assert.Equal(43, concepts.Count);
        Assert.Equal(SystemConcepts.All.Select(concept => concept.Id), concepts.Select(concept => concept.GetProperty("id").GetGuid()));
        Assert.Equal(SystemConcepts.All.Select(concept => concept.Name), concepts.Select(concept => concept.GetProperty("name").GetString()));
        Assert.Equal(
            SystemConcepts.All.Select(concept => concept.Key.ToString()), concepts.Select(concept => concept.GetProperty("systemKey").GetString()));
        Assert.All(concepts, concept => Assert.True(concept.GetProperty("system").GetBoolean()));
        Assert.All(concepts, concept => Assert.False(concept.GetProperty("archived").GetBoolean()));
        Assert.Equal(
            ["OccasionalBonus", "ProfitSharing", "ExtralegalBonuses", "OccasionalTravelAllowance"],
            concepts.Where(concept => concept.GetProperty("defaultOccasional").GetBoolean()).Select(concept => concept.GetProperty("systemKey").GetString()));
        // The twelve of today keep their id, position among their kind, key and name.
        Assert.Equal(Guid.Parse("00000000-0000-0000-0001-000000000001"), concepts[0].GetProperty("id").GetGuid());
        Assert.Equal("ExtraDay", concepts[0].GetProperty("systemKey").GetString());
        Assert.Equal("Otra deducción", concepts[32].GetProperty("name").GetString());
        Assert.Equal(43, (await TemplateNamesAsync(scene)).Count);
    }

    [Fact]
    public async Task ANewSystemNameIsTakenInItsKindAndANewIdIsReadOnly()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var payroll = scene.Tenant.Payroll;

        var loan = await payroll.PostAsJsonAsync(
            ConceptsUrl(scene), new { kind = "Deduction", name = " prestamo ", defaultSalaryConstitutive = (bool?)null, multiplier = (decimal?)null }, Ct);
        var bonus = await payroll.PostAsJsonAsync(
            ConceptsUrl(scene), new { kind = "Income", name = "AGUINALDO", defaultSalaryConstitutive = false, multiplier = (decimal?)null }, Ct);
        // The same name of another kind does not clash: «Aguinaldo» is an income of the system.
        var otherKind = await payroll.PostAsJsonAsync(
            ConceptsUrl(scene), new { kind = "Deduction", name = "Aguinaldo", defaultSalaryConstitutive = (bool?)null, multiplier = (decimal?)null }, Ct);
        var url = $"{ConceptsUrl(scene)}/{IdOf(SystemConceptKey.ChristmasBonus)}";
        var edit = await PutAsync(
            payroll, url, new { kind = "Income", name = "Aguinaldo nuevo", defaultSalaryConstitutive = false, multiplier = (decimal?)null }, "\"1\"");
        var archive = await payroll.PostAsync($"{url}/archive", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, loan.StatusCode);
        Assert.Equal("payroll.concept.name_taken", CodeOf(await JsonOfAsync(loan)));
        Assert.Equal(HttpStatusCode.Conflict, bonus.StatusCode);
        Assert.Equal("payroll.concept.name_taken", CodeOf(await JsonOfAsync(bonus)));
        Assert.Equal(HttpStatusCode.Created, otherKind.StatusCode);
        Assert.Equal((HttpStatusCode)422, edit.StatusCode);
        Assert.Equal("payroll.concept.system_readonly", CodeOf(await JsonOfAsync(edit)));
        Assert.Equal((HttpStatusCode)422, archive.StatusCode);
        Assert.Equal("payroll.concept.system_readonly", CodeOf(await JsonOfAsync(archive)));
    }

    [Fact]
    public async Task AnOccasionalSystemConceptCannotBeARecurring()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var url = $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/recurring-concepts";

        var response = await scene.Tenant.Payroll.PostAsJsonAsync(
            url,
            new { conceptId = IdOf(SystemConceptKey.ExtralegalBonuses), mode = "Fixed", amount = 10_000m, salaryConstitutive = false, cap = (decimal?)null },
            Ct);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        var problem = await JsonOfAsync(response);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.Equal("Un concepto ocasional no puede ser recurrente.", problem.GetProperty("errors").GetProperty("conceptId")[0].GetString());
    }

    [Fact]
    public async Task ANonSalaryAnOccasionalAndTheWithholdingLiquidateWithoutMovingTheIbc()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await CaptureAsync(scene);
        await LiquidateAsync(scene);
        var baseline = Line(await EmployeeAsync(scene), "ibc").GetProperty("amount").GetDecimal();
        var withholding = IdOf(SystemConceptKey.IncomeTaxWithholding);

        await CaptureAsync(
            scene,
            incomes:
            [
                new { conceptId = IdOf(SystemConceptKey.HealthAllowance), amount = 100_000m, salaryConstitutive = false },
                new { conceptId = IdOf(SystemConceptKey.OccasionalTravelAllowance), amount = 200_000m, salaryConstitutive = false, occasional = true },
            ],
            deductions: [new { conceptId = withholding, amount = 150_000m }]);
        await LiquidateAsync(scene);
        var employee = await EmployeeAsync(scene);

        Assert.Equal(baseline, Line(employee, "ibc").GetProperty("amount").GetDecimal());
        Assert.Equal(150_000m, Line(employee, $"deduction:{withholding}:0").GetProperty("amount").GetDecimal());
        Assert.Equal(300_000m, employee.GetProperty("result").GetProperty("summary").GetProperty("nonSalaryIncome").GetDecimal());
    }

    [Fact]
    public async Task AnOwnHomonymKeepsLiquidatingEditsAndSurvivesItsArchiveAndReactivation()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var own = await SeedOwnAsync(scene, ConceptKind.Deduction, "celular", null);

        var concepts = await ConceptsAsync(scene);
        Assert.Equal(43, concepts.Count);
        Assert.DoesNotContain(concepts, concept => concept.GetProperty("id").GetGuid() == Celular);
        Assert.Contains(concepts, concept => concept.GetProperty("id").GetGuid() == own && !concept.GetProperty("system").GetBoolean());
        Assert.Single(await TemplateNamesAsync(scene), name => name.Equals("celular", StringComparison.OrdinalIgnoreCase));

        // It captures and liquidates as any own concept.
        await CaptureAsync(scene, deductions: [new { conceptId = own, amount = 35_000m }]);
        await LiquidateAsync(scene);
        var first = Line(await EmployeeAsync(scene), $"deduction:{own}:0").GetProperty("amount").GetDecimal();
        Assert.Equal(35_000m, first);

        // D-2: editing without changing the name works, and so does changing only case and accents.
        var version = (await ConceptsAsync(scene)).Single(concept => concept.GetProperty("id").GetGuid() == own).GetProperty("version").GetInt64();
        var edited = await PutAsync(
            scene.Tenant.Payroll, $"{ConceptsUrl(scene)}/{own}",
            new { kind = "Deduction", name = "Celular", defaultSalaryConstitutive = (bool?)null, multiplier = (decimal?)null }, $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        // Archived: the system one is offered again, in the screen and in the Excel, and the saved line still liquidates the same.
        var archive = await scene.Tenant.Payroll.PostAsync($"{ConceptsUrl(scene)}/{own}/archive", null, Ct);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.Contains(await ConceptsAsync(scene), concept => concept.GetProperty("id").GetGuid() == Celular);
        Assert.Single(await TemplateNamesAsync(scene), name => name.Equals("celular", StringComparison.OrdinalIgnoreCase));
        await LiquidateAsync(scene);
        Assert.Equal(first, Line(await EmployeeAsync(scene), $"deduction:{own}:0").GetProperty("amount").GetDecimal());
        await ImportAsync(scene, "Celular", "20000");
        var imported = (await EmployeeAsync(scene)).GetProperty("inputs").GetProperty("deductions").EnumerateArray().ToList();
        Assert.Equal(Celular, Assert.Single(imported).GetProperty("conceptId").GetGuid());

        // Reactivated: allowed, and the system one stops being offered. The Excel goes back to the own one.
        var unarchive = await scene.Tenant.Payroll.PostAsync($"{ConceptsUrl(scene)}/{own}/unarchive", null, Ct);
        Assert.Equal(HttpStatusCode.OK, unarchive.StatusCode);
        Assert.DoesNotContain(await ConceptsAsync(scene), concept => concept.GetProperty("id").GetGuid() == Celular);
        // What was captured with the system one while the own one was archived still liquidates and can be saved again.
        await LiquidateAsync(scene);
        Assert.Equal(20_000m, Line(await EmployeeAsync(scene), $"deduction:{Celular}:0").GetProperty("amount").GetDecimal());
        await CaptureAsync(scene, deductions: [new { conceptId = Celular, amount = 21_000m }]);
        await LiquidateAsync(scene);
        Assert.Equal(21_000m, Line(await EmployeeAsync(scene), $"deduction:{Celular}:0").GetProperty("amount").GetDecimal());
        await ImportAsync(scene, "CELULAR", "25000");
        imported = (await EmployeeAsync(scene)).GetProperty("inputs").GetProperty("deductions").EnumerateArray().ToList();
        Assert.Equal(own, Assert.Single(imported).GetProperty("conceptId").GetGuid());
        await LiquidateAsync(scene);
        Assert.Equal(25_000m, Line(await EmployeeAsync(scene), $"deduction:{own}:0").GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task AnOwnHomonymOfAnotherKindShowsBothAndWinsInTheExcel()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var own = await SeedOwnAsync(scene, ConceptKind.Income, "Celular", false);

        var concepts = await ConceptsAsync(scene);
        Assert.Equal(44, concepts.Count);
        Assert.Contains(concepts, concept => concept.GetProperty("id").GetGuid() == Celular);
        Assert.Contains(concepts, concept => concept.GetProperty("id").GetGuid() == own);
        Assert.Single(await TemplateNamesAsync(scene), name => name.Equals("celular", StringComparison.OrdinalIgnoreCase));

        await ImportAsync(scene, "Celular", "15000");

        var incomes = (await EmployeeAsync(scene)).GetProperty("inputs").GetProperty("incomes").EnumerateArray().ToList();
        Assert.Equal(own, Assert.Single(incomes).GetProperty("conceptId").GetGuid());
        // The system deduction is still captured by the screen, by its id.
        await CaptureAsync(scene, deductions: [new { conceptId = Celular, amount = 5_000m }]);
        await LiquidateAsync(scene);
        Assert.Equal(5_000m, Line(await EmployeeAsync(scene), $"deduction:{Celular}:0").GetProperty("amount").GetDecimal());
    }
}
