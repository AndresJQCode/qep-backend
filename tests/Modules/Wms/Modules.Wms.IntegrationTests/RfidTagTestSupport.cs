using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Lo que comparten las pruebas de las etiquetas RFID (specs 967 y 971): la preparación y las dos rutas. Los ayudantes de cuerpo
/// (<see cref="Padded"/> y <see cref="PostAsync"/>) los usa también el conteo por RFID.</summary>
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

    // Los espacios van antes de la llave final: sigue siendo JSON válido y hay que leerlo entero.
    public static byte[] Padded(string json, int length) =>
        Encoding.UTF8.GetBytes(json[..^1] + new string(' ', length - Encoding.UTF8.GetByteCount(json)) + '}');

    /// <summary>El estado y el cuerpo de la respuesta, como <c>413 []</c>.</summary>
    public static async Task<string> PostAsync(HttpClient client, string url, byte[] body, bool chunked, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = chunked ? new UnsizedContent(body) : new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TransferEncodingChunked = chunked;
        // El cliente espera a que el servidor conteste antes de mandar el cuerpo. No evita que lo escriba: lo hace con
        // Content-Length y por trozos, y el 413 le llega igual (medido el 2026-12-31: 1000 peticiones, ningún reset).
        request.Headers.ExpectContinue = true;
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        using var response = await client.SendAsync(request, Ct);
        return $"{(int)response.StatusCode} [{await BodyAsync(response)}]";
    }

    /// <summary>Un cuerpo sin largo declarado: viaja en trozos.</summary>
    private sealed class UnsizedContent(byte[] body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(body).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
