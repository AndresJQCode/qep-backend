using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Modules.Hr.Application;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Dar de alta, uno a uno o importando el Excel, frente a la nómina congelada (spec 2026-12-13): un período <c>Approved</c> o <c>Closed</c> de la compañía del contrato
/// se pagó sin la persona, así que un contrato cuyos días lo alcanzan se rechaza. Reloj del harness: 2026-11-10, quincena
/// 2026-11-01..15; la escena trae dos empleados.
/// </summary>
public sealed class HireFrozenPayrollGuardApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Blocked = "hr.contract.used_by_payroll";
    private const string BlockedRow = "hr.import.row.contract_used_by_payroll";
    private const string ImportFileName = "planta.xlsx";
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public HireFrozenPayrollGuardApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static async Task ApproveAsync(Scene scene)
    {
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
        await TransitionAsync(scene, "approve");
    }

    private static async Task<HttpResponseMessage> HireResponseAsync(
        Scene scene, Dictionary<string, object?> body, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{scene.Tenant.HrBase}/employees")
        {
            Content = JsonContent.Create(body),
        };
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static Dictionary<string, object?> Body(
        Scene scene, string startDate, string documentNumber = "3003", string duration = "Indefinite", string? endDate = null) =>
        HireBody(scene.Setup, duration: duration, startDate: startDate, endDate: endDate, documentNumber: documentNumber);

    private static async Task AssertRejectedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal(Blocked, CodeOf(await JsonOfAsync(response)));
    }

    private static async Task AssertCreatedAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));

    private static async Task<int> EmployeeCountAsync(Scene scene)
    {
        var response = await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.HrBase}/employees", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return (await JsonOfAsync(response)).GetProperty("items").GetArrayLength();
    }

    /// <summary>Una fila válida de la plantilla: empleado indefinido, mensual, con el ingreso y la compañía que pida la prueba.</summary>
    private static Dictionary<string, string?> Row(
        CompanyRef company, string workplace, string document, string startDate, string? retirementDate = null) => new()
        {
            [HrImportColumns.FirstName] = "Ana",
            [HrImportColumns.LastName] = "Pérez",
            [HrImportColumns.DocumentType] = "Cédula de ciudadanía",
            [HrImportColumns.DocumentNumber] = document,
            [HrImportColumns.Company] = $"{company.Name} - {company.TaxId}",
            [HrImportColumns.ContractType] = "Empleado",
            [HrImportColumns.Duration] = "Término indefinido",
            [HrImportColumns.SalaryType] = "Mensual",
            [HrImportColumns.StartDate] = startDate,
            [HrImportColumns.Salary] = "2500000",
            [HrImportColumns.Position] = "Analista",
            [HrImportColumns.Workplace] = workplace,
            [HrImportColumns.RetirementDate] = retirementDate,
            [HrImportColumns.RetirementReason] = retirementDate is null ? null : "Renuncia",
        };

    private static byte[] Workbook(IReadOnlyList<Dictionary<string, string?>> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(HrImportColumns.DataSheetName);
        for (var column = 0; column < HrImportColumns.Ordered.Count; column++)
        {
            var header = HrImportColumns.Ordered[column];
            sheet.Cell(1, column + 1).Value = header;
            for (var row = 0; row < rows.Count; row++)
            {
                if (rows[row].GetValueOrDefault(header) is { } value)
                {
                    sheet.Cell(row + 2, column + 1).Value = value;
                }
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    // La evidencia describe el cuerpo como el nombre del archivo y sus filas: el binario no dice nada a quien la lee.
    private static async Task<HttpResponseMessage> ImportAsync(
        Scene scene, string route, IReadOnlyList<Dictionary<string, string?>> rows, string? evidence = null)
    {
        var file = new ByteArrayContent(Workbook(rows));
        file.Headers.ContentType = new(ExcelContentType);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{scene.Tenant.HrBase}/employees/{route}")
        {
            Content = new MultipartFormDataContent { { file, "file", ImportFileName } },
        };
        var response = await scene.Tenant.Payroll.SendAsync(request, Ct);
        if (evidence is not null)
        {
            var body = new
            {
                archivo = ImportFileName,
                filas = rows.Select(row => row.Where(cell => cell.Value is not null).ToDictionary()),
            };
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    private static IReadOnlyList<Dictionary<string, string?>> RowsAroundTheApprovedPeriod(Scene scene) =>
    [
        Row(scene.Setup.Company, "Bodega - Principal", "6001", "2026-11-12"),
        Row(scene.Setup.Company, "Bodega - Principal", "6002", "2026-11-16"),
        Row(scene.Setup.Company, "Bodega - Principal", "6003", "2026-01-15", retirementDate: "2026-10-31"),
    ];

    private static async Task<JsonElement> PreviewOkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static IEnumerable<int> ValidRowNumbers(JsonElement preview) =>
        preview.GetProperty("validRows").EnumerateArray().Select(row => row.GetProperty("rowNumber").GetInt32());

    [Fact]
    public async Task ThePreviewMarksARowThatReachesAnApprovedPeriod()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        var preview = await PreviewOkAsync(await ImportAsync(
            scene, "import/preview", RowsAroundTheApprovedPeriod(scene), "import_preview_contract_used_by_payroll.json"));

        var error = Assert.Single(preview.GetProperty("errors").EnumerateArray());
        Assert.Equal(2, error.GetProperty("rowNumber").GetInt32());
        Assert.Equal(BlockedRow, error.GetProperty("code").GetString());
        Assert.Equal("startDate", error.GetProperty("field").GetString());
        Assert.Equal(
            "El contrato alcanza una nómina aprobada o cerrada de la empresa en la que esta persona no está; reabre el período o cambia las fechas.",
            error.GetProperty("message").GetString());
        Assert.Equal([3, 4], ValidRowNumbers(preview));
    }

    [Fact]
    public async Task ConfirmingARowThatReachesAnApprovedPeriodIs422AndWritesNothing()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        var response = await ImportAsync(scene, "import", RowsAroundTheApprovedPeriod(scene));

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("hr.import.rows_invalid", CodeOf(await JsonOfAsync(response)));
        Assert.Equal(2, await EmployeeCountAsync(scene));
    }

    [Fact]
    public async Task ARowInACompanyWithoutPeriodsIsValid()
    {
        var scene = await NewSceneAsync(_fixture);
        var other = await SeedSecondCompanyAsync(scene.Tenant);
        await ApproveAsync(scene);

        var preview = await PreviewOkAsync(await ImportAsync(
            scene, "import/preview", [Row(other.Company, "Planta - Norte", "6001", "2026-11-12")]));

        Assert.Empty(preview.GetProperty("errors").EnumerateArray());
        Assert.Equal([2], ValidRowNumbers(preview));
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksHiringInsideIt()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertRejectedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12"), "hire_used_by_payroll_422.json"));

        Assert.Equal(2, await EmployeeCountAsync(scene));
    }

    [Fact]
    public async Task AnApprovedPeriodBlocksHiringAnOpenContractThatStartedBefore()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertRejectedAsync(await HireResponseAsync(scene, Body(scene, "2026-10-01")));
    }

    [Fact]
    public async Task AClosedPeriodBlocksHiring()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);
        await TransitionAsync(scene, "close");

        await AssertRejectedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12")));
    }

    [Fact]
    public async Task HiringAfterTheApprovedPeriodWorks()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertCreatedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-16")));
    }

    [Fact]
    public async Task AFixedTermThatEndsBeforeTheApprovedPeriodWorks()
    {
        var scene = await NewSceneAsync(_fixture);
        await ApproveAsync(scene);

        await AssertCreatedAsync(await HireResponseAsync(
            scene, Body(scene, "2026-10-01", duration: "FixedTerm", endDate: "2026-10-31")));
    }

    [Fact]
    public async Task ALiquidatedOrReopenedPeriodDoesNotBlockHiring()
    {
        var scene = await NewSceneAsync(_fixture);
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
        await AssertCreatedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12")));

        // The hire changed Hr, so the quincena is liquidated again before approving.
        await ApproveAsync(scene);
        await TransitionAsync(scene, "reopen", new { reason = "Ingreso registrado tarde" });
        await AssertCreatedAsync(await HireResponseAsync(scene, Body(scene, "2026-11-12", documentNumber: "4004")));
    }

    [Fact]
    public async Task HiringInACompanyWithoutPeriodsWorks()
    {
        var scene = await NewSceneAsync(_fixture);
        var other = await SeedSecondCompanyAsync(scene.Tenant);
        await ApproveAsync(scene);

        var elsewhere = scene with
        {
            Setup = scene.Setup with { Company = other.Company, SiteId = other.SiteId, WorkplaceId = other.WorkplaceId },
        };
        await AssertCreatedAsync(await HireResponseAsync(elsewhere, Body(elsewhere, "2026-11-12")));
    }
}
