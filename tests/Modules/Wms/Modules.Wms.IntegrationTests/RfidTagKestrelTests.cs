using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Las etiquetas RFID (spec 971) contra Kestrel: el tope de cuerpo lo aplica el servidor y <c>TestServer</c> lo ignora.</summary>
public sealed class RfidTagKestrelTests
{
    private const int BodyLimit = 131_072;
    private const string Epc = "E28011700000021902C74370";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ABodyOverTheLimitIs413WithoutABody()
    {
        var (database, factory) = await OpenKestrelAsync();
        await using var _ = new OwnHost(factory, database);
        var s = await ArrangeTagsAsync(factory);
        var lookup = $$"""{"epcs":["{{Epc}}"]}""";
        var assign = JsonSerializer.Serialize(new { variantId = s.Food, epcs = new[] { Epc }, reassign = false });
        (string Name, string Url, string Json, string? Key)[] routes =
        [
            ("lookup", $"{TagsUrl()}/lookup", lookup, null),
            ("assign", TagsUrl(), assign, "0f0b6d1e-6f55-5f0a-9d0e-3f2f4b7a9c11"),
        ];

        List<string> answers = [];
        foreach (var route in routes)
        {
            foreach (var chunked in new[] { false, true })
            {
                var answer = await PostAsync(s.Manager, route.Url, Padded(route.Json, BodyLimit + 1), chunked, route.Key);
                answers.Add($"{route.Name} {(chunked ? "chunked" : "content-length")}: {answer}");
            }
        }

        string[] expected =
        [
            "lookup content-length: 413 []",
            "lookup chunked: 413 []",
            "assign content-length: 413 []",
            "assign chunked: 413 []",
        ];
        // El mensaje lista las cuatro respuestas: Assert.Equal sólo muestra la primera distinta.
        Assert.True(expected.SequenceEqual(answers), string.Join(Environment.NewLine, answers));

        // El tope es ése y no otro.
        var atTheLimit = await PostAsync(s.Manager, routes[0].Url, Padded(lookup, BodyLimit), chunked: false, key: null);
        Assert.StartsWith("200 ", atTheLimit, StringComparison.Ordinal);

        // El orden frente a los otros rechazos: 413 gana al 428 sin Idempotency-Key, y el 403 gana al 413.
        using var reader = CreateReader(factory);
        Assert.Equal("413 []", await PostAsync(s.Manager, TagsUrl(), Padded(assign, BodyLimit + 1), chunked: false, key: null));
        Assert.StartsWith(
            "403 ", await PostAsync(reader, TagsUrl(), Padded(assign, BodyLimit + 1), chunked: false, key: null), StringComparison.Ordinal);

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.rfid_tags"));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operation_receipts"));
    }

    // Sin umbral de tiempo: la medida se escribe en la salida y depende del equipo.
    [Fact]
    public async Task TheLargestValidBatchPassesAndReportsItsTime()
    {
        var (database, factory) = await OpenKestrelAsync();
        await using var _ = new OwnHost(factory, database);
        var s = await ArrangeTagsAsync(factory);
        var longest = Epcs(length: 124, prefix: "E280");
        var common = Epcs(length: 24, prefix: "3034");
        await AssignAsync(s.Manager, s.Food, [Epc]);

        foreach (var (length, epcs) in new[] { (124, longest), (24, common) })
        {
            var clock = Stopwatch.StartNew();
            var assignment = await AssignAsync(s.Manager, s.Food, epcs);
            clock.Stop();

            Assert.Equal(500, assignment.Assigned);
            TestContext.Current.TestOutputHelper!.WriteLine(
                $"500 EPC nuevos de {length} caracteres: {clock.ElapsedMilliseconds} ms");
        }

        Assert.Equal(500, (await LookupAsync(s.Manager, longest)).Count);
    }

    // 500 EPC distintos de ese largo: el prefijo y el número, con ceros en medio.
    private static string[] Epcs(int length, string prefix) =>
        [.. Enumerable.Range(1, 500).Select(number => prefix + number.ToString("X", CultureInfo.InvariantCulture).PadLeft(length - prefix.Length, '0'))];

    // Host propio: Kestrel en vez de TestServer, que ignora el tope de cuerpo.
    private static async Task<(TestDatabase Database, QepApiFactory Factory)> OpenKestrelAsync()
    {
        var database = await StartDatabaseAsync();
        var factory = new QepApiFactory(database.GetConnectionString(), pooled: true);
        return await DisposeOnFailureAsync(() => DisposeHostAsync(factory, database), async () =>
        {
            factory.UseKestrel(0);
            await SeedTenantAsync(factory);
            return (database, factory);
        });
    }

    // Los espacios van antes de la llave final: sigue siendo JSON válido y hay que leerlo entero.
    private static byte[] Padded(string json, int length) =>
        Encoding.UTF8.GetBytes(json[..^1] + new string(' ', length - Encoding.UTF8.GetByteCount(json)) + '}');

    /// <summary>El estado y el cuerpo de la respuesta, como <c>413 []</c>.</summary>
    private static async Task<string> PostAsync(HttpClient client, string url, byte[] body, bool chunked, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = chunked ? new UnsizedContent(body) : new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TransferEncodingChunked = chunked;
        // Sin esto, Kestrel puede cerrar la conexión mientras el cliente todavía escribe.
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

    private sealed class OwnHost(QepApiFactory factory, TestDatabase database) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => DisposeHostAsync(factory, database);
    }
}
