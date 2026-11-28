using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Modules.Catalog.Application;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Tarjeta JOCs7vNS: el formulario de producto pregunta, mientras se escribe, si un código o un código de barras ya lo usa
/// otro producto del tenant. El criterio es el del índice único: exacto, recortado, ordinal, con inactivos.
/// </summary>
public sealed class ProductIdentifierAvailabilityApiTests(SharedCatalogHost sharedHost)
    : IClassFixture<SharedCatalogHost>
{
    private string TenantId { get; } = Guid.CreateVersion7().ToString();
    private string OtherTenantId { get; } = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-0000000000e4";

    private static readonly string[] ManagePermissions =
    [
        CatalogPermissions.ProductRead, CatalogPermissions.ProductManage
    ];

    [Fact]
    public async Task AnUnusedCodeIsFree()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);

        var availability = await GetAsync(client, TenantId, "?code=VS-001");

        Assert.NotNull(availability.Code);
        Assert.Equal("VS-001", availability.Code.Value);
        Assert.False(availability.Code.Taken);
        Assert.Null(availability.Code.TakenBy);
        Assert.Null(availability.Barcode);
    }

    [Fact]
    public async Task ACodeUsedByAnotherProductIsTakenAndSaysByWhom()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);
        var productId = await CreateAsync(client, TenantId, "Vela de soja", "VS-001");

        var availability = await GetAsync(client, TenantId, "?code=%20VS-001%20");

        Assert.NotNull(availability.Code);
        Assert.Equal("VS-001", availability.Code.Value);
        Assert.True(availability.Code.Taken);
        Assert.NotNull(availability.Code.TakenBy);
        Assert.Equal(productId, availability.Code.TakenBy.ProductId);
        Assert.Equal("Vela de soja", availability.Code.TakenBy.ProductName);
        Assert.Equal("Vela de soja", availability.Code.TakenBy.VariantName);
    }

    [Fact]
    public async Task ABarcodeUsedByAnotherProductIsTaken()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);
        await CreateAsync(client, TenantId, "Vela de soja", "VS-001", barcode: "7701234567890");

        var availability = await GetAsync(client, TenantId, "?barcode=7701234567890&code=VS-002");

        Assert.NotNull(availability.Barcode);
        Assert.True(availability.Barcode.Taken);
        Assert.NotNull(availability.Code);
        Assert.False(availability.Code.Taken);
    }

    // Al editar, el propio producto no choca consigo mismo.
    [Fact]
    public async Task TheExcludedProductDoesNotTakeItsOwnCode()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);
        var productId = await CreateAsync(client, TenantId, "Vela de soja", "VS-001", barcode: "7701234567890");

        var availability = await GetAsync(
            client, TenantId, $"?code=VS-001&barcode=7701234567890&excludeProductId={productId}");

        Assert.False(availability.Code!.Taken);
        Assert.False(availability.Barcode!.Taken);
    }

    // El índice es ordinal: «vs-001» se puede guardar aunque exista «VS-001».
    [Fact]
    public async Task ACodeThatDiffersOnlyInCaseIsFree()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);
        await CreateAsync(client, TenantId, "Vela de soja", "VS-001");

        var availability = await GetAsync(client, TenantId, "?code=vs-001");

        Assert.False(availability.Code!.Taken);
    }

    // Un inactivo también choca con el índice único.
    [Fact]
    public async Task AnInactiveProductStillTakesItsCode()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);
        var productId = await CreateAsync(client, TenantId, "Vela de soja", "VS-001");
        (await client.PostAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products/{productId}/deactivate",
            content: null,
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var availability = await GetAsync(client, TenantId, "?code=VS-001");

        Assert.True(availability.Code!.Taken);
    }

    [Fact]
    public async Task AnotherTenantsCodeIsFree()
    {
        var factory = await sharedHost.StartTestAsync(connectionString => new QepApiFactory(connectionString));
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        using var other = CreateClient(factory, SubjectId, OtherTenantId, ManagePermissions);
        await CreateAsync(other, OtherTenantId, "Vela ajena", "VS-001");

        var availability = await GetAsync(client, TenantId, "?code=VS-001");

        Assert.False(availability.Code!.Taken);
    }

    // Más largo que la columna: no puede existir, y el 422 de largo sigue siendo del guardado.
    [Fact]
    public async Task AValueLongerThanTheColumnIsFree()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);

        var availability = await GetAsync(
            client, TenantId, $"?code={new string('C', 61)}&barcode={new string('7', 65)}");

        Assert.False(availability.Code!.Taken);
        Assert.False(availability.Barcode!.Taken);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?code=%20%20&barcode=")]
    public async Task WithoutAnyValueItIsUnprocessable(string query)
    {
        using var client = await StartAsync(TenantId, ManagePermissions);

        var response = await client.GetAsync(Url(TenantId) + query, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var problem = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("catalog.availability.value_required", problem.RootElement.GetProperty("code").GetString());
    }

    // Sólo quien crea o edita productos: leer el catálogo no alcanza.
    [Fact]
    public async Task WithoutProductManageItIsForbidden()
    {
        using var client = await StartAsync(TenantId, CatalogPermissions.ProductRead);

        var response = await client.GetAsync(Url(TenantId) + "?code=VS-001", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Otro tenant en la ruta: 403, nunca 404.
    [Fact]
    public async Task AnotherTenantInTheRouteIsForbidden()
    {
        using var client = await StartAsync(TenantId, ManagePermissions);

        var response = await client.GetAsync(
            Url(OtherTenantId) + "?code=VS-001", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private async Task<HttpClient> StartAsync(string tenantId, params string[] permissions)
    {
        var factory = await sharedHost.StartTestAsync(connectionString => new QepApiFactory(connectionString));
        return CreateClient(factory, SubjectId, tenantId, permissions);
    }

    private static string Url(string tenantId) =>
        $"/api/v1/tenants/{tenantId}/catalog/products/identifier-availability";

    private static async Task<ProductIdentifierAvailabilityDto> GetAsync(
        HttpClient client, string tenantId, string query)
    {
        var response = await client.GetAsync(Url(tenantId) + query, TestContext.Current.CancellationToken);
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"Se esperaba 200 y llegó {(int)response.StatusCode}: " +
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        return (await response.Content.ReadFromJsonAsync<ProductIdentifierAvailabilityDto>(
            TestContext.Current.CancellationToken))!;
    }

    private static async Task<Guid> CreateAsync(
        HttpClient client, string tenantId, string name, string code, string? barcode = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            ProductBodies.Create(name, code, ProductBodies.UsdPricing(), barcode: barcode),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetGuid();
    }

    private static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    private sealed class QepApiFactory(string connectionString)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Fijado, nunca heredado: los user-secrets del developer pueden prender la semilla.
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
        }
    }
}
