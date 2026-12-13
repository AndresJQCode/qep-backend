using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;
using static Modules.Payroll.IntegrationTests.PayrollExportApiTests;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// R-1 (spec 2026-12-03, ausencias): between the rollout and the load of the two illness rates in the console there are no rows. Own
/// class and database, because the legal table is global and nothing here may seed them.
/// </summary>
public sealed class PayrollWithoutIllnessRatesApiTests(PayrollApiFixture fixture) : IClassFixture<PayrollApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string AbsencesUrl(Scene scene) =>
        $"{scene.Tenant.Url}/companies/{scene.Setup.Company.Id}/employees/{scene.EmployeeId}/absences";

    private static object Body(string type) => new { type, startDate = "2026-11-03", endDate = "2026-11-05" };

    private static async Task CreateAsync(Scene scene, string type)
    {
        var created = await scene.Tenant.Payroll.PostAsJsonAsync(AbsencesUrl(scene), Body(type), Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await BodyAsync(created));
    }

    [Fact]
    public async Task AGeneralIllnessIsNotLiquidatedWithoutItsRates()
    {
        var scene = await NewSceneAsync(fixture);
        await CreateAsync(scene, "GeneralIllness");

        var response = await PostAsync(
            scene.Tenant.Payroll, $"{scene.PeriodUrl}/liquidate", await VersionAsync(scene.Tenant.Payroll, scene.PeriodUrl));

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("payroll.legal_parameter.missing", CodeOf(await JsonOfAsync(response)));
        var period = (await JsonOfAsync(await scene.Tenant.Payroll.GetAsync(scene.PeriodUrl, Ct))).GetProperty("period");
        Assert.Equal("Draft", period.GetProperty("status").GetString());
        scene.Tenant.Dispose();
    }

    // Three days at the minimum wage, 1,750,905 × 3 ÷ 30 = 175,090.5, for both types.
    [Theory]
    [InlineData("WorkAccident")]
    [InlineData("PaidLeave")]
    public async Task TheOtherOpenTypesDoNotNeedTheRates(string type)
    {
        var scene = await NewSceneAsync(fixture);
        await CreateAsync(scene, type);

        var liquidated = await TransitionAsync(scene, "liquidate");

        Assert.Equal(175_091m, liquidated.GetProperty("period").GetProperty("totals").GetProperty("absencePay").GetDecimal());
        scene.Tenant.Dispose();
    }

    [Fact]
    public async Task ThePreviewOfAGeneralIllnessHasNoEstimateWithoutItsRates()
    {
        var scene = await NewSceneAsync(fixture);

        var preview = await scene.Tenant.Payroll.PostAsJsonAsync($"{AbsencesUrl(scene)}/preview", Body("GeneralIllness"), Ct);

        Assert.True(preview.StatusCode == HttpStatusCode.OK, await BodyAsync(preview));
        Assert.Equal(JsonValueKind.Null, (await JsonOfAsync(preview)).GetProperty("estimatedAmount").ValueKind);
        scene.Tenant.Dispose();
    }

    // The cap only reads Smmlv and IbcCapSmmlv, so the base does not depend on the illness rates. The salary of the scene is the minimum wage.
    [Fact]
    public async Task ThePreviewOfAGeneralIllnessKeepsItsBaseWithoutItsRates()
    {
        var scene = await NewSceneAsync(fixture);

        var response = await scene.Tenant.Payroll.PostAsJsonAsync($"{AbsencesUrl(scene)}/preview", Body("GeneralIllness"), Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var preview = await JsonOfAsync(response);
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("estimatedAmount").ValueKind);
        var value = preview.GetProperty("base");
        Assert.Equal(1_750_905m, value.GetProperty("ibc").GetDecimal());
        Assert.Equal(30, value.GetProperty("days").GetInt32());
        Assert.Equal("Salary", value.GetProperty("source").GetString());
        scene.Tenant.Dispose();
    }
}
