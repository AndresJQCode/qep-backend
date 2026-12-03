using System.Net;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollInputsApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// La nota por empleado y quincena (spec 2026-12-03): ida y vuelta sin capturas, ausente y nulo conservan, vacío borra, el segundo
/// guardado, los límites, el aislamiento, qué desactualiza un Liquidado, la auditoría sin el texto y el Excel sin la nota.
/// </summary>
public sealed class PayrollPeriodNotesApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Note = "Horas extras hasta el 8 de noviembre";

    private static readonly Guid OtherIncomeId = Guid.Parse("00000000-0000-0000-0002-000000000004");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollPeriodNotesApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static object Income(decimal amount = 100_000m) => new { conceptId = OtherIncomeId, amount, salaryConstitutive = false };

    // Each shape of the body: «notes» absent, null, or a text.
    private static object Absent(params object[] incomes) => new { overtime = Array.Empty<object>(), incomes, deductions = Array.Empty<object>() };

    private static object Null(params object[] incomes) =>
        new { overtime = Array.Empty<object>(), incomes, deductions = Array.Empty<object>(), notes = (string?)null };

    private static object Text(string notes, params object[] incomes) =>
        new { overtime = Array.Empty<object>(), incomes, deductions = Array.Empty<object>(), notes };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> SaveAsync(Scene scene, object body) =>
        await OkAsync(await PutInputsAsync(scene, body, $"\"{await VersionOfAsync(scene)}\""));

    private static async Task<JsonElement> EmployeeAsync(Scene scene) =>
        await OkAsync(await scene.Tenant.Payroll.GetAsync(scene.EmployeeUrl(), Ct));

    private static string? NotesOf(JsonElement detail)
    {
        var notes = detail.GetProperty("inputs").GetProperty("notes");
        return notes.ValueKind == JsonValueKind.Null ? null : notes.GetString();
    }

    private static async Task<JsonElement> TransitionAsync(Scene scene, string action, object? body = null) =>
        await OkAsync(await PostAsync(
            scene.Tenant.Payroll, $"{scene.Tenant.Url}/periods/{scene.PeriodId}/{action}", $"\"{await VersionOfAsync(scene)}\"", body));

    private static Task<JsonElement> LiquidateAsync(Scene scene) => TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });

    private async Task<List<string>> AuditedFieldsAsync(Scene scene)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT changed_fields::text FROM audit.entries WHERE action = 'payroll.period.inputs_updated' AND resource_id = @id",
            connection);
        command.Parameters.AddWithValue("id", scene.PeriodId.ToString());
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private async Task<string?> FingerprintOfAsync(Scene scene)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT fingerprint FROM payroll.periods WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", scene.PeriodId);
        return (string?)await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task ANoteRoundTripsWithoutCapturesAndStaysOutOfTheLists()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var saved = await SaveAsync(scene, Text(Note));

        Assert.Equal(Note, NotesOf(saved));
        Assert.Equal(0, saved.GetProperty("inputs").GetProperty("incomes").GetArrayLength());
        var read = await EmployeeAsync(scene);
        Assert.Equal(Note, NotesOf(read));
        // The note does not count as «has inputs» and travels only in the employee detail.
        Assert.False(read.GetProperty("employee").GetProperty("hasInputs").GetBoolean());
        var period = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{scene.PeriodId}", Ct));
        Assert.DoesNotContain(Note, period.GetRawText(), StringComparison.Ordinal);
        var list = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/periods", Ct));
        Assert.DoesNotContain(Note, list.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmployeeWithoutANoteAnswersNull()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        Assert.Null(NotesOf(await EmployeeAsync(scene)));
        Assert.Null(NotesOf(await SaveAsync(scene, Absent(Income()))));
    }

    [Fact]
    public async Task AbsentAndNullKeepTheNoteAndEmptyOrBlankDeletesIt()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await SaveAsync(scene, Text(Note));

        Assert.Equal(Note, NotesOf(await SaveAsync(scene, Absent(Income()))));
        Assert.Equal(Note, NotesOf(await SaveAsync(scene, Null(Income(), Income(2m)))));
        Assert.Equal(Note, NotesOf(await EmployeeAsync(scene)));

        Assert.Null(NotesOf(await SaveAsync(scene, Text(string.Empty, Income()))));
        Assert.Null(NotesOf(await EmployeeAsync(scene)));

        await SaveAsync(scene, Text(Note));
        Assert.Null(NotesOf(await SaveAsync(scene, Text("   \n  "))));
        Assert.Null(NotesOf(await EmployeeAsync(scene)));
    }

    [Fact]
    public async Task ASecondSaveReplacesItTrimmedAndKeepsLineBreaks()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await SaveAsync(scene, Text(Note));

        var second = await SaveAsync(scene, Text("  Primera línea\nsegunda línea  ", Income()));

        Assert.Equal("Primera línea\nsegunda línea", NotesOf(second));
        Assert.Equal("Primera línea\nsegunda línea", NotesOf(await EmployeeAsync(scene)));
        Assert.Equal(1, second.GetProperty("inputs").GetProperty("incomes").GetArrayLength());
    }

    [Fact]
    public async Task TheLimitIs500CharactersAfterTrimmingAndTheNullCharacterIsRefused()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        Assert.Equal(500, NotesOf(await SaveAsync(scene, Text($"  {new string('a', 500)}  ")))!.Length);

        var tooLong = await PutInputsAsync(scene, Text(new string('a', 501)), $"\"{await VersionOfAsync(scene)}\"");
        var withNull = await PutInputsAsync(scene, Text("Hola\u0000mundo"), $"\"{await VersionOfAsync(scene)}\"");

        Assert.Equal((HttpStatusCode)422, tooLong.StatusCode);
        var problem = await JsonOfAsync(tooLong);
        Assert.Equal("validation.failed", CodeOf(problem));
        Assert.Equal("La nota no puede pasar de 500 caracteres.", problem.GetProperty("errors").GetProperty("notes")[0].GetString());
        Assert.Equal((HttpStatusCode)422, withNull.StatusCode);
        Assert.Equal(
            "La nota tiene un carácter no permitido.",
            (await JsonOfAsync(withNull)).GetProperty("errors").GetProperty("notes")[0].GetString());
        Assert.Equal(new string('a', 500), NotesOf(await EmployeeAsync(scene)));
    }

    [Fact]
    public async Task AStaleIfMatchIs412AndTheNoteIsNotWritten()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var version = await VersionOfAsync(scene);
        await OkAsync(await PutInputsAsync(scene, Text("Ganó"), $"\"{version}\""));

        var stale = await PutInputsAsync(scene, Text("Perdió"), $"\"{version}\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("Ganó", NotesOf(await EmployeeAsync(scene)));
    }

    [Fact]
    public async Task AnotherTenantCannotReadOrWriteTheNote()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await SaveAsync(scene, Text(Note));
        using var other = await NewTenantAsync(_fixture);
        var path = $"/periods/{scene.PeriodId}/employees/{scene.EmployeeId}";

        var read = await other.Payroll.GetAsync($"{other.Url}{path}", Ct);
        var write = await PutAsync(other.Payroll, $"{other.Url}{path}/inputs", Text("Intrusa"), $"\"{await VersionOfAsync(scene)}\"");

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.Equal(Note, NotesOf(await EmployeeAsync(scene)));
    }

    [Fact]
    public async Task OnlyANoteOnALiquidatedPeriodKeepsItApprovableWithTheSameLinesAndFingerprint()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await SaveAsync(scene, Absent(Income()));
        var liquidated = await LiquidateAsync(scene);
        var before = (await EmployeeAsync(scene)).GetProperty("result").GetRawText();
        var fingerprint = await FingerprintOfAsync(scene);
        var version = liquidated.GetProperty("period").GetProperty("version").GetInt64();

        var saved = await SaveAsync(scene, Text(Note, Income()));

        var period = saved.GetProperty("period");
        Assert.False(period.GetProperty("outdated").GetBoolean());
        Assert.Equal(version + 1, period.GetProperty("version").GetInt64());
        Assert.Equal(Note, NotesOf(saved));
        Assert.Equal(before, (await EmployeeAsync(scene)).GetProperty("result").GetRawText());
        Assert.Equal(fingerprint, await FingerprintOfAsync(scene));

        // Saving the same lines again, with no note at all, does not outdate it either (D-2).
        Assert.False((await SaveAsync(scene, Absent(Income()))).GetProperty("period").GetProperty("outdated").GetBoolean());

        var approved = await TransitionAsync(scene, "approve");
        Assert.Equal("Approved", approved.GetProperty("period").GetProperty("status").GetString());
        Assert.Equal(Note, NotesOf(await EmployeeAsync(scene)));

        // Approved is read-only: correcting a note means reopening.
        var refused = await PutInputsAsync(scene, Text("Tarde"), $"\"{await VersionOfAsync(scene)}\"");
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        Assert.Equal("payroll.period.not_editable", CodeOf(await JsonOfAsync(refused)));
        Assert.Equal(Note, NotesOf(await EmployeeAsync(scene)));
    }

    [Fact]
    public async Task OnlyANoteOnALiquidatedPeriodWithLinesOfTheThreeKindsReadBackFromTheDatabaseDoesNotOutdateIt()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        object[] overtime = [new { conceptId = ExtraDay, hours = 4.5m }, new { conceptId = ExtraNight, hours = 2m }];
        object[] incomes =
        [
            new { conceptId = Commissions, amount = 500_000m, salaryConstitutive = true, occasional = false, alreadyPaid = false },
            new { conceptId = OtherIncomeId, amount = 80_000m, salaryConstitutive = false, occasional = true, alreadyPaid = true },
        ];
        object[] deductions = [new { conceptId = OtherDeduction, amount = 20_000m }];
        await SaveAsync(scene, new { overtime, incomes, deductions });
        await LiquidateAsync(scene);
        var linesBefore = (await EmployeeAsync(scene)).GetProperty("inputs");
        var resultBefore = (await EmployeeAsync(scene)).GetProperty("result").GetRawText();

        // Every request loads the period again from the database: the comparison runs against what was persisted.
        var saved = await SaveAsync(scene, new { overtime, incomes, deductions, notes = Note });

        Assert.False(saved.GetProperty("period").GetProperty("outdated").GetBoolean());
        var after = await EmployeeAsync(scene);
        Assert.False(after.GetProperty("period").GetProperty("outdated").GetBoolean());
        foreach (var list in new[] { "overtime", "incomes", "deductions" })
        {
            Assert.Equal(linesBefore.GetProperty(list).GetRawText(), after.GetProperty("inputs").GetProperty(list).GetRawText());
        }

        Assert.Equal(Note, NotesOf(after));
        Assert.Equal(resultBefore, after.GetProperty("result").GetRawText());
        Assert.Equal("Approved", (await TransitionAsync(scene, "approve")).GetProperty("period").GetProperty("status").GetString());
    }

    // The employee becomes excluded after the note was saved (Hr gets a salary below the minimum): the detail answers it empty with
    // notes null, like its captures, and the row stays saved.
    [Fact]
    public async Task AnEmployeeExcludedAfterHavingANoteAnswersNullAndTheNoteStaysSaved()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await SaveAsync(scene, Text(Note));
        await ExecuteAsync(
            """
            INSERT INTO hr.salary_records
                (id, contract_id, effective_date, amount, teleworker, below_minimum_acknowledged, created_at, updated_at)
            SELECT @id, id, DATE '2026-11-02', 1000000, false, false, now(), now() FROM hr.employment_contracts WHERE employee_id = @employee
            """,
            ("id", Guid.CreateVersion7()), ("employee", scene.EmployeeId));

        var excluded = await EmployeeAsync(scene);

        Assert.Null(NotesOf(excluded));
        Assert.Equal(0, excluded.GetProperty("inputs").GetProperty("incomes").GetArrayLength());
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM payroll.period_notes WHERE period_id = @id", ("id", scene.PeriodId)));
        Assert.Equal(Note, await ScalarAsync("SELECT text FROM payroll.period_notes WHERE period_id = @id", ("id", scene.PeriodId)));
    }

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters) => await ScalarAsync(sql, parameters);

    private async Task<object?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task ANoteWithAChangedLineOnALiquidatedPeriodDoesOutdateIt()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await SaveAsync(scene, Absent(Income(100_000m)));
        await LiquidateAsync(scene);

        var saved = await SaveAsync(scene, Text(Note, Income(150_000m)));

        Assert.True(saved.GetProperty("period").GetProperty("outdated").GetBoolean());
    }

    [Fact]
    public async Task TheAuditNamesNotesOnlyWhenItChangedAndNeverItsText()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        const string Secret = "Diagnóstico confidencial del empleado";

        await SaveAsync(scene, Text(Secret));
        await SaveAsync(scene, Text(Secret, Income()));
        await SaveAsync(scene, Absent(Income()));
        await SaveAsync(scene, Text(string.Empty));

        var rows = await AuditedFieldsAsync(scene);
        Assert.Equal(4, rows.Count);
        Assert.Equal(2, rows.Count(row => row.Contains("\"notes\"", StringComparison.Ordinal)));
        Assert.DoesNotContain(rows, row => row.Contains("Diagn", StringComparison.Ordinal));
        Assert.All(rows, row => Assert.Contains("\"overtime\"", row, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheExportedExcelDoesNotContainTheNote()
    {
        var scene = await PayrollExportApiTests.NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        const string Secret = "Diagnóstico confidencial del empleado";
        var saved = await PutAsync(
            scene.Tenant.Payroll,
            $"{scene.PeriodUrl}/employees/{scene.EmployeeId}/inputs",
            Text(Secret),
            await PayrollExportApiTests.VersionAsync(scene.Tenant.Payroll, scene.PeriodUrl));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await PayrollExportApiTests.TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });

        var response = await scene.Tenant.Payroll.GetAsync($"{scene.PeriodUrl}/export", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync(Ct)));
        var cells = workbook.Worksheets
            .SelectMany(sheet => sheet.CellsUsed())
            .Select(cell => cell.GetString())
            .ToList();
        Assert.NotEmpty(cells);
        Assert.DoesNotContain(cells, cell => cell.Contains("Diagn", StringComparison.Ordinal));
    }
}
