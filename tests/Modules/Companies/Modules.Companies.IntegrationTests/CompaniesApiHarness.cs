using Qep.Testing;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Modules.Companies.Application;
using Testcontainers.PostgreSql;

namespace Modules.Companies.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de integracion del modulo.
///
/// Catalog repite este mismo bloque —contenedor, factory y cabeceras del stub— textualmente en
/// sus ocho archivos de prueba. Aca vive una sola vez: es el mismo arranque en los tres archivos,
/// y con ocho copias basta con que alguien ajuste una para que las demas prueben contra otra
/// configuracion sin que nada avise.
/// </summary>
internal static class CompaniesApiHarness
{
    public const string TenantId = "01900000-0000-7000-8000-000000000001";
    public const string SubjectId = "01900000-0000-7000-8000-000000000002";
    public const string OtherTenantId = "01900000-0000-7000-8000-0000000000ff";
    public const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    public static string CompaniesUrl(string tenantId = TenantId) =>
        $"/api/v1/tenants/{tenantId}/companies";

    /// <summary>
    /// <c>PUT /companies/{id}</c> con el <c>If-Match</c> de la versión vigente (tarjeta gXTzsqKn: el PUT lo exige). Lee la ficha justo
    /// antes, como hace la pantalla; si no se puede leer (otra empresa, o una que no existe), manda <c>"1"</c> y deja que el PUT responda
    /// su propio error (403, 404): la autorización y la existencia se resuelven antes de comparar la versión.
    /// </summary>
    public static async Task<HttpResponseMessage> PutCompanyAsync(
        HttpClient client, Guid companyId, object body, string tenantId = TenantId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var current = await client.GetAsync($"{CompaniesUrl(tenantId)}/{companyId}", cancellationToken);
        var version = current.IsSuccessStatusCode
            ? (await current.Content.ReadFromJsonAsync<CompanyResponse>(cancellationToken))!.Version
            : 1;
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{CompaniesUrl(tenantId)}/{companyId}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request, cancellationToken);
    }

    public static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        return await MigratedPostgres.StartAsync(
            async connectionString =>
            {
                await using var factory = new QepApiFactory(connectionString);
                _ = factory.Services;
            },
            TestContext.Current.CancellationToken);
    }

    // El stub de desarrollo concede solo los defaults de tenancy cuando X-Permissions no esta
    // (DevelopmentAuthenticationHandler.ResolvePermissions), asi que un permiso de companies hay
    // que pedirlo explicitamente. Pasarlo por prueba mantiene cada 403 atribuible: sin esto, una
    // prueba cross-tenant pasaria simplemente porque el llamador no tenia ningun permiso del
    // modulo, y seguiria pasando aunque se rompiera el aislamiento de tenant.
    public static HttpClient CreateClient(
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

    public static HttpClient CreateManager(QepApiFactory factory) =>
        CreateClient(
            factory,
            SubjectId,
            TenantId,
            CompaniesPermissions.CompanyRead,
            CompaniesPermissions.CompanyManage);

    /// <summary>
    /// El cuerpo de una cuenta bancaria. Sirve para armar la lista de un POST o un PUT sin repetir
    /// el objeto anonimo en cada prueba.
    /// </summary>
    public static object BankAccount(
        string accountNumber,
        string bankName = "Bancolombia",
        string currency = "COP") =>
        new { bankName, accountNumber, currency };

    /// <summary>El id de Madrid (codigo 28) en el catalogo de regiones de Espana que siembra Geography: la region que las
    /// pruebas de provincia guardada mandan como <c>regionId</c>.</summary>
    public static async Task<Guid> MadridRegionIdAsync(HttpClient client)
    {
        var regions = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/countries/ES/regions", TestContext.Current.CancellationToken);
        return regions.EnumerateArray()
            .Single(region => region.GetProperty("code").GetString() == "28")
            .GetProperty("id").GetGuid();
    }

    /// <summary>Un id de departamento colombiano tal como lo devuelve <c>GET /countries/CO/regions</c>: el que el frontend
    /// puede conservar al cambiar de pais.</summary>
    public static async Task<Guid> ColombianDepartmentRegionIdAsync(HttpClient client)
    {
        var regions = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/countries/CO/regions", TestContext.Current.CancellationToken);
        return regions.EnumerateArray().First().GetProperty("id").GetGuid();
    }

    private sealed record GeographyDepartmentDto(Guid Id, string DivipolaCode, string Name);

    private sealed record GeographyCityDto(Guid Id, string DivipolaCode, string Name, Guid DepartmentId);

    /// <summary>
    /// Una ciudad real (Geography no tiene tenant: los datos son los que siembra
    /// <c>GeographySeeder</c> en cada arranque), para satisfacer el <c>CityId</c> obligatorio de
    /// <c>CreateCompanyRequest</c>/<c>UpdateCompanyRequest</c> desde "feat(empresas): agregar
    /// departamento y ciudad". No se hardcodea ningun id: los dos endpoints de Geography son la
    /// unica fuente confiable de ids reales en esta base de prueba — mismo patron que
    /// <c>CustomersApiHarness.EnsureCityAsync</c>.
    /// </summary>
    public static async Task<Guid> EnsureCityIdAsync(HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<GeographyDepartmentDto>>(
            "/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);
        Assert.NotEmpty(departments);

        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<GeographyCityDto>>(
                $"/api/v1/cities?departmentId={department.Id}",
                TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                return cities[0].Id;
            }
        }

        throw new InvalidOperationException(
            "No seeded DIVIPOLA department has at least one city.");
    }

    /// <summary>
    /// Da de alta una empresa con una sola cuenta y devuelve la respuesta ya deserializada.
    ///
    /// Sigue tomando el numero suelto porque es lo que la mayoria de las pruebas necesita —una
    /// empresa cualquiera, distinguible por su numero—. Las que ejercen la coleccion arman el
    /// cuerpo a mano con <see cref="BankAccount"/>.
    ///
    /// <c>cityId</c> es opcional: sin uno explicito, resuelve el primero disponible con
    /// <see cref="EnsureCityIdAsync"/> — la mayoria de las pruebas no le importa cual ciudad,
    /// solo que la empresa se pueda crear.
    /// </summary>
    public static async Task<CompanyResponse> CreateCompanyAsync(
        HttpClient client,
        string name,
        string accountNumber,
        string taxId = "900.111.222-3",
        string? phone = null,
        string? email = null,
        string? address = null,
        string tenantId = TenantId,
        Guid? cityId = null)
    {
        var resolvedCityId = cityId ?? await EnsureCityIdAsync(client);
        var response = await client.PostAsJsonAsync(
            CompaniesUrl(tenantId),
            new
            {
                name,
                bankAccounts = new[] { BankAccount(accountNumber) },
                taxId,
                country = "CO",
                documentType = "NIT",
                phone,
                email,
                address,
                cityId = resolvedCityId
            },
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        return company;
    }

    /// <summary>
    /// Los nombres de campo del mapa <c>errors</c> de un 422 de validacion. Es el contrato que el
    /// formulario consume: <c>companyFieldErrors</c> descarta cualquier 422 sin este mapa, y
    /// mapea por nombre en PascalCase.
    /// </summary>
    public static async Task<string[]> ValidationFieldsAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("errors", out var errors)
            ? errors.EnumerateObject().Select(property => property.Name).ToArray()
            : [];
    }

    public sealed class QepApiFactory(string connectionString)
        : WebApplicationFactory<Program>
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
            // Fijado, nunca heredado de appsettings.json: con "infobip" y las claves de Infobip
            // ausentes, NotificationsOptionsValidator falla al arrancar y todas las pruebas de
            // este proyecto mueren antes de llegar a su asercion. SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        }
    }
}
