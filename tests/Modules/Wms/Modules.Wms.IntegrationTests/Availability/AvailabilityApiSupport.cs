using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>Las llamadas de la disponibilidad del operario (spec 2026-11-30 §7) que repiten sus pruebas.</summary>
internal static class AvailabilityApiSupport
{
    public const string Device = "zebra-01";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string MeUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/me/availability";

    public static string OperatorsUrl(Guid warehouseId, string tenantId = TenantId) => $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/operators";

    public static Task<HttpResponseMessage> PutRawAsync(
        HttpClient client, string state, Guid? warehouseId, string? reason = null, string? device = Device, string tenantId = TenantId) =>
        client.PutAsJsonAsync(MeUrl(tenantId), new { state, pauseReason = reason, warehouseId, deviceId = device }, Ct);

    public static async Task<JsonElement> PutAsync(HttpClient client, string state, Guid? warehouseId, string? reason = null, string? device = Device)
    {
        var response = await PutRawAsync(client, state, warehouseId, reason, device);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    public static async Task<JsonElement> GetAsync(HttpClient client)
    {
        var response = await client.GetAsync(MeUrl(), Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    public static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    /// <summary>Las claves del mapa <c>errors</c> de un 422 <c>validation.failed</c>.</summary>
    public static async Task<string[]> ErrorKeysAsync(HttpResponseMessage response)
    {
        var body = await JsonOfAsync(response);
        return [.. body.GetProperty("errors").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];
    }
}
