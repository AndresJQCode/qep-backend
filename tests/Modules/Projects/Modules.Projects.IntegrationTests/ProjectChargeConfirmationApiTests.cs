using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectChargeDraftsApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Editar y confirmar el borrador de cobro por horas, borrarlo y anularlo, contra Postgres (spec 2026-12-23, tarjeta 651).</summary>
public sealed class ProjectChargeConfirmationApiTests
{
    private static string ChargeUrl(Guid projectId, Guid chargeId, string tenantId = TenantId) =>
        $"{ProjectsUrl(tenantId)}/{projectId}/charges/{chargeId}";

    private static string IfMatch(long version) => $"\"{version}\"";

    private static async Task<JsonElement> SetLinesAsync(HttpClient client, Guid project, Guid charge, long version, params Guid[] excluded)
    {
        using var response = await SendAsync(
            client, HttpMethod.Put, $"{ChargeUrl(project, charge)}/lines", new { excludedEntryIds = excluded }, ifMatch: IfMatch(version));
        return await JsonOfAsync(response);
    }

    private static List<(Guid Entry, bool Included)> IncludedOf(JsonElement detail) =>
        [.. detail.GetProperty("lines").EnumerateArray()
            .Select(line => (line.GetProperty("timeEntryId").GetGuid(), line.GetProperty("included").GetBoolean()))];

    [Fact]
    public async Task UnmarkingALineTakesItOutOfTheTotal()
    {
        var (database, factory) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var quoted = await OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        var (late, exempt, taxed) = await LogThreeAsync(factory, quoted);
        using var client = CreateBillingClient(factory);
        var id = await DraftIdAsync(client, quoted.Project);

        var without = await SetLinesAsync(client, quoted.Project, id, 1, exempt);

        Assert.Equal(207_258.34m, Money(without.GetProperty("charge"), "total"));
        Assert.Equal(0m, Money(without.GetProperty("charge"), "exemptBase"));
        Assert.Equal([(late, true), (taxed, true), (exempt, false)], IncludedOf(without));
        Assert.Equal(174_166.67m, Money(without.GetProperty("phases")[0], "thisCharge"));

        var back = await SetLinesAsync(client, quoted.Project, id, 2);

        Assert.Equal(287_258.34m, Money(back.GetProperty("charge"), "total"));
        Assert.All(IncludedOf(back), line => Assert.True(line.Included));
        Assert.Equal(3, back.GetProperty("charge").GetProperty("version").GetInt64());
    }
}
