using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollInputsApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// La frecuencia de un recurrente (spec 2026-12-03): crear y editar sin el campo, el valor desconocido, lo que se acumula en cada
/// quincena, lo que le pasa a un período liquidado o aprobado cuando se cambia, y la fila de un pod que no conoce la columna.
/// </summary>
public sealed class RecurringFrequencyApiTests : IClassFixture<PayrollApiFixture>
{
    private static readonly Guid OtherIncomeId = Guid.Parse("00000000-0000-0000-0002-000000000004");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public RecurringFrequencyApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static string ListUrl(Scene scene) =>
        $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/recurring-concepts";

    // Sin el campo: lo que manda la pantalla de antes.
    private static object Old(decimal amount = 100_000m, decimal? cap = null) =>
        new { conceptId = OtherIncomeId, mode = "Fixed", amount, salaryConstitutive = false, cap };

    private static object With(string? frequency, decimal amount = 100_000m, decimal? cap = null) =>
        new { conceptId = OtherIncomeId, mode = "Fixed", amount, salaryConstitutive = false, cap, frequency };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> CreateAsync(Scene scene, object body) =>
        (await OkAsync(await scene.Tenant.Payroll.PostAsJsonAsync(ListUrl(scene), body, Ct)))[0];

    private static async Task<JsonElement> EditAsync(Scene scene, JsonElement item, object body) =>
        (await OkAsync(await PutAsync(
            scene.Tenant.Payroll, $"{ListUrl(scene)}/{item.GetProperty("id").GetGuid()}", body, $"\"{item.GetProperty("version").GetInt64()}\"")))[0];

    private static async Task<JsonElement> EmployeeAsync(Scene scene, Guid? periodId = null) =>
        await OkAsync(await scene.Tenant.Payroll.GetAsync((periodId is { } id ? scene with { PeriodId = id } : scene).EmployeeUrl(), Ct));

    private static async Task<JsonElement> TransitionAsync(Scene scene, string action, Guid? periodId = null, object? body = null)
    {
        var id = periodId ?? scene.PeriodId;
        var detail = await OkAsync(await scene.Tenant.Payroll.GetAsync($"{scene.Tenant.Url}/periods/{id}", Ct));
        var version = detail.GetProperty("period").GetProperty("version").GetInt64();
        return await OkAsync(await PostAsync(scene.Tenant.Payroll, $"{scene.Tenant.Url}/periods/{id}/{action}", $"\"{version}\"", body));
    }

    private static Task<JsonElement> LiquidateAsync(Scene scene, Guid? periodId = null) =>
        TransitionAsync(scene, "liquidate", periodId, new { confirmNoAbsences = true });

    private async Task<Guid> OpenSecondHalfAsync(Scene scene)
    {
        _fixture.Clock.UtcNow = new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
        var list = await OkAsync(await scene.Tenant.Payroll.PostAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/periods/ensure-current", null, Ct));
        return list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("half").GetString() == "Second").GetProperty("id").GetGuid();
    }

    private static bool PaysRecurring(JsonElement employeeDetail) =>
        employeeDetail.GetProperty("result").GetProperty("lines").EnumerateArray()
            .Any(line => line.GetProperty("code").GetString()!.StartsWith("recurring:", StringComparison.Ordinal));

    [Fact]
    public async Task WithoutTheFieldOrWithNullACreatedOneIsEveryHalf()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var absent = await CreateAsync(scene, Old());
        var explicitNull = await CreateAsync(scene, With(null, 200_000m));

