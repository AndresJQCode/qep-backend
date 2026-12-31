using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El registro de etiquetas RFID (spec 967) por HTTP y contra Postgres: contrato, idempotencia, carrera, tenant y
/// auditoría.</summary>
public sealed class RfidTagApiTests
{
    private const string First = "E28011700000021902C74370";
    private const string Second = "E28011700000021902C74371";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string TagsUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/rfid-tags";

    private sealed record Setup(HttpClient Manager, Guid Food, Guid Sand, Guid MemberId);

    private static async Task<Setup> ArrangeTagsAsync(QepApiFactory factory)
    {
        var memberId = await SeedCallerMembershipAsync(factory);
        var food = await CreateVariantAsync(factory, "CX-20", null, [12], name: "Cuido X");
        var sand = await CreateVariantAsync(factory, "AY-5", null, [12], name: "Arena Y");
        return new Setup(CreateManager(factory), food, sand, memberId);
    }

    private static async Task<HttpResponseMessage> AssignRawAsync(
        HttpClient client, Guid variantId, string[] epcs, bool reassign = false, string? key = null, string tenantId = TenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TagsUrl(tenantId))
        {
            Content = JsonContent.Create(new { variantId, epcs, reassign }),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<RfidTagAssignmentDto> AssignAsync(
        HttpClient client, Guid variantId, string[] epcs, bool reassign = false, string tenantId = TenantId) =>
        await ReadAsync<RfidTagAssignmentDto>(await AssignRawAsync(client, variantId, epcs, reassign, tenantId: tenantId));

    private static Task<HttpResponseMessage> LookupRawAsync(HttpClient client, string[] epcs, string tenantId = TenantId) =>
        client.PostAsJsonAsync($"{TagsUrl(tenantId)}/lookup", new { epcs }, Ct);

    private static async Task<IReadOnlyList<RfidTagDto>> LookupAsync(HttpClient client, string[] epcs, string tenantId = TenantId) =>
        (await ReadAsync<RfidTagLookupDto>(await LookupRawAsync(client, epcs, tenantId))).Items;

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    // El recibo se guarda en jsonb: la repetición es el mismo documento, no los mismos bytes.
    private static async Task AssertSameJsonAsync(HttpResponseMessage expected, HttpResponseMessage actual)
    {
        var (first, second) = (await BodyAsync(expected), await BodyAsync(actual));
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(first), JsonNode.Parse(second)),
            $"Expected the same JSON document.{Environment.NewLine}{first}{Environment.NewLine}{second}");
    }

    // Lo que asociar una etiqueta nunca toca.
    private static Task<string> StockSnapshotAsync(TestDatabase database) =>
        ScalarAsync<string>(
            database,
            """
            SELECT (SELECT count(*) FROM wms.stock_movements) || '|'
                || (SELECT coalesce(string_agg(b::text, ';' ORDER BY b.id), '') FROM wms.stock_balances b) || '|'
                || (SELECT count(*) FROM wms.serial_units) || '|'
                || (SELECT coalesce(string_agg(i::text, ';' ORDER BY i.id), '') FROM wms.identifiers i) || '|'
                || (SELECT coalesce(string_agg(h::text, ';' ORDER BY h.id), '') FROM wms.handling_units h)
            """);

    [Fact]
    public async Task TagsAreAssignedAndLookedUpWithTheirProduct()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        await PostedAsync(s.Manager, s, s.BinA, 5m);
        var before = await StockSnapshotAsync(database);

        var assignment = await AssignAsync(s.Manager, s.VariantId, [First, Second]);
        var items = await LookupAsync(s.Manager, [First.ToLowerInvariant(), Second, "ABCD"]);

        Assert.Equal((2, 0, 0), (assignment.Assigned, assignment.Unchanged, assignment.Conflicts.Count));
        Assert.Equal([First, Second], items.Select(item => item.Epc));
        Assert.All(items, item => Assert.Equal((s.VariantId, "Producto", "V1"), (item.VariantId, item.ProductName, item.Code)));
        var variant = (await s.Manager.GetFromJsonAsync<WmsVariantPageDto>($"{WmsUrl()}/variants?search=V1", Ct))!.Items.Single();
        Assert.All(items, item => Assert.Equal(variant.VariantName, item.VariantName));
        Assert.Equal(before, await StockSnapshotAsync(database));
    }

    [Fact]
    public async Task ReassignChangesTheProductAndAuditsThePreviousOne()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        await AssignAsync(s.Manager, s.Food, [First]);

        var conflict = await AssignAsync(s.Manager, s.Sand, [First]);
        var moved = await AssignAsync(s.Manager, s.Sand, [First], reassign: true);

        Assert.Equal((s.Food, "Cuido X"), (Assert.Single(conflict.Conflicts).VariantId, conflict.Conflicts[0].ProductName));
        Assert.Equal((1, 0), (moved.Assigned, moved.Conflicts.Count));
        Assert.Equal(s.Sand, Assert.Single(await LookupAsync(s.Manager, [First])).VariantId);
        Assert.Equal(
            $"{s.Food}|{First}",
            await ScalarAsync<string>(
                database,
                """
                SELECT (changed_fields ->> 'previousVariantId') || '|' || (changed_fields ->> 'epcs')
                FROM audit.entries WHERE action = 'wms.rfid_tag.reassigned' AND resource_id = @id
                """,
                ("id", s.Sand.ToString())));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.rfid_tag.assigned", s.Food.ToString()));
    }

    [Fact]
    public async Task BadRequestsAnswerTheirCode()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeTagsAsync(factory);

        async Task AssertFieldAsync(HttpResponseMessage response, string field)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("validation.failed", await CodeOfAsync(response));
            using var document = JsonDocument.Parse(await BodyAsync(response));
            Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), await BodyAsync(response));
        }

        var tooMany = Enumerable.Repeat("ABCD", 501).ToArray();
        await AssertFieldAsync(await LookupRawAsync(s.Manager, []), "epcs");
        await AssertFieldAsync(await AssignRawAsync(s.Manager, s.Food, []), "epcs");
        await AssertFieldAsync(await AssignRawAsync(s.Manager, s.Food, tooMany), "epcs");
        await AssertFieldAsync(await AssignRawAsync(s.Manager, s.Food, ["ABCD", "XYZ"]), "epcs[1]");

        var unknown = await AssignRawAsync(s.Manager, Guid.CreateVersion7(), [First]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal("wms.profile.variant_unknown", await CodeOfAsync(unknown));

        var withoutKey = await s.Manager.PostAsJsonAsync(TagsUrl(), new { variantId = s.Food, epcs = new[] { First } }, Ct);
        Assert.Equal(HttpStatusCode.PreconditionRequired, withoutKey.StatusCode);
        Assert.Equal("wms.idempotency_key_required", await CodeOfAsync(withoutKey));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.rfid_tags"));
    }

    [Fact]
    public async Task EachRouteNeedsItsPermission()
    {
        await using var lease = await RentAsync();
        var (_, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        using var operatorOnly = CreateClient(factory, SubjectId, TenantId, WmsPermissions.ReceiptPerform);
        using var readerOnly = CreateReader(factory);

        var lookup = await LookupRawAsync(operatorOnly, [First]);
        var assign = await AssignRawAsync(readerOnly, s.Food, [First]);

        Assert.Equal(HttpStatusCode.Forbidden, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, assign.StatusCode);
    }

    [Fact]
    public async Task TheSameKeyAndBodyReplayWithoutWritingAgain()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        const string key = "b72d8fb5-23ea-56d6-a974-c4d8757d9bf8";

        var first = await AssignRawAsync(s.Manager, s.Food, [First], key: key);
        await AssignAsync(s.Manager, s.Sand, [First], reassign: true);
        var replay = await AssignRawAsync(s.Manager, s.Food, [First], key: key);
        var other = await AssignRawAsync(s.Manager, s.Food, [Second], key: key);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        await AssertSameJsonAsync(first, replay);
        Assert.Equal(s.Sand, Assert.Single(await LookupAsync(s.Manager, [First])).VariantId);
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("wms.idempotency_key_reused", await CodeOfAsync(other));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.rfid_tags"));
    }

    [Fact]
    public async Task TwoSimultaneousRequestsWithTheSameKeyAnswerTheSame()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        const string key = "575a63f4-5eeb-5b3e-9681-6e7c9a79448d";

        var responses = await Task.WhenAll(
            AssignRawAsync(s.Manager, s.Food, [First, Second], key: key),
            AssignRawAsync(s.Manager, s.Food, [First, Second], key: key));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        await AssertSameJsonAsync(responses[0], responses[1]);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operation_receipts"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.rfid_tag.assigned", s.Food.ToString()));
    }

    // La carrera de verdad: un scope retiene el candado con la etiqueta sin confirmar. Task.WhenAll solo podría pasar sin candado.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondPhoneWaitsAndGetsTheTagAsAConflict(bool sameVariant)
    {
        await using var lease = await RentAsync();
        var (_, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        var tenantId = Guid.Parse(TenantId);
        Assert.Empty(await LookupAsync(s.Manager, [First]));

        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await unitOfWork.LockAsync(RfidTagLock.KeyFor(tenantId), Ct);
        scope.ServiceProvider.GetRequiredService<IRfidTagRepository>().AddRange(
            [RfidTag.Create(Guid.CreateVersion7(), tenantId, First, s.Food, s.MemberId, DateTimeOffset.UtcNow)]);

        var second = AssignRawAsync(s.Manager, sameVariant ? s.Food : s.Sand, [First]);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        Assert.False(second.IsCompleted, "The second request did not wait for the lock.");
        await unitOfWork.SaveChangesAsync(Ct);

        var assignment = await ReadAsync<RfidTagAssignmentDto>(await second);
        Assert.Equal(0, assignment.Assigned);
        Assert.Equal(sameVariant ? 1 : 0, assignment.Unchanged);
        Assert.Equal(sameVariant ? [] : [s.Food], assignment.Conflicts.Select(conflict => conflict.VariantId));
    }

    [Fact]
    public async Task OverlappingBatchesInOppositeOrderNeverFail()
    {
        await using var lease = await RentAsync();
        var (_, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        var epcs = Enumerable.Range(1, 200).Select(number => $"E280{number:X4}").ToArray();

        var results = await Task.WhenAll(
            AssignAsync(s.Manager, s.Food, epcs),
            AssignAsync(s.Manager, s.Sand, [.. epcs.Reverse()]));

        Assert.Equal(200, results.Sum(result => result.Assigned));
        Assert.Equal(200, results.Sum(result => result.Conflicts.Count));
    }

    [Fact]
    public async Task AnotherTenantNeitherSeesNorClashesWithATag()
    {
        await using var lease = await RentAsync();
        var (_, factory) = lease;
        var s = await ArrangeTagsAsync(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var theirs = await CreateVariantAsync(factory, "CX-20", null, [12], name: "Cuido ajeno", tenantId: OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        await AssignAsync(s.Manager, s.Food, [First]);

        Assert.Empty(await LookupAsync(other, [First], OtherTenantId));
        var assignment = await AssignAsync(other, theirs, [First], tenantId: OtherTenantId);
        var crossed = await LookupRawAsync(other, [First]);

        Assert.Equal((1, 0), (assignment.Assigned, assignment.Conflicts.Count));
        Assert.Equal(s.Food, Assert.Single(await LookupAsync(s.Manager, [First])).VariantId);
        Assert.Equal(theirs, Assert.Single(await LookupAsync(other, [First], OtherTenantId)).VariantId);
        Assert.Equal(HttpStatusCode.Forbidden, crossed.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(crossed));
    }
}
