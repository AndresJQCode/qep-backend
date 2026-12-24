using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Catalog.Infrastructure.Persistence;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using static Modules.Catalog.IntegrationTests.ProductImportFiles;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Las carreras entre el análisis y el guardado de la confirmación de la importación (tarjeta 551): otro request escribe en esa ventana y
/// <c>CatalogUnitOfWork</c> las cierra con el token de versión (412 <c>concurrency.conflict</c>) y los índices únicos de código y de
/// código de barras (422 <c>catalog.product.code_taken</c> / <c>catalog.variant.barcode_taken</c>), sin escribir nada del archivo.
///
/// Si el competidor escribiera <b>antes</b> del request, el análisis lo vería y la respuesta sería <c>rows_invalid</c> o un error de fila,
/// nunca el 412 ni el 422 del índice (una prueba que pasa por la consulta previa del handler no ejercita el índice). Por eso un
/// <see cref="SaveChangesInterceptor"/> corre al competidor <b>por la API</b>, una sola vez, justo antes del guardado de la importación:
/// todo lo demás es real (el handler, la unidad de trabajo, el token de versión y los índices). Intercalado y no en paralelo, porque «una
/// carrera de dos requests no falla de forma reproducible» (<c>ProductWriteApiTests</c>). Base y host propios: el interceptor es de este
/// host y no cabe en <see cref="SharedCatalogHost"/>.
/// </summary>
public sealed class ProductImportRaceApiTests
{
    private const string TenantId = "01900000-0000-7000-8000-0000000000e1";
    private const string SubjectId = "01900000-0000-7000-8000-0000000000e2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] ManagePermissions = [CatalogPermissions.ProductRead, CatalogPermissions.ProductManage];

    private static readonly string[] CodeHeaders = ["Código", "Producto", "Precio base COP"];

    private static string ProductsUrl => $"/api/v1/tenants/{TenantId}/catalog/products";

    [Fact]
    public async Task AVersionChangedWhileImportingAnswers412AndWritesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var host = new RaceHost(database.GetConnectionString());
        using var client = host.CreateManagerClient(SubjectId, TenantId, ManagePermissions);
        var seeded = await CreateProductAsync(client, "Vela de soja", "VEL-001", ProductBodies.CopPricing(45_000m));

        // La confirmación cambia el precio de VEL-001 y da de alta NEW-001; entre el análisis y el guardado, otro request desactiva VEL-001
        // y sube su versión.
        host.Competitor.Arm(async () =>
        {
            var deactivate = await client.PostAsync($"{ProductsUrl}/{seeded.Id}/deactivate", content: null, Ct);
            Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        });
        var response = await client.PostAsync(
            $"{ProductsUrl}/import",
            Upload(Workbook(CodeHeaders, ["VEL-001", "Vela de soja", "50000"], ["NEW-001", "Nueva", "1000"])),
            Ct);

        Assert.Equal((HttpStatusCode.PreconditionFailed, "concurrency.conflict"), (response.StatusCode, await CodeOfAsync(response)));

