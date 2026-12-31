using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>El conteo por RFID (tarjeta 974) contra Kestrel: el tope de cuerpo lo aplica el servidor y <c>TestServer</c> lo ignora.
/// </summary>
public sealed class RfidCountKestrelTests
{
    private const int BodyLimit = 524_288;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ABodyOverTheLimitIs413()
    {
        // Host propio: necesita Kestrel.
        await using var host = await WmsHost.OpenKestrelAsync();
        var (database, factory) = (host.Database, host.Factory);
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        // Se cierra antes que el host: con Kestrel tiene un socket abierto.
        using var manager = s.Manager;
        var preview = JsonSerializer.Serialize(new { locationId = plan.Rack, epcs = Array.Empty<string>() });
        var submit = JsonSerializer.Serialize(SubmitBody(plan.Rack, []), JsonSerializerOptions.Web);
        (string Name, string Url, string Json, string? Key)[] routes =
        [
            ("preview", $"{CountsUrl(s.WarehouseId)}/preview", preview, null),
            ("submit", CountsUrl(s.WarehouseId), submit, "0f0b6d1e-6f55-5f0a-9d0e-3f2f4b7a9c12"),
        ];

        List<string> answers = [];
        foreach (var route in routes)
        {
            foreach (var chunked in new[] { false, true })
            {
                var answer = await PostAsync(manager, route.Url, Padded(route.Json, BodyLimit + 1), chunked, route.Key);
                answers.Add($"{route.Name} {(chunked ? "chunked" : "content-length")}: {answer}");
            }
        }

        string[] expected =
        [
            "preview content-length: 413 []",
            "preview chunked: 413 []",
            "submit content-length: 413 []",
            "submit chunked: 413 []",
        ];
        Assert.True(expected.SequenceEqual(answers), string.Join(Environment.NewLine, answers));

        // El tope es ése y no otro.
        foreach (var route in routes)
        {
            var atTheLimit = await PostAsync(manager, route.Url, Padded(route.Json, BodyLimit), chunked: false, route.Key);
            Assert.StartsWith("200 ", atTheLimit, StringComparison.Ordinal);
        }
    }

    // Sin umbral de tiempo: la medida se escribe en la salida y depende del equipo.
    [Fact]
    public async Task TheLargestValidCountPasses()
    {
        // Host propio: necesita Kestrel.
        await using var host = await WmsHost.OpenKestrelAsync();
        var plan = await ArrangePlanAsync(host.Database, host.Factory, withLayout: false);
        var s = plan.Setup;
        using var manager = s.Manager;
        string[] epcs =
            [.. Enumerable.Range(1, 2000).Select(number => "E280" + number.ToString("X", CultureInfo.InvariantCulture).PadLeft(120, '0'))];

        var clock = Stopwatch.StartNew();
        var preview = await PreviewAsync(manager, s.WarehouseId, plan.Rack, epcs);
        var previewMs = clock.ElapsedMilliseconds;
        // Lo más grande que cabe en el cuerpo: además, 500 cantidades y 500 «placements» de las mismas 500 variantes.
        var variants = new List<Guid>();
        foreach (var batch in Enumerable.Range(0, 500).Chunk(10))
        {
            variants.AddRange(await Task.WhenAll(batch.Select(number =>
                CreateVariantAsync(host.Factory, $"K-{number:D4}", null, [12], name: $"Producto {number:D4}"))));
        }

        clock.Restart();
        var count = await SubmitAsync(
            manager,
            s.WarehouseId,
            plan.Rack,
            epcs,
            [.. variants.Select(variant => (variant, 1m))],
            [.. variants.Select(variant => (variant, plan.Bin1A))]);
        clock.Stop();

        TestContext.Current.TestOutputHelper!.WriteLine(
            $"2.000 EPC de 124 caracteres: preview {previewMs} ms, envío {clock.ElapsedMilliseconds} ms");
        Assert.Equal((2000, 0), (preview.UnknownTags, preview.Items.Count));
        Assert.Equal((2000, 500), (count.UnknownTags, count.Items.Count));
    }
}
