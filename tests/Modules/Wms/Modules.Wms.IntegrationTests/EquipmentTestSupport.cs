using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Lo que comparten las pruebas de tipos de equipo y de equipos de picking (spec 2026-12-07 §6.2).</summary>
internal static class EquipmentTestSupport
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string TypesUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/equipment-types";

    public static string EquipmentUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/equipment";

    /// <summary>Las escrituras de WMS exigen la cabecera del cliente web.</summary>
    public static HttpRequestMessage Write(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-Qep-Client", "web");
        return request;
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public static async Task<JsonElement> ListTypesAsync(HttpClient client, string tenantId = TenantId) =>
        await JsonAsync(await client.GetAsync(TypesUrl(tenantId), Ct), HttpStatusCode.OK);

    /// <summary>El id de un tipo del catálogo del tenant, por nombre.</summary>
    public static async Task<Guid> TypeIdAsync(HttpClient client, string name, string tenantId = TenantId)
    {
        var items = (await ListTypesAsync(client, tenantId)).GetProperty("items").EnumerateArray();
        return items.Single(item => item.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();
    }

    public static async Task<JsonElement> CreateTypeAsync(HttpClient client, string name) =>
        await JsonAsync(await client.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name }), Ct), HttpStatusCode.Created);

    public static object EquipmentBody(
        string code,
        Guid typeId,
        string name = "Carro 1",
        int quantity = 3,
        string status = "Active",
        object? basePosition = null,
        string[]? restrictions = null,
        string[]? pickingModes = null,
        long? version = null) =>
        new
        {
            code,
            name,
            typeId,
            quantity,
            maxWeightKg = 150.5m,
            maxVolumeL = 200m,
            lengthCm = 120m,
            widthCm = 60m,
            heightCm = 90m,
            compartments = 4,
            restrictions = restrictions ?? ["FloorLevelOnly", "NoFragile"],
            pickingModes = pickingModes ?? ["BatchSortOnCart", "SingleOrder"],
            status,
            basePosition,
            version,
        };

    public static async Task<JsonElement> CreateEquipmentAsync(
        HttpClient client, Guid warehouseId, string code, Guid typeId, string name = "Carro 1", string status = "Active") =>
        await JsonAsync(
            await client.SendAsync(Write(HttpMethod.Post, EquipmentUrl(warehouseId), EquipmentBody(code, typeId, name, status: status)), Ct),
            HttpStatusCode.Created);

    public static async Task<JsonElement> ListEquipmentAsync(HttpClient client, Guid warehouseId) =>
        await JsonAsync(await client.GetAsync(EquipmentUrl(warehouseId), Ct), HttpStatusCode.OK);

    public static string[] StringsOf(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];
}
