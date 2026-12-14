using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Qep.Testing;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Las vacaciones compensadas en dinero por HTTP (spec 2026-12-14). El reloj queda el 2026-12-13 (domingo, 10:00 en Bogotá), la
/// empleada tiene alta 2025-06-13 y 22,5 días disponibles: la mitad, la que puede compensar, es 11,25. Una compensada no lleva
/// fechas: se registra el día en que se aprueba, en la quincena del 1 al 15 de diciembre.
/// </summary>
public sealed class PayrollCompensatedVacationApiTests : IClassFixture<PayrollApiFixture>
{
    private const string Manage = "payroll.request.manage";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollCompensatedVacationApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private Task<LeaveScene> NewSceneAsync() => NewLeaveSceneAsync(_fixture);

    private static HttpClient Reviewer(LeaveScene scene) => scene.Tenant.Client(Manage);

    private static string RequestsUrl(LeaveScene scene) => $"{scene.Tenant.Url}/requests";

    private static string CompanyUrl(LeaveScene scene) => $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}";

    private static string VacationsUrl(LeaveScene scene) => $"{CompanyUrl(scene)}/employees/{scene.EmployeeId}/vacations";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return await JsonOfAsync(response);
    }

    // Pide la empleada por su ruta, siempre por el POST: nunca se siembra por SQL.
    private static Task<HttpResponseMessage> CompensateAsync(LeaveScene scene, decimal days, string? notes = null) =>
        scene.Employee.PostAsJsonAsync(scene.Url, new { type = "CompensatedVacation", compensatedDays = days, notes }, Ct);

    private static async Task<JsonElement> MineAsync(LeaveScene scene) =>
        await OkAsync(await scene.Employee.GetAsync(scene.Url, Ct));

    private static JsonElement BalanceOf(JsonElement mine, Guid companyId) =>
        Assert.Single(
            mine.GetProperty("balances").EnumerateArray(), item => item.GetProperty("companyId").GetGuid() == companyId);

    [Fact]
    public async Task TheBalanceSaysHowManyDaysCanBeCompensated()
    {
        using var scene = await NewSceneAsync();

        var response = await scene.Employee.GetAsync(scene.Url, Ct);

        var mine = await OkAsync(response);
        await ApiEvidence.WriteAsync(
            "PayrollCompensatedVacation_saldo_con_maximo.json", response.RequestMessage!, null, response);
        var balance = BalanceOf(mine, scene.Setup.Company.Id);
        Assert.Equal(22.5m, balance.GetProperty("availableDays").GetDecimal());
        Assert.Equal(0m, balance.GetProperty("pendingDays").GetDecimal());
        Assert.Equal(11.25m, balance.GetProperty("compensableDays").GetDecimal());
    }
}
