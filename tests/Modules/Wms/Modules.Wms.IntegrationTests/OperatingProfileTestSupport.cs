using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Lo que comparten las pruebas del perfil operativo de la bodega (spec 2026-12-07 §9.2): rutas, clientes por permiso, un
/// cuerpo válido por defecto y los helpers de lectura.</summary>
internal static class OperatingProfileTestSupport
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string ProfileUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/operating-profile";

    public static string FactsUrl(Guid warehouseId, string tenantId = TenantId) => $"{ProfileUrl(warehouseId, tenantId)}/facts";

    public static string VersionsUrl(Guid warehouseId, string tenantId = TenantId) => $"{ProfileUrl(warehouseId, tenantId)}/versions";

    public static string ActivateUrl(Guid warehouseId, int number, string tenantId = TenantId) =>
        $"{VersionsUrl(warehouseId, tenantId)}/{number}/activate";

    public static string DiagnosisUrl(Guid warehouseId, string tenantId = TenantId) => $"{ProfileUrl(warehouseId, tenantId)}/diagnosis";

    public static string SimulationsUrl(Guid warehouseId, string tenantId = TenantId) => $"{ProfileUrl(warehouseId, tenantId)}/simulations";

    /// <summary>Un <c>POST</c> que no escribe (diagnóstico y simulación): sin <c>Idempotency-Key</c>.</summary>
    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Client", "web");
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Quien ve y configura el perfil: sólo los dos permisos nuevos (la bodega se crea con <c>CreateManager</c>).</summary>
    public static HttpClient CreateIntelligence(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, WmsPermissions.IntelligenceRead, WmsPermissions.IntelligenceManage);

    public static HttpClient CreateIntelligenceReader(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, WmsPermissions.IntelligenceRead);

    /// <summary>Un perfil válido: todas las listas, <c>sorting</c> y <c>overrides</c> nulos. <paramref name="edit"/> cambia lo que
    /// la prueba necesita; el diccionario conserva el nombre camelCase de cada campo.</summary>
    public static Dictionary<string, object?> ValidProfile(Action<Dictionary<string, object?>>? edit = null)
    {
        var profile = new Dictionary<string, object?>
        {
            ["overrides"] = null,
            ["cutoffTimes"] = new[] { "10:00", "15:30" },
            ["cutoffMarginMin"] = 30,
            ["maxGroupWaitMin"] = 20,
            ["pickFromLocationTypes"] = new[] { "Bin" },
            ["allocation"] = "Fifo",
            ["equipmentIds"] = Array.Empty<Guid>(),
            ["sorting"] = null,
            ["operators"] = Array.Empty<object>(),
            ["rules"] = new[] { "NoFragileWithBulky" },
            ["splitPolicy"] = "SplitAny",
            ["goals"] = OperatingProfileCatalog.Goals.ToArray(),
        };
        edit?.Invoke(profile);
        return profile;
    }

    /// <summary>Un operario que recoge, sin turno, sin zonas elegidas (son todas) y sin tipos de equipo: el mínimo para que activar no
    /// bloquee por <c>no_operator_for_zone</c> (D-3).</summary>
    public static object Picker(Guid memberId) =>
        new { memberId, picks = true, shiftId = (Guid?)null, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = Array.Empty<Guid>() };

    /// <summary>Una estrategia vigente para ese perfil: la huella es la que el servidor calculará. Activar la exige.</summary>
    public static object StrategyFor(IReadOnlyDictionary<string, object?> profile)
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var request = JsonSerializer.Deserialize<OperatingProfileSettingsRequest>(JsonSerializer.Serialize(profile, web), web)!;
        return new
        {
            mode = "BatchSortAfter",
            grouping = "Proximity",
            route = "SShape",
            assignment = "ByZone",
            groupSize = 6,
            fingerprint = OperatingProfileFingerprint.Of(request),
        };
    }

    /// <summary>Un perfil sin la clave <c>strategy</c> se manda con una vigente, para que activar no la exija en cada prueba; la que
    /// quiere un perfil sin estrategia pone <c>profile["strategy"] = null</c>.</summary>
    public static HttpRequestMessage SaveRequest(Guid warehouseId, object? profile, bool activate = false, string? key = null, string tenantId = TenantId)
    {
        if (profile is Dictionary<string, object?> draft && !draft.ContainsKey("strategy"))
        {
            profile = new Dictionary<string, object?>(draft) { ["strategy"] = StrategyFor(draft) };
        }

        var request = new HttpRequestMessage(HttpMethod.Post, VersionsUrl(warehouseId, tenantId))
        {
            Content = JsonContent.Create(new { profile, activate }),
        };
        request.Headers.Add("X-Qep-Client", "web");
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return request;
    }

    public static HttpRequestMessage ActivateRequest(Guid warehouseId, int number, string tenantId = TenantId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ActivateUrl(warehouseId, number, tenantId));
        request.Headers.Add("X-Qep-Client", "web");
        return request;
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public static async Task<JsonElement> ReadProfileAsync(HttpClient client, Guid warehouseId) =>
        await JsonAsync(await client.GetAsync(ProfileUrl(warehouseId), Ct), HttpStatusCode.OK);

    /// <summary>Guarda (y activa si se pide) con la clave de idempotencia fresca y devuelve la lectura entera.</summary>
    public static async Task<JsonElement> SaveAsync(
        HttpClient client, Guid warehouseId, object? profile = null, bool activate = false) =>
        await JsonAsync(
            await client.SendAsync(SaveRequest(warehouseId, profile ?? ValidProfile(), activate), Ct), HttpStatusCode.Created);

    public static async Task<JsonElement> ActivateAsync(HttpClient client, Guid warehouseId, int number) =>
        await JsonAsync(await client.SendAsync(ActivateRequest(warehouseId, number), Ct), HttpStatusCode.OK);

    public static JsonElement VersionOf(JsonElement reading, int number) =>
        reading.GetProperty("versions").EnumerateArray().Single(version => version.GetProperty("number").GetInt32() == number);

    public static string[] StringsOf(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    public static string[] ErrorKeysOf(JsonElement problem) =>
        [.. problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];
}
