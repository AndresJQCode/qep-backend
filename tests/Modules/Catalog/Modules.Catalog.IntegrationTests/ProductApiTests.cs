using System.Net;
using System.Net.Http.Json;
using Modules.Catalog.Application;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

public sealed class ProductApiTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private string TenantId { get; } = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-000000000002";
    private string OtherTenantId { get; } = Guid.CreateVersion7().ToString();
    private const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    // CA-CAT-02-01, primera mitad: la ruta responde para el tenant autenticado. La lista está
    // vacía porque todavía nada siembra catalog.products; la mitad de "sólo los suyos" del
    // criterio llega con el endpoint de creación.
    [Fact]
    public async Task ListReturnsAnEmptyCatalogForANewTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(
            factory, SubjectId, TenantId, CatalogPermissions.ProductRead);

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ProductsResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Empty(body.Items);
    }

    // CA-CAT-02-02: el handler revalida el tenant activo del llamador contra el tenant de la
    // ruta antes de tocar el repositorio, así que esto es 403 y no 404 — un 404 filtraría
    // si el catálogo del otro tenant está vacío.
    [Fact]
    public async Task ListForAnotherTenantIsForbidden()
    {
        var factory = await sharedHost.StartTestAsync();
        // Tiene el permiso: el 403 tiene que venir del tenant que no coincide, no de un permiso
        // faltante, o la prueba sobreviviría a que se quite el aislamiento de tenant.
        using var client = CreateClient(
            factory, OtherSubjectId, OtherTenantId, CatalogPermissions.ProductRead);

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // CA-CAT-02-03, lado de lectura: tener un permiso ajeno no es tener éste.
    [Fact]
    public async Task ListWithoutTheReadPermissionIsForbidden()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(
            factory, SubjectId, TenantId, "tenancy.settings.read");

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Productos desde Shopify (spec 2026-11-17 §5.4): un producto creado por la consola es propio
    // de QEP, y el detalle lo dice con externalSource en null para que la pantalla no bloquee nada.
    [Fact]
    public async Task TheDetailReturnsExternalSourceNull()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(
            factory, SubjectId, TenantId, CatalogPermissions.ProductRead, CatalogPermissions.ProductManage);

        var created = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            ProductBodies.Create("Vela de soja", "VS-001"),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var product = await created.Content.ReadFromJsonAsync<ProductResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(product);

        var detail = await client.GetFromJsonAsync<ProductResponse>(
            $"/api/v1/tenants/{TenantId}/catalog/products/{product.Id}",
            TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.Null(detail.ExternalSource);
    }

    // El stub de desarrollo concede sólo los defaults de tenancy cuando X-Permissions no está
    // (DevelopmentAuthenticationHandler.ResolvePermissions), así que un permiso de catalog hay
    // que pedirlo explícitamente. Pasarlo por prueba mantiene cada 403 atribuible: sin esto,
    // una prueba cross-tenant pasaría simplemente porque el llamador no tenía ningún permiso de
    // catalog, y seguiría pasando aunque se rompiera el aislamiento de tenant.
    private static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }
}
