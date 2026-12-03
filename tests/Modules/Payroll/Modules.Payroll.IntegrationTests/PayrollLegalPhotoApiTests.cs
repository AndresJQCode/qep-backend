using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Modules.Payroll.Application;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Review I-1: after the first liquidation the period keeps its own legal photo. A corrective legal row inserted later (a higher
/// SMMLV for the period date) must not change what a Liquidated or Reopened period shows, nor what a capture accepts. Own class and
/// database: the legal table is global to the database and the row is removed in <c>finally</c>.
/// </summary>
public sealed class PayrollLegalPhotoApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Insert = "INSERT INTO hr.legal_parameters (key, effective_from, value) VALUES ('Smmlv', '2026-11-01', 2000000)";
    private const string Delete = "DELETE FROM hr.legal_parameters WHERE key = 'Smmlv' AND effective_from = '2026-11-01'";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollLegalPhotoApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private static async Task ExecuteAsync(PayrollApiFixture fixture, string sql)
    {
        var connectionString = fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
        // La caché del pod (área apagada, 60 s) no ve el SQL a mano: sin esto la fila nueva queda invisible y la prueba pasa en vacío.
        await fixture.Factory.Services.GetRequiredService<ILegalParameterCacheVersion>().BumpAsync(Ct);
    }

    [Fact]
    public async Task ACorrectiveSmmlvAfterLiquidatingDoesNotChangeALiquidatedOrReopenedView()
    {
        var scene = await NewSceneAsync(_fixture);
        await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });

        await ExecuteAsync(_fixture, Insert);
        try
        {
            // Liquidated: the employee is still a row (not «salary below minimum») and a capture is still accepted.
            var detail = await JsonOfAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));
            Assert.Equal(1, detail.GetProperty("employees").GetArrayLength());
            Assert.Equal(1, detail.GetProperty("excluded").GetArrayLength());
            Assert.Equal("SalaryTypeNotSupported", detail.GetProperty("excluded")[0].GetProperty("reason").GetString());

            var capture = await PutAsync(
                scene.Tenant.Payroll,
                $"{scene.PeriodUrl}/employees/{scene.EmployeeId}/inputs",
                new { overtime = Array.Empty<object>(), incomes = Array.Empty<object>(), deductions = Array.Empty<object>() },
                await VersionAsync(scene.Tenant.Payroll, scene.PeriodUrl));
            Assert.True(capture.StatusCode == HttpStatusCode.OK, await BodyAsync(capture));

            // Reopened: the same.
            await TransitionAsync(scene, "liquidate", new { confirmNoAbsences = true });
            await TransitionAsync(scene, "approve");
            await TransitionAsync(scene, "reopen", new { reason = "Corregir" });
            var reopened = await JsonOfAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct));
            Assert.Equal(1, reopened.GetProperty("employees").GetArrayLength());
            Assert.Equal(1, reopened.GetProperty("excluded").GetArrayLength());
        }
        finally
        {
            await ExecuteAsync(_fixture, Delete);
        }

        scene.Tenant.Dispose();
    }

    private async Task<string> PhotoWithoutRatesAsync(Guid periodId)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT (legal_values - 'generalIllnessFirst90DaysRate' - 'generalIllnessAfter90DaysRate')::text || legal_values_date::text FROM payroll.periods WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("id", periodId);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    // Spec 2026-12-03, «Volver a liquidar»: a photo taken before the illness rates gets those two and keeps everything else. The floor of
    // three days is 1,750,905 × 3 ÷ 30 = 175,090.5; with the corrective SMMLV of 2,000,000 it would be 200,000.
    [Fact]
    public async Task AnOldPhotoGainsOnlyTheIllnessRatesWhenAnIllnessNeedsThem()
    {
        await SeedIllnessRatesAsync(_fixture);
        var scene = await NewSceneAsync(_fixture);
        await TransitionAsync(scene, "liquidate");
        await ExecuteAsync(
            _fixture,
            $"UPDATE payroll.periods SET legal_values = legal_values - 'generalIllnessFirst90DaysRate' - 'generalIllnessAfter90DaysRate' WHERE id = '{scene.PeriodId}'");
        var before = await PhotoWithoutRatesAsync(scene.PeriodId);

        // Without an illness the old photo is enough and stays as it was.
        await TransitionAsync(scene, "liquidate");
        var untouched = await JsonOfAsync(await scene.Tenant.Payroll.GetAsync($"{scene.PeriodUrl}/employees/{scene.EmployeeId}", Ct));
        Assert.DoesNotContain("GeneralIllness", untouched.GetProperty("result").GetProperty("legalValues").GetRawText(), StringComparison.Ordinal);

        var created = await scene.Tenant.Payroll.PostAsJsonAsync(
            $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/absences",
            new { type = "GeneralIllness", startDate = "2026-11-03", endDate = "2026-11-05" },
            Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await BodyAsync(created));
        await ExecuteAsync(_fixture, Insert);
        try
        {
            await TransitionAsync(scene, "liquidate");

            var employee = await JsonOfAsync(await scene.Tenant.Payroll.GetAsync($"{scene.PeriodUrl}/employees/{scene.EmployeeId}", Ct));
            var line = employee.GetProperty("result").GetProperty("lines").EnumerateArray()
                .Single(item => item.GetProperty("code").GetString()!.StartsWith("absence:", StringComparison.Ordinal));
            Assert.Equal(175_091m, line.GetProperty("amount").GetDecimal());
            Assert.Equal(before, await PhotoWithoutRatesAsync(scene.PeriodId));
            Assert.Equal(
                [0.6667m, 0.5m],
                employee.GetProperty("result").GetProperty("legalValues").EnumerateArray()
                    .Where(item => item.GetProperty("key").GetString()!.StartsWith("GeneralIllness", StringComparison.Ordinal))
                    .Select(item => item.GetProperty("value").GetDecimal()));
        }
        finally
        {
            await ExecuteAsync(_fixture, Delete);
        }

        scene.Tenant.Dispose();
    }
}
