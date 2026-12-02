using System.Net;
using System.Text.Json;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using static Modules.Messaging.IntegrationTests.MessagingReportApiTests;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-02 (esperas) § 4: <c>GET /messaging/reports/waits/summary</c> contra Postgres, con los ejemplos X-1 + X-2 + X-3 por HTTP.</summary>
public sealed class MessagingReportWaitsApiTests
{
    private const string Week = "from=2026-10-05&to=2026-10-11&groupBy=day";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(Fixture f, string query) => $"/api/v1/tenants/{f.Tenant.TenantId}/messaging/reports/waits/summary?{query}";

    private static async Task<JsonElement> GetOkAsync(Fixture f, string query)
    {
        var response = await f.Client.GetAsync(Url(f, query), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string[] Keys(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

    [Fact]
    public async Task TheWaitsReportCarriesTheSpecNumbers()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var (pedro, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Pedro Ruiz", "advisor");

        // X-1.
        var open = await ConversationAsync(f, "573000000101", Bog(10, 1, 9));
        await InboundAsync(f, open, Bog(10, 1, 9));
        await MessageAsync(f, open, Bog(10, 1, 9, 3), 2, member: laura);
        await InboundAsync(f, open, Bog(10, 5, 9));
        await InboundAsync(f, open, Bog(10, 5, 9, 2));
        await MessageAsync(f, open, Bog(10, 5, 9, 10), 2, member: laura);
        await MessageAsync(f, open, Bog(10, 5, 9, 11), 2, member: laura);
        await InboundAsync(f, open, Bog(10, 5, 14));
        await MessageAsync(f, open, Bog(10, 5, 14, 30), 2, member: pedro);

        // X-2.
        var bot = await ConversationAsync(f, "573000000102", Bog(10, 6, 9));
        await InboundAsync(f, bot, Bog(10, 6, 9));
        await MessageAsync(f, bot, Bog(10, 6, 9).AddSeconds(5), 2, sentByKind: 2);
        await InboundAsync(f, bot, Bog(10, 6, 9, 10));
        await MessageAsync(f, bot, Bog(10, 6, 9, 10).AddSeconds(5), 2, sentByKind: 2);
        await InboundAsync(f, bot, Bog(10, 6, 9, 20));
        await MessageAsync(f, bot, Bog(10, 6, 9, 50), 2, member: laura);

        // X-3.
        var thanks = await ConversationAsync(f, "573000000103", Bog(10, 6, 10));
        await InboundAsync(f, thanks, Bog(10, 6, 10));
        await MessageAsync(f, thanks, Bog(10, 6, 10, 5), 2, member: laura);
        await InboundAsync(f, thanks, Bog(10, 6, 10, 6));
        await ResolvedAsync(f, thanks, Bog(10, 6, 11), member: laura);

        var report = await GetOkAsync(f, Week);

        Assert.Equal(["period", "previous", "businessHoursApplied", "anyReply", "advisorReply", "series", "advisors"], Keys(report));
        Assert.Equal("""{"from":"2026-10-05","to":"2026-10-11","groupBy":"day","timeZone":"America/Bogota"}""", report.GetProperty("period").GetRawText());
        Assert.Equal("""{"from":"2026-09-28","to":"2026-10-04"}""", report.GetProperty("previous").GetRawText());
        Assert.False(report.GetProperty("businessHoursApplied").GetBoolean());
        Assert.Equal(
            """{"answered":6,"pending":0,"resolvedWithoutReply":1,"medianSeconds":300,"p90Seconds":1800,"averageSeconds":752,"previous":{"medianSeconds":180,"p90Seconds":180,"averageSeconds":180},"buckets":[{"key":"lt5m","count":2},{"key":"5to15m","count":2},{"key":"15to60m","count":2},{"key":"1to4h","count":0},{"key":"gt4h","count":0}]}""",
            report.GetProperty("anyReply").GetRawText());
        Assert.Equal(
            """{"answered":4,"pending":0,"resolvedWithoutReply":1,"medianSeconds":600,"p90Seconds":3000,"averageSeconds":1425,"previous":{"medianSeconds":180,"p90Seconds":180,"averageSeconds":180},"buckets":[{"key":"lt5m","count":0},{"key":"5to15m","count":2},{"key":"15to60m","count":2},{"key":"1to4h","count":0},{"key":"gt4h","count":0}]}""",
            report.GetProperty("advisorReply").GetRawText());

        var series = report.GetProperty("series").EnumerateArray().Select(point => point.GetRawText()).ToArray();
        Assert.Equal(7, series.Length);
        Assert.Equal("""{"start":"2026-10-05","advisorAnswered":2,"advisorMedianSeconds":600,"anyMedianSeconds":600}""", series[0]);
        Assert.Equal("""{"start":"2026-10-06","advisorAnswered":2,"advisorMedianSeconds":300,"anyMedianSeconds":5}""", series[1]);
        Assert.Equal("""{"start":"2026-10-07","advisorAnswered":0,"advisorMedianSeconds":null,"anyMedianSeconds":null}""", series[2]);

        var advisors = report.GetProperty("advisors").EnumerateArray().ToArray();
        Assert.Equal(3, advisors.Length);
        Assert.Equal(["memberId", "displayName", "answered", "medianSeconds", "answeredUnder15mRatio", "pending", "resolvedWithoutReply"], Keys(advisors[0]));
        Assert.Equal(laura, advisors[0].GetProperty("memberId").GetGuid());
        Assert.Equal("Laura Gómez", advisors[0].GetProperty("displayName").GetString());
        Assert.Equal(3, advisors[0].GetProperty("answered").GetInt32());
        Assert.Equal(600, advisors[0].GetProperty("medianSeconds").GetInt64());
        Assert.Equal(2.0 / 3.0, advisors[0].GetProperty("answeredUnder15mRatio").GetDouble(), 6);
        Assert.Equal(pedro, advisors[1].GetProperty("memberId").GetGuid());
        Assert.Equal("Pedro Ruiz", advisors[1].GetProperty("displayName").GetString());
        Assert.Equal(1800, advisors[1].GetProperty("medianSeconds").GetInt64());
        Assert.Equal(
            """{"memberId":null,"displayName":"Sin asignar","answered":0,"medianSeconds":null,"answeredUnder15mRatio":null,"pending":0,"resolvedWithoutReply":1}""",
            advisors[2].GetRawText());

        Assert.Equal(1, (await GetOkAsync(f, "from=2026-10-05&to=2026-10-11&groupBy=week")).GetProperty("series").GetArrayLength());
        Assert.Equal(0, (await GetOkAsync(f, Week + "&channel=Instagram")).GetProperty("anyReply").GetProperty("answered").GetInt32());

        // El reporte de hoy no gana campos: sus once claves, en su orden.
        var summary = JsonDocument.Parse(await f.Client.GetStringAsync(f.Url(Week), Ct)).RootElement;
        Assert.Equal(
            ["period", "previous", "businessHoursApplied", "totals", "series", "firstResponse", "advisorResponse", "advisors", "channelsWithData", "chatbots", "attendedContacts"],
            Keys(summary));
    }

    [Fact]
    public async Task WithoutThePermissionOrTheModuleItIsForbidden()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        using var other = await ArrangeAsync(database, enableMessaging: false, line: 2);

        using var noPermission = CreateClient(f.Factory, f.Tenant.OwnerUserId, f.Tenant.TenantId);
        Assert.Equal(HttpStatusCode.Forbidden, (await noPermission.GetAsync(Url(f, Week), Ct)).StatusCode);

        // Con el permiso, pero en otro tenant: 403 y nunca 404.
        var crossTenant = await other.Client.GetAsync(Url(f, Week), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, crossTenant.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemAsync(crossTenant)).Code);

        var moduleOff = await other.Client.GetAsync(Url(other, Week), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, moduleOff.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", (await ProblemAsync(moduleOff)).Code);
    }

    [Fact]
    public async Task BadFiltersAndLongRangesAreUnprocessable()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);

        foreach (var (query, key) in new[]
        {
            ("to=2026-10-11&groupBy=day", "from"), ("from=2026-10-05&groupBy=day", "to"), ("from=2026-10-12&to=2026-10-11&groupBy=day", "from"),
            ("from=2026-10-05&to=2026-10-11&groupBy=year", "groupBy"), (Week + "&channel=Telegram", "channel"),
        })
        {
            var invalid = await f.Client.GetAsync(Url(f, query), Ct);
            Assert.True(invalid.StatusCode == HttpStatusCode.UnprocessableEntity, query);
            var problem = await ProblemAsync(invalid);
            Assert.Equal("validation.failed", problem.Code);
            Assert.Contains(key, problem.ErrorKeys);
        }

        // D-11: 92 días, 53 semanas (lunes 2025-10-06 a domingo 2026-10-11) y 12 meses; uno más en cada agrupación.
        foreach (var query in new[]
        {
            "from=2026-01-01&to=2026-04-02&groupBy=day", "from=2025-10-06&to=2026-10-11&groupBy=week", "from=2025-11-01&to=2026-10-31&groupBy=month",
        })
        {
            await GetOkAsync(f, query);
        }

        foreach (var query in new[]
        {
            "from=2026-01-01&to=2026-04-03&groupBy=day", "from=2025-10-06&to=2026-10-12&groupBy=week", "from=2025-11-01&to=2026-11-01&groupBy=month",
        })
        {
            var tooLong = await f.Client.GetAsync(Url(f, query), Ct);
            Assert.True(tooLong.StatusCode == HttpStatusCode.UnprocessableEntity, query);
            Assert.Equal("messaging.report.range_too_large", (await ProblemAsync(tooLong)).Code);
        }

        // El tope de summary sigue en 24 meses.
        Assert.Equal(HttpStatusCode.OK, (await f.Client.GetAsync(f.Url("from=2024-11-01&to=2026-10-31&groupBy=month"), Ct)).StatusCode);
    }

    [Fact]
    public async Task TheWaitsReportDoesNotLeakAcrossTenants()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var mine = await ArrangeAsync(database);
        using var other = await ArrangeAsync(database, line: 2);
        await InboundAsync(other, await ConversationAsync(other, "573000000122", Bog(10, 8, 9)), Bog(10, 8, 9));

        var empty = await GetOkAsync(mine, Week);
        Assert.Equal(0, empty.GetProperty("advisorReply").GetProperty("pending").GetInt32());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("advisorReply").GetProperty("medianSeconds").ValueKind);
        Assert.Equal(0, empty.GetProperty("advisors").GetArrayLength());
        Assert.Equal(7, empty.GetProperty("series").GetArrayLength());
        Assert.Equal(1, (await GetOkAsync(other, Week)).GetProperty("advisorReply").GetProperty("pending").GetInt32());
    }
}
