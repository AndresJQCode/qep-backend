using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using static Modules.Catalog.IntegrationTests.ProductImportFiles;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// La importación de productos desde Excel de punta a punta (tarjeta 549): plantilla, vista previa que no escribe, confirmación todo o
/// nada y errores de archivo. Los archivos se arman con ClosedXML en la prueba. Lo que importa se lee por la API (el detalle del
/// producto) y, donde lo guardado es lo que se prueba, por SQL (el historial de precios).
/// </summary>
public sealed class ProductImportApiTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private string TenantId { get; } = Guid.CreateVersion7().ToString();
    private string OtherTenantId { get; } = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-0000000000c1";
    private const string OtherSubjectId = "01900000-0000-7000-8000-0000000000c2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] ManagePermissions = [CatalogPermissions.ProductRead, CatalogPermissions.ProductManage];

    // Para sembrar una tasa de impuesto antes de importar.
    private static readonly string[] SetupPermissions =
        [CatalogPermissions.ProductRead, CatalogPermissions.ProductManage, CatalogPermissions.TaxRateRead, CatalogPermissions.TaxRateManage];

    private static readonly string[] SizeValues = ["S", "M"];

    private static readonly string[] ReadOnlyPermissions = [CatalogPermissions.ProductRead];

    private static readonly string[] SimpleHeaders = ["Código", "Producto", "Precio base COP"];

    private string ImportUrl => $"/api/v1/tenants/{TenantId}/catalog/products/import";

    private string ProductsUrl => $"/api/v1/tenants/{TenantId}/catalog/products";

    // ---- Plantilla ----

    [Fact]
    public async Task TheTemplateIsAnXlsxWithTheExportHeaders()
    {
        var factory = await sharedHost.StartTestAsync();
        await SeedTenantAsync(factory, TenantId);
        using var client = Client(factory, TenantId, SetupPermissions);
        await CreateProductAsync(client, "Vela", "VEL-001", new { prices = new Dictionary<string, decimal> { ["USD"] = 10m } });
        var rate = await client.PostAsJsonAsync($"/api/v1/tenants/{TenantId}/catalog/tax-rates", new { name = "IVA general", percentage = 19 }, Ct);
        Assert.Equal(HttpStatusCode.Created, rate.StatusCode);

        var response = await client.GetAsync($"{ImportUrl}/template", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExcelContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("plantilla-productos.xlsx", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName);

        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync(Ct)));
        var sheet = workbook.Worksheets.First();
        Assert.Equal("Productos", sheet.Name);
        // Los ocho encabezados de la exportación y una columna por moneda: la moneda por defecto del tenant (COP) y la que ya tiene un
        // precio (USD), en el orden del catálogo de monedas.
        Assert.Equal(
            [
                "Código", "Código de barras", "Producto", "Variante", "Descripción", "Estado", "Tasa de impuesto", "Maneja inventario",
                "Precio base COP", "Precio base USD",
            ],
            sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ToArray());

        var values = workbook.Worksheet("Valores válidos");
        Assert.Equal("IVA general", values.Cell(2, 3).GetString());
        Assert.Equal(3, sheet.DataValidations.Count());
    }

    // ---- Vista previa y confirmación ----

    [Fact]
    public async Task PreviewListsValidRowsAndErrorsAndWritesNothing()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = Client(factory, TenantId, ManagePermissions);
        var seeded = await CreateProductAsync(client, "Vela de soja", "VEL-001", ProductBodies.CopPricing(45_000m));
        var file = Workbook(
            SimpleHeaders,
            ["VEL-001", "Vela de soja", "50000"],
            ["ACE-LAV-30", "Aceite de lavanda", "30000"],
            ["JAB-001", null, "8000"]);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ImportUrl}/preview") { Content = Upload(file) };
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = body.RootElement;
        Assert.Equal("productos.xlsx", root.GetProperty("fileName").GetString());
        Assert.Equal(3, root.GetProperty("totalRows").GetInt32());

        var valid = root.GetProperty("validRows").EnumerateArray().ToArray();
        Assert.Equal(
            [(2, "Vela de soja", "VEL-001", "update"), (3, "Aceite de lavanda", "ACE-LAV-30", "create")],
            valid.Select(row => (
                row.GetProperty("rowNumber").GetInt32(),
                row.GetProperty("product").GetProperty("name").GetString(),
                row.GetProperty("product").GetProperty("code").GetString(),
                row.GetProperty("product").GetProperty("action").GetString())).ToArray());
        Assert.All(valid, row => Assert.Equal(JsonValueKind.Null, row.GetProperty("variantName").ValueKind));

        var error = Assert.Single(root.GetProperty("errors").EnumerateArray());
        Assert.Equal(4, error.GetProperty("rowNumber").GetInt32());
        Assert.Equal("catalog.import.row.name_required", error.GetProperty("code").GetString());
        Assert.Equal("Name", error.GetProperty("field").GetString());
        Assert.Equal("Falta el nombre del producto.", error.GetProperty("message").GetString());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());

        var summary = root.GetProperty("summary");
        Assert.Equal(
            (1, 1, 2),
            (summary.GetProperty("productsToCreate").GetInt32(), summary.GetProperty("productsToUpdate").GetInt32(), summary.GetProperty("variants").GetInt32()));

        // No escribió nada: el producto sigue en su versión y su precio, la alta no existe y no hay historial.
        var after = await GetProductAsync(client, seeded.Id);
        Assert.Equal((seeded.Version, 45_000m), (after.Version, after.Only().Prices["COP"]));
        Assert.Empty(await FindByCodeAsync(client, "ACE-LAV-30"));
        Assert.Empty(await PriceHistoryAsync(Guid.Parse(TenantId)));

        await ApiEvidence.WriteAsync(
            "catalog_products_import_preview.json",
            request,
            new
            {
                file = "productos.xlsx",
                filas = new SeedRow[]
                {
                    new(2, "VEL-001", "Vela de soja", "50000"),
                    new(3, "ACE-LAV-30", "Aceite de lavanda", "30000"),
                    new(4, "JAB-001", null, "8000"),
                },
            },
            response);
    }

    [Fact]
    public async Task ImportCreatesAndUpdatesInOneGo()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = Client(factory, TenantId, ManagePermissions);
        var seeded = await CreateProductAsync(client, "Vela de soja", "VEL-001", ProductBodies.CopPricing(45_000m));
        var file = Workbook(
            SimpleHeaders,
            ["VEL-001", "Vela de soja", "50000"],
            ["ACE-LAV-30", "Aceite de lavanda", "30000"]);

        using var request = new HttpRequestMessage(HttpMethod.Post, ImportUrl) { Content = Upload(file) };
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = body.RootElement;
        Assert.Equal("productos.xlsx", root.GetProperty("fileName").GetString());
        Assert.Equal((2, 2, 0), (root.GetProperty("totalRows").GetInt32(), root.GetProperty("importedCount").GetInt32(), root.GetProperty("errorCount").GetInt32()));
        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.True(root.GetProperty("receivedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));

        // El producto actualizado muestra el precio nuevo y subió su versión una vez; su historial quedó en la tabla.
        var updated = await GetProductAsync(client, seeded.Id);
        Assert.Equal(50_000m, updated.Only().Prices["COP"]);
        Assert.Equal(seeded.Version + 1, updated.Version);
        var change = Assert.Single(await PriceHistoryAsync(Guid.Parse(TenantId)));
        Assert.Equal(("PriceBase", "COP", 45_000m, 50_000m, Guid.Parse(SubjectId)), (change.Field, change.Currency, change.PreviousValue, change.NewValue, change.ChangedBy));

        // La alta existe con su código y su precio, activa y sin opciones.
        var created = Assert.Single(await FindByCodeAsync(client, "ACE-LAV-30"));
        Assert.Equal("Aceite de lavanda", created.Name);
        Assert.True(created.IsActive);
        var detail = await GetProductAsync(client, created.Id);
        Assert.Equal(30_000m, detail.Only().Prices["COP"]);
        Assert.Empty(detail.Options);

        await ApiEvidence.WriteAsync(
            "catalog_products_import_confirm.json",
            request,
            new
            {
                file = "productos.xlsx",
                filas = new SeedRow[]
                {
                    new(2, "VEL-001", "Vela de soja", "50000"),
                    new(3, "ACE-LAV-30", "Aceite de lavanda", "30000"),
                },
            },
            response);
    }

    [Fact]
    public async Task ImportWithARowErrorAnswersRowsInvalidAndWritesNothing()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = Client(factory, TenantId, ManagePermissions);
        var seeded = await CreateProductAsync(client, "Vela de soja", "VEL-001", ProductBodies.CopPricing(45_000m));
        var file = Workbook(
            SimpleHeaders,
            ["VEL-001", "Vela de soja", "50000"],
            ["ACE-LAV-30", "Aceite de lavanda", "30000"],
            ["JAB-001", null, "8000"]);

        using var request = new HttpRequestMessage(HttpMethod.Post, ImportUrl) { Content = Upload(file) };
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("catalog.import.rows_invalid", problem.RootElement.GetProperty("code").GetString());
        // Un código de dominio sin mapa `errors`: los errores de cada fila los da la vista previa.
        Assert.False(problem.RootElement.TryGetProperty("errors", out _));

        // Ninguna fila entró, tampoco las válidas.
        var after = await GetProductAsync(client, seeded.Id);
        Assert.Equal((seeded.Version, 45_000m), (after.Version, after.Only().Prices["COP"]));
        Assert.Empty(await FindByCodeAsync(client, "ACE-LAV-30"));
        Assert.Empty(await PriceHistoryAsync(Guid.Parse(TenantId)));

        await ApiEvidence.WriteAsync(
            "catalog_products_import_rows_invalid.json",
            request,
            new
            {
                file = "productos.xlsx",
                filas = new SeedRow[]
                {
                    new(2, "VEL-001", "Vela de soja", "50000"),
                    new(3, "ACE-LAV-30", "Aceite de lavanda", "30000"),
                    new(4, "JAB-001", null, "8000"),
                },
            },
            response);
    }

    [Fact]
    public async Task AFileOfAnotherTenantsCodesIsNotSeenByThisOne()
    {
        var factory = await sharedHost.StartTestAsync();
        using var other = Client(factory, OtherTenantId, ManagePermissions, OtherSubjectId);
        var foreign = await CreateProductAsync(other, "Vela ajena", "VEL-001", ProductBodies.CopPricing(45_000m), OtherTenantId);
        using var client = Client(factory, TenantId, ManagePermissions);

        var response = await client.PostAsync(ImportUrl, Upload(Workbook(SimpleHeaders, ["VEL-001", "Vela propia", "1000"])), Ct);

        // El código es único por tenant: para éste es un producto nuevo, y el del otro tenant no se toca.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var untouched = await GetProductAsync(other, foreign.Id, OtherTenantId);
        Assert.Equal(("Vela ajena", 45_000m, foreign.Version), (untouched.Name, untouched.Only().Prices["COP"], untouched.Version));
        Assert.Equal("Vela propia", Assert.Single(await FindByCodeAsync(client, "VEL-001")).Name);
    }

    // La regla es del producto entero: dejar sin variante activa a uno con opciones lo rechaza el dominio, y las dos filas quedan
    // marcadas (la unitaria lo prueba sobre el analizador; acá, por la ruta).
    [Fact]
    public async Task PreviewMarksAsInvalidAnUpdateTheDomainRejects()
    {
        var factory = await sharedHost.StartTestAsync();
        await SeedTenantAsync(factory, TenantId);
        using var client = Client(factory, TenantId, SetupPermissions);
        var option = await client.PostAsJsonAsync($"/api/v1/tenants/{TenantId}/catalog/options", new { name = "Talla", values = SizeValues }, Ct);
        option.EnsureSuccessStatusCode();
        var size = (await option.Content.ReadFromJsonAsync<OptionResponse>(Ct))!;
        object Variant(string code, string value) => new
        {
            code,
            optionValueIds = new[] { size.Values.Single(v => v.Name == value).Id },
            pricing = ProductBodies.CopPricing(30_000m),
        };

        var created = await client.PostAsJsonAsync(
            ProductsUrl,
            new { name = "Camiseta básica", optionIds = new[] { size.Id }, variants = new[] { Variant("CAM-S", "S"), Variant("CAM-M", "M") } },
            Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var seeded = (await created.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;

        var file = Workbook(
            ["Código", "Producto", "Estado", "Precio base COP"],
            ["CAM-S", "Camiseta básica", "Inactivo", "30000"],
            ["CAM-M", "Camiseta básica", "Inactivo", "30000"]);

        var preview = await client.PostAsync($"{ImportUrl}/preview", Upload(file), Ct);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        using var body = JsonDocument.Parse(await preview.Content.ReadAsStringAsync(Ct));
        Assert.Empty(body.RootElement.GetProperty("validRows").EnumerateArray());
        Assert.Equal(
            [(2, "catalog.import.row.invalid"), (3, "catalog.import.row.invalid")],
            body.RootElement.GetProperty("errors").EnumerateArray()
                .Select(error => (error.GetProperty("rowNumber").GetInt32(), error.GetProperty("code").GetString()!))
                .ToArray());

        var import = await client.PostAsync(ImportUrl, Upload(file), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, import.StatusCode);
        using var problem = JsonDocument.Parse(await import.Content.ReadAsStringAsync(Ct));
        Assert.Equal("catalog.import.rows_invalid", problem.RootElement.GetProperty("code").GetString());
        var after = await GetProductAsync(client, seeded.Id);
        Assert.Equal(seeded.Version, after.Version);
        Assert.All(after.Variants, variant => Assert.True(variant.IsActive));
    }

    // ---- Ida y vuelta de la exportación ----

    // Su propio host: la exportación sube el libro a R2 y acá un doble captura los bytes para poder volver a subirlos; el host compartido
    // trae el almacenamiento real. Es la única forma de tener el libro que la exportación de verdad escribe.
    [Fact]
    public async Task ReuploadingTheExportChangesNothing()
    {
        await using var database = await StartDatabaseAsync();
        var storage = new CapturingExportStorage();
        using var factory = new ExportingFactory(database.GetConnectionString(), storage);
        await SeedTenantAsync(factory, TenantId);
        using var client = Client(factory, TenantId, SetupPermissions);

        var rate = await client.PostAsJsonAsync($"/api/v1/tenants/{TenantId}/catalog/tax-rates", new { name = "IVA general", percentage = 19 }, Ct);
        Assert.Equal(HttpStatusCode.Created, rate.StatusCode);
        var taxRate = (await rate.Content.ReadFromJsonAsync<TaxRateResponse>(Ct))!;

        // Un producto con barcode, tasa, dos monedas y una escala; una camiseta con opciones y una variante inactiva; y un producto inactivo.
        var candle = await client.PostAsJsonAsync(
            ProductsUrl,
            ProductBodies.Create(
                "Vela de soja",
                "VEL-001",
                new
                {
                    prices = new Dictionary<string, decimal> { ["COP"] = 45_000m, ["USD"] = 12.5m },
                    scales = new[] { new { fromUnit = 1, toUnit = 9, discount = 10m, restriction = "multiple", multiple = 1 } },
                },
                description: "Aroma a lavanda",
                taxRateId: taxRate.Id,
                barcode: "7701234567890"),
            Ct);
        Assert.Equal(HttpStatusCode.Created, candle.StatusCode);

        var option = await client.PostAsJsonAsync($"/api/v1/tenants/{TenantId}/catalog/options", new { name = "Talla", values = SizeValues }, Ct);
        option.EnsureSuccessStatusCode();
        var size = (await option.Content.ReadFromJsonAsync<OptionResponse>(Ct))!;
        object Variant(string code, string value, decimal cop, bool isActive) => new
        {
            code,
            optionValueIds = new[] { size.Values.Single(v => v.Name == value).Id },
            pricing = ProductBodies.CopPricing(cop),
            isActive,
        };

        var shirt = await client.PostAsJsonAsync(
            ProductsUrl,
            new
            {
                name = "Camiseta básica",
                optionIds = new[] { size.Id },
                variants = new[] { Variant("CAM-S", "S", 30_000m, true), Variant("CAM-M", "M", 32_000m, false) },
            },
            Ct);
        Assert.Equal(HttpStatusCode.Created, shirt.StatusCode);

        var soap = await CreateProductAsync(client, "Jabón artesanal", "JAB-001", ProductBodies.CopPricing(5_000m));
        var deactivated = await client.PostAsync($"{ProductsUrl}/{soap.Id}/deactivate", content: null, Ct);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var exported = await client.PostAsync($"{ProductsUrl}/export", content: null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, exported.StatusCode);
        Assert.NotNull(storage.Content);
        var before = await VersionsAsync(client);

        var preview = await client.PostAsync($"{ImportUrl}/preview", Upload(storage.Content), Ct);

        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        using var body = JsonDocument.Parse(await preview.Content.ReadAsStringAsync(Ct));
        Assert.Empty(body.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Equal(
            4,
            body.RootElement.GetProperty("validRows").EnumerateArray()
                .Count(row => row.GetProperty("product").GetProperty("action").GetString() == "update"));
        Assert.Equal(4, body.RootElement.GetProperty("validRows").GetArrayLength());
        var summary = body.RootElement.GetProperty("summary");
        Assert.Equal(
            (0, 3, 4),
            (summary.GetProperty("productsToCreate").GetInt32(), summary.GetProperty("productsToUpdate").GetInt32(), summary.GetProperty("variants").GetInt32()));

        var import = await client.PostAsync(ImportUrl, Upload(storage.Content), Ct);

        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        // Nada cambió: ninguna versión subió y no hay historial de precios.
        Assert.Equal(before, await VersionsAsync(client));
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM catalog.product_price_changes", connection);
        Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
    }

    private async Task<(string Name, long Version)[]> VersionsAsync(HttpClient client)
    {
        var response = await client.GetAsync($"{ProductsUrl}?pageSize=50", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductsResponse>(Ct))!.Items
            .OrderBy(item => item.Name, StringComparer.Ordinal)
            .Select(item => (item.Name, item.Version))
            .ToArray();
    }

    /// <summary>Captura los bytes en vez de subirlos: no hay bucket en las pruebas, y es la única forma de abrir el libro generado.</summary>
    private sealed class CapturingExportStorage : IProductExportStorage
    {
        public byte[]? Content { get; private set; }

        public Task<ProductExportUpload> UploadAsync(
            Guid tenantId, Guid fileId, string fileName, byte[] content, CancellationToken cancellationToken)
        {
            Content = content;
            return Task.FromResult(new ProductExportUpload(DateTimeOffset.UtcNow.AddHours(24)));
        }
    }

    private sealed class ExportingFactory(string connectionString, IProductExportStorage exportStorage) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.ConfigureServices(services => services.AddScoped(_ => exportStorage));
        }
    }

    // ---- Errores de archivo ----

    [Fact]
    public async Task FileErrorsAnswer422WithTheirCode()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = Client(factory, TenantId, ManagePermissions);

        (string Code, HttpContent Content)[] cases =
        [
            ("catalog.import.file_required", EmptyForm()),
            ("catalog.import.extension_invalid", Upload(Workbook(SimpleHeaders, ["A-1", "Vela", "1"]), "productos.csv")),
            ("catalog.import.unreadable", Upload("esto no es un libro de Excel"u8.ToArray())),
            ("catalog.import.header_mismatch", Upload(Workbook(["Código", "Precio base COP"], ["A-1", "1"]))),
            ("catalog.import.empty", Upload(Workbook(SimpleHeaders))),
        ];

        foreach (var route in new[] { $"{ImportUrl}/preview", ImportUrl })
        {
            foreach (var (code, content) in cases)
            {
                var response = await client.PostAsync(route, content, Ct);

                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
                Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
                Assert.False(problem.RootElement.TryGetProperty("errors", out _), $"{route} {code} trae un mapa errors");
            }
        }
    }

    // ---- Aislamiento de tenant ----

    [Fact]
    public async Task TheThreeRoutesAnswer403ForAnotherTenantAndWithoutPermission()
    {
        var factory = await sharedHost.StartTestAsync();
        var file = Workbook(SimpleHeaders, ["A-1", "Vela", "1000"]);

        // Sin catalog.product.manage (basta con leer) y, con el permiso, en el tenant de otro: 403 en las dos formas, nunca 404.
        foreach (var (tenant, subject, permissions) in new[]
                 {
                     (TenantId, SubjectId, ReadOnlyPermissions),
                     (OtherTenantId, OtherSubjectId, ManagePermissions),
                 })
        {
            using var client = Client(factory, tenant, permissions, subject);

            var template = await client.GetAsync($"{ImportUrl}/template", Ct);
            var preview = await client.PostAsync($"{ImportUrl}/preview", Upload(file), Ct);
            var import = await client.PostAsync(ImportUrl, Upload(file), Ct);

            Assert.Equal(
                [HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden],
                [template.StatusCode, preview.StatusCode, import.StatusCode]);
        }

        using var owner = Client(factory, TenantId, ManagePermissions);
        Assert.Empty(await FindByCodeAsync(owner, "A-1"));
    }

    // ---- Armado ----

    private static HttpClient Client(
        WebApplicationFactory<Program> factory, string tenantId, string[] permissions, string subjectId = SubjectId)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        return client;
    }

    // Un multipart sin la parte «file»: el handler responde catalog.import.file_required y no un 400 del binding.
    private static MultipartFormDataContent EmptyForm() => new() { { new StringContent("x"), "other" } };

    private async Task<ProductResponse> CreateProductAsync(HttpClient client, string name, string code, object pricing, string? tenantId = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId ?? TenantId}/catalog/products", ProductBodies.Create(name, code, pricing), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private async Task<ProductResponse> GetProductAsync(HttpClient client, Guid id, string? tenantId = null)
    {
        var response = await client.GetAsync($"/api/v1/tenants/{tenantId ?? TenantId}/catalog/products/{id}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private async Task<IReadOnlyList<ProductListItemDto>> FindByCodeAsync(HttpClient client, string code)
    {
        var response = await client.GetAsync($"{ProductsUrl}?code={Uri.EscapeDataString(code)}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductsResponse>(Ct))!.Items.ToArray();
    }

    // Lo guardado es lo que se prueba: el historial de precios se lee de la tabla, filtrando por el tenant de la prueba.
    private async Task<IReadOnlyList<PriceChange>> PriceHistoryAsync(Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(sharedHost.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT field, currency, previous_value, new_value, changed_by FROM catalog.product_price_changes WHERE tenant_id = @tenant ORDER BY changed_at, field",
            connection);
        command.Parameters.AddWithValue("tenant", tenantId);

        var rows = new List<PriceChange>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new PriceChange(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetDecimal(2),
                reader.IsDBNull(3) ? null : reader.GetDecimal(3),
                reader.GetGuid(4)));
        }

        return rows;
    }

    // Lo que describe la evidencia: las filas de seed del archivo, sin sus bytes.
    private sealed record SeedRow(
        [property: JsonPropertyName("fila")] int Fila,
        [property: JsonPropertyName("codigo")] string Codigo,
        [property: JsonPropertyName("producto")] string? Producto,
        [property: JsonPropertyName("precioBaseCop")] string PrecioBaseCop);

    private sealed record PriceChange(string Field, string? Currency, decimal? PreviousValue, decimal? NewValue, Guid ChangedBy);

    // La plantilla pide la moneda por defecto del tenant (ITenantDefaultCurrency), y un tenant sin su fila en tenancy.tenants es
    // tenancy.tenant.not_found: este tenant nace con sus módulos, en el mismo guardado (spec 2026-10-07: con fila el stub enmascara).
    internal static async Task SeedTenantAsync(WebApplicationFactory<Program> factory, string tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId));
        var now = DateTimeOffset.UtcNow;
        tenancy.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
            id,
            $"catalog-import-{tenantId[^12..]}",
            "Catalog Import Tests",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            Modules.Tenancy.Domain.MembershipId.New(),
            now));
        foreach (var key in Modules.Tenancy.Domain.TenantModuleKeys.All)
        {
            tenancy.TenantModules.Add(Modules.Tenancy.Domain.TenantModule.Create(
                id, key, Modules.Tenancy.Domain.TenantModuleSources.Seed, now, note: null));
        }

        await tenancy.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