        // Nada del archivo entró: la alta no existe y el precio sigue; lo del competidor sí queda.
        Assert.Empty(await FindByCodeAsync(client, "NEW-001"));
        var after = await GetProductAsync(client, seeded.Id);
        Assert.Equal((false, 45_000m), (after.IsActive, after.Only().Prices["COP"]));
    }

    [Fact]
    public async Task ACodeTakenWhileImportingAnswers422CodeTakenAndWritesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var host = new RaceHost(database.GetConnectionString());
        using var client = host.CreateManagerClient(SubjectId, TenantId, ManagePermissions);

        // El código estaba libre cuando se analizó el archivo; otro request lo toma antes del guardado.
        host.Competitor.Arm(async () =>
            await CreateProductAsync(client, "Otro", "NEW-001", ProductBodies.CopPricing(7_000m)));
        var response = await client.PostAsync(
            $"{ProductsUrl}/import",
            Upload(Workbook(CodeHeaders, ["NEW-001", "Primera", "1000"], ["NEW-002", "Segunda", "2000"])),
            Ct);

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "catalog.product.code_taken"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Empty(await FindByCodeAsync(client, "NEW-002"));
        Assert.Equal("Otro", Assert.Single(await FindByCodeAsync(client, "NEW-001")).Name);
    }

    [Fact]
    public async Task ABarcodeTakenWhileImportingAnswers422BarcodeTakenAndWritesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var host = new RaceHost(database.GetConnectionString());
        using var client = host.CreateManagerClient(SubjectId, TenantId, ManagePermissions);

        host.Competitor.Arm(async () =>
        {
            var taken = await client.PostAsJsonAsync(
                ProductsUrl, ProductBodies.Create("Otro", "OTH-001", ProductBodies.CopPricing(7_000m), barcode: "7701"), Ct);
            Assert.Equal(HttpStatusCode.Created, taken.StatusCode);
        });
        var response = await client.PostAsync(
            $"{ProductsUrl}/import",
            Upload(Workbook(
                ["Código", "Producto", "Código de barras", "Precio base COP"],
                ["NEW-001", "Primera", null, "1000"],
                ["NEW-002", "Segunda", "7701", "2000"])),
            Ct);

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "catalog.variant.barcode_taken"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Empty(await FindByCodeAsync(client, "NEW-001"));
        Assert.Empty(await FindByCodeAsync(client, "NEW-002"));
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<ProductResponse> CreateProductAsync(HttpClient client, string name, string code, object pricing)
    {
        var response = await client.PostAsJsonAsync(ProductsUrl, ProductBodies.Create(name, code, pricing), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private static async Task<ProductResponse> GetProductAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"{ProductsUrl}/{id}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private static async Task<IReadOnlyList<ProductListItemDto>> FindByCodeAsync(HttpClient client, string code)
    {
        var response = await client.GetAsync($"{ProductsUrl}?code={Uri.EscapeDataString(code)}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductsResponse>(Ct))!.Items.ToArray();
    }

    /// <summary>El host con el interceptor que corre al competidor justo antes del guardado de la importación.</summary>
    private sealed class RaceHost : IDisposable
    {
        private readonly CatalogApiFactory _inner;
        private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory;

        public RaceHost(string connectionString)
        {
            _inner = new CatalogApiFactory(connectionString, hostedServices: false);
            _factory = _inner.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<CatalogDbContext>((provider, options) =>
                {
                    Competitor.HttpContextAccessor ??= provider.GetRequiredService<IHttpContextAccessor>();
                    options.AddInterceptors(Competitor);
                })));
        }

        public CompetitorInterceptor Competitor { get; } = new();

        public HttpClient CreateManagerClient(string subjectId, string tenantId, string[] permissions)
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
            client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
            return client;
        }

        public void Dispose()
        {
            _factory.Dispose();
            _inner.Dispose();
        }
    }

    /// <summary>
    /// Corre la acción armada una sola vez, antes del primer guardado del <c>POST …/catalog/products/import</c> en curso. El
    /// <c>Interlocked.Exchange</c> va antes de llamar: el guardado del propio competidor también pasa por acá, y el
    /// <c>HttpContext</c> fluye por <c>AsyncLocal</c>.
    /// </summary>
    private sealed class CompetitorInterceptor : SaveChangesInterceptor
    {
        private Func<Task>? _action;

        public IHttpContextAccessor? HttpContextAccessor { get; set; }

        public void Arm(Func<Task> action) => Interlocked.Exchange(ref _action, action);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var request = HttpContextAccessor?.HttpContext?.Request;
            if (request is not null
                && HttpMethods.IsPost(request.Method)
                && request.Path.Value!.EndsWith("/catalog/products/import", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _action, null) is { } action)
            {
                await action();
            }

            return result;
        }
    }
}