        Assert.Equal("EveryHalf", absent.GetProperty("frequency").GetString());
        Assert.Equal(
            ["EveryHalf", "EveryHalf"],
            (await OkAsync(await scene.Tenant.Payroll.GetAsync(ListUrl(scene), Ct))).EnumerateArray().Select(item => item.GetProperty("frequency").GetString()));
        Assert.Equal("EveryHalf", explicitNull.GetProperty("frequency").GetString());
    }

    [Fact]
    public async Task AFrequencyRoundTripsInTheListAndInTheEmployeeDetail()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var created = await CreateAsync(scene, With("SecondHalf"));

        Assert.Equal("SecondHalf", created.GetProperty("frequency").GetString());
        var detail = await EmployeeAsync(scene);
        Assert.Equal("SecondHalf", Assert.Single(detail.GetProperty("recurring").EnumerateArray()).GetProperty("frequency").GetString());
    }

    [Fact]
    public async Task AnEditWithoutTheFieldOrWithNullKeepsTheSavedFrequencyAndAValueChangesIt()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var item = await CreateAsync(scene, With("SecondHalf"));

        item = await EditAsync(scene, item, Old(amount: 120_000m));
        Assert.Equal("SecondHalf", item.GetProperty("frequency").GetString());
        Assert.Equal(120_000m, item.GetProperty("amount").GetDecimal());

        item = await EditAsync(scene, item, With(null, 130_000m));
        Assert.Equal("SecondHalf", item.GetProperty("frequency").GetString());

        item = await EditAsync(scene, item, With("FirstHalf", 130_000m));
        Assert.Equal("FirstHalf", item.GetProperty("frequency").GetString());
        Assert.Equal(4, item.GetProperty("version").GetInt64());
    }

    [Theory]
    [InlineData("")]
    [InlineData("secondHalf")]
    [InlineData("1")]
    [InlineData("Monthly")]
    public async Task AnUnknownFrequencyIs422OnItsFieldInCreateAndEdit(string frequency)
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var item = await CreateAsync(scene, Old());

        var create = await scene.Tenant.Payroll.PostAsJsonAsync(ListUrl(scene), With(frequency), Ct);
        var edit = await PutAsync(
            scene.Tenant.Payroll, $"{ListUrl(scene)}/{item.GetProperty("id").GetGuid()}", With(frequency), $"\"{item.GetProperty("version").GetInt64()}\"");

        foreach (var response in new[] { create, edit })
        {
            Assert.Equal((HttpStatusCode)422, response.StatusCode);
            var problem = await JsonOfAsync(response);
            Assert.Equal("validation.failed", CodeOf(problem));
            Assert.Equal(
                "Elige una frecuencia válida (EveryHalf, FirstHalf o SecondHalf).",
                problem.GetProperty("errors").GetProperty("frequency")[0].GetString());
        }

        Assert.Equal("EveryHalf", (await OkAsync(await scene.Tenant.Payroll.GetAsync(ListUrl(scene), Ct)))[0].GetProperty("frequency").GetString());
    }

    [Fact]
    public async Task ANonTextFrequencyIsAMalformedBodyLikeAnyOtherField()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;

        var number = await scene.Tenant.Payroll.PostAsJsonAsync(
            ListUrl(scene), new { conceptId = OtherIncomeId, mode = "Fixed", amount = 100_000m, salaryConstitutive = false, frequency = 1 }, Ct);
        var control = await scene.Tenant.Payroll.PostAsJsonAsync(
            ListUrl(scene), new { conceptId = OtherIncomeId, mode = 1, amount = 100_000m, salaryConstitutive = false }, Ct);

        // Spec: «lo mismo que hoy con mode». Whatever the status is today for a non-text mode, frequency answers the same.
        Assert.Equal(control.StatusCode, number.StatusCode);
        Assert.NotEqual((HttpStatusCode)422, number.StatusCode);
    }

    [Fact]
    public async Task ASecondHalfRecurringPaysAndAccumulatesOnlyInTheSecondHalf()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        await CreateAsync(scene, With("SecondHalf", 100_000m, 250_000m));

        await LiquidateAsync(scene);
        var first = await EmployeeAsync(scene);
        Assert.False(PaysRecurring(first));
        var afterFirst = Assert.Single(first.GetProperty("recurring").EnumerateArray());
        Assert.Equal(0m, afterFirst.GetProperty("accumulated").GetDecimal());
        Assert.Equal("Active", afterFirst.GetProperty("status").GetString());
        await TransitionAsync(scene, "approve");

        var secondId = await OpenSecondHalfAsync(scene);
        await LiquidateAsync(scene, secondId);
        var second = await EmployeeAsync(scene, secondId);
        Assert.True(PaysRecurring(second));
        var afterSecond = Assert.Single(second.GetProperty("recurring").EnumerateArray());
        Assert.Equal(100_000m, afterSecond.GetProperty("accumulated").GetDecimal());
        Assert.Equal(150_000m, afterSecond.GetProperty("remaining").GetDecimal());
        Assert.Equal("Active", afterSecond.GetProperty("status").GetString());
    }

    [Fact]
    public async Task ChangingTheFrequencyWithTheFirstHalfLiquidatedMarksSourceChangedUntilItIsLiquidatedAgain()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var item = await CreateAsync(scene, Old());
        var liquidated = await LiquidateAsync(scene);
        Assert.False(liquidated.GetProperty("period").GetProperty("sourceChanged").GetBoolean());
        Assert.True(PaysRecurring(await EmployeeAsync(scene)));

        // SecondHalf stops paying the first half: it leaves the input, so the fingerprint no longer matches.
        await EditAsync(scene, item, With("SecondHalf"));

        var period = (await EmployeeAsync(scene)).GetProperty("period");
        Assert.True(period.GetProperty("sourceChanged").GetBoolean());
        Assert.Contains("source_changed", period.GetProperty("approveBlockedBy").EnumerateArray().Select(blocker => blocker.GetString()));

        var again = await LiquidateAsync(scene);
        Assert.False(again.GetProperty("period").GetProperty("sourceChanged").GetBoolean());
        Assert.False(PaysRecurring(await EmployeeAsync(scene)));
    }

    [Fact]
    public async Task ChangingTheFrequencyOfARecurringThatDoesNotGainOrLoseTheHalfChangesNothing()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var item = await CreateAsync(scene, Old());
        await LiquidateAsync(scene);

        // EveryHalf to FirstHalf: the first half pays it either way.
        await EditAsync(scene, item, With("FirstHalf"));

        Assert.False((await EmployeeAsync(scene)).GetProperty("period").GetProperty("sourceChanged").GetBoolean());
    }

    [Fact]
    public async Task ChangingTheFrequencyWithAnApprovedPeriodChangesNothing()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var item = await CreateAsync(scene, Old());
        await LiquidateAsync(scene);
        await TransitionAsync(scene, "approve");
        var before = await EmployeeAsync(scene);

        await EditAsync(scene, item, With("SecondHalf"));

        var after = await EmployeeAsync(scene);
        Assert.Equal("Approved", after.GetProperty("period").GetProperty("status").GetString());
        Assert.False(after.GetProperty("period").GetProperty("sourceChanged").GetBoolean());
        Assert.Equal(before.GetProperty("result").GetRawText(), after.GetProperty("result").GetRawText());
    }

    private async Task<List<string>> AuditedFieldsAsync(string action, Guid recurringId)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT changed_fields::text FROM audit.entries WHERE action = @action AND resource_id = @id", connection);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("id", recurringId.ToString());
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    [Fact]
    public async Task TheAuditNamesFrequencyAlwaysOnCreateAndOnlyWhenItChangedOnEdit()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var item = await CreateAsync(scene, Old());
        var id = item.GetProperty("id").GetGuid();

        item = await EditAsync(scene, item, Old(amount: 120_000m));
        item = await EditAsync(scene, item, With("SecondHalf", 120_000m));
        await EditAsync(scene, item, With("SecondHalf", 130_000m));

        var created = Assert.Single(await AuditedFieldsAsync("payroll.recurring.created", id));
        Assert.Contains("\"frequency\"", created, StringComparison.Ordinal);
        var edits = await AuditedFieldsAsync("payroll.recurring.updated", id);
        Assert.Equal(3, edits.Count);
        Assert.Equal(1, edits.Count(row => row.Contains("\"frequency\"", StringComparison.Ordinal)));
    }

    // El pod viejo no nombra la columna: la base pone EveryHalf, y el pod nuevo lo lee como tal.
    [Fact]
    public async Task ARowInsertedWithoutTheColumnIsEveryHalf()
    {
        var scene = await NewSceneAsync(_fixture);
        using var _ = scene.Tenant;
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO payroll.recurring_concepts
                (id, tenant_id, company_id, employee_id, concept_id, mode, amount, salary_constitutive, cap, active, version, created_at, updated_at)
            VALUES (@id, @tenant, @company, @employee, @concept, 'Fixed', 50000, false, NULL, true, 1, now(), now())
            """,
            connection);
        insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
        insert.Parameters.AddWithValue("tenant", scene.Tenant.Id);
        insert.Parameters.AddWithValue("company", scene.Setup.Company.Id);
        insert.Parameters.AddWithValue("employee", scene.EmployeeId);
        insert.Parameters.AddWithValue("concept", OtherIncomeId);
        await insert.ExecuteNonQueryAsync(Ct);

        var list = await OkAsync(await scene.Tenant.Payroll.GetAsync(ListUrl(scene), Ct));

        Assert.Equal("EveryHalf", Assert.Single(list.EnumerateArray()).GetProperty("frequency").GetString());
    }
}
