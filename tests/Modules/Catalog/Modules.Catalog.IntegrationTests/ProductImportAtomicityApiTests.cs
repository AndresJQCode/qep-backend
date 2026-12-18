using System.Net;
using System.Net.Http.Json;
using ClosedXML.Excel;
using Modules.Catalog.Application;
using Npgsql;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// La confirmación de la importación de productos es una sola transacción (tarjeta 549, CA-7): si el guardado falla a mitad, ninguna
/// alta ni ningún cambio del archivo queda. Base y host propios porque la prueba deja DDL (un trigger) en la base.
/// </summary>
public sealed class ProductImportAtomicityApiTests
{
    private const string TenantId = "01900000-0000-7000-8000-0000000000d1";
    private const string SubjectId = "01900000-0000-7000-8000-0000000000d2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] ManagePermissions = [CatalogPermissions.ProductRead, CatalogPermissions.ProductManage];

    [Fact]
    public async Task AFailureWhileSavingLeavesNothingWritten()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', ManagePermissions));

        var created = await client.PostAsJsonAsync(
            ProductsUrl, ProductBodies.Create("Vela de soja", "VEL-001", CopPricing(45_000m)), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var seeded = (await created.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;

        // Una falla de base que no es de dominio, a pedido: un trigger que rechaza el INSERT de un producto llamado «Falla». Es lo más
        // cerca de un error real (red, una constraint que nadie tradujo) sin tocar el código.
        await ExecuteAsync(
            database,
            """
            CREATE FUNCTION public.qep_test_fail() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.name = 'Falla' THEN RAISE EXCEPTION 'forced failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER qep_test_fail BEFORE INSERT ON catalog.products FOR EACH ROW EXECUTE FUNCTION public.qep_test_fail();
            """);

        // Dos altas (la segunda es la que la base rechaza) y un cambio de precio a un producto que ya existe.
        var file = Workbook(
            ["Código", "Producto", "Precio base COP"],
            ["NEW-001", "Primera", "1000"],
            ["NEW-002", "Falla", "2000"],
            ["VEL-001", "Vela de soja", "50000"]);

        var response = await client.PostAsync($"{ProductsUrl}/import", Upload(file), Ct);

        Assert.False(response.IsSuccessStatusCode, $"La confirmación no debía responder {(int)response.StatusCode}.");

        // Ni la alta que sí entraba ni el cambio de precio quedaron: todo o nada.
        Assert.Empty(await FindByCodeAsync(client, "NEW-001"));
        Assert.Empty(await FindByCodeAsync(client, "NEW-002"));
        var after = (await (await client.GetAsync($"{ProductsUrl}/{seeded.Id}", Ct)).Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        Assert.Equal((seeded.Version, 45_000m), (after.Version, after.Only().Prices["COP"]));
        Assert.Equal(0L, await ScalarAsync(database, "SELECT count(*) FROM catalog.product_price_changes"));
        Assert.Equal(1L, await ScalarAsync(database, "SELECT count(*) FROM catalog.products"));
    }

    private static string ProductsUrl => $"/api/v1/tenants/{TenantId}/catalog/products";

    private static object CopPricing(decimal cop) => new { prices = new Dictionary<string, decimal> { ["COP"] = cop } };

    private static async Task<IReadOnlyList<ProductListItemDto>> FindByCodeAsync(HttpClient client, string code)
    {
        var response = await client.GetAsync($"{ProductsUrl}?code={Uri.EscapeDataString(code)}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductsResponse>(Ct))!.Items.ToArray();
    }

    private static byte[] Workbook(string[] headers, params string?[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Productos");
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
        }

        for (var row = 0; row < rows.Length; row++)
        {
            for (var column = 0; column < rows[row].Length; column++)
            {
                if (rows[row][column] is { } text)
                {
                    sheet.Cell(row + 2, column + 1).Value = text;
                }
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static MultipartFormDataContent Upload(byte[] content)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(file, "file", "productos.xlsx");
        return form;
    }

    private static async Task ExecuteAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> ScalarAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
