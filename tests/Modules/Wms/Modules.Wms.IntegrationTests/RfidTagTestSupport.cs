using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Lo que comparten las pruebas de las etiquetas RFID (specs 967 y 971): la preparación y las dos rutas.</summary>
internal static class RfidTagTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string TagsUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/rfid-tags";

    public sealed record Setup(HttpClient Manager, Guid Food, Guid Sand, Guid MemberId);

    public static async Task<Setup> ArrangeTagsAsync(QepApiFactory factory)
    {
        var memberId = await SeedCallerMembershipAsync(factory);
        var food = await CreateVariantAsync(factory, "CX-20", null, [12], name: "Cuido X");
        var sand = await CreateVariantAsync(factory, "AY-5", null, [12], name: "Arena Y");
        return new Setup(CreateManager(factory), food, sand, memberId);
    }

    public static async Task<HttpResponseMessage> AssignRawAsync(
        HttpClient client, Guid variantId, string[] epcs, bool reassign = false, string? key = null, string tenantId = TenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TagsUrl(tenantId))
        {
            Content = JsonContent.Create(new { variantId, epcs, reassign }),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    public static async Task<RfidTagAssignmentDto> AssignAsync(
        HttpClient client, Guid variantId, string[] epcs, bool reassign = false, string tenantId = TenantId) =>
        await ReadAsync<RfidTagAssignmentDto>(await AssignRawAsync(client, variantId, epcs, reassign, tenantId: tenantId));

    public static Task<HttpResponseMessage> LookupRawAsync(HttpClient client, string[] epcs, string tenantId = TenantId) =>
        client.PostAsJsonAsync($"{TagsUrl(tenantId)}/lookup", new { epcs }, Ct);

    public static async Task<IReadOnlyList<RfidTagDto>> LookupAsync(HttpClient client, string[] epcs, string tenantId = TenantId) =>
        (await ReadAsync<RfidTagLookupDto>(await LookupRawAsync(client, epcs, tenantId))).Items;

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }
}
