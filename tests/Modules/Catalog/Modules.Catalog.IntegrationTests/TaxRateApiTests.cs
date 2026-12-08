using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Companies.Application;
using Modules.Companies.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

public sealed class TaxRateApiTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private string TenantId { get; } = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-000000000002";
    private string OtherTenantId { get; } = Guid.CreateVersion7().ToString();
    private const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    private static readonly string[] ManagePermissions =
        [CatalogPermissions.TaxRateRead, CatalogPermissions.TaxRateManage];

    // CA-CAT-03-01, primera mitad: la ruta responde para el tenant autenticado.
    [Fact]
    public async Task ListReturnsAnEmptyCatalogForANewTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(
            factory, SubjectId, TenantId, CatalogPermissions.TaxRateRead);

        var body = await ListAsync(client, TenantId);

        Assert.Empty(body);
    }

    // CA-CAT-03-01, la mitad que importa: sin nada sembrado, una lista vacía no prueba nada
    // sobre el aislamiento entre tenants.
    [Fact]
    public async Task ListReturnsOnlyTheTaxRatesOfTheAuthenticatedTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        using var owner = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        using var other = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ManagePermissions);

        await CreateTaxRateAsync(owner, TenantId, "IVA general", 19);
        await CreateTaxRateAsync(other, OtherTenantId, "IVA ajeno", 5);

        var body = await ListAsync(owner, TenantId);

        var single = Assert.Single(body);
        Assert.Equal("IVA general", single.Name);
        Assert.Equal(19, single.Percentage);
    }

    // CA-CAT-03-02: el handler revalida el tenant activo contra el de la ruta antes de tocar el
    // repositorio, así que esto es 403 y no 404 — un 404 confirmaría que el id existe en otro
    // tenant. El llamador TIENE el permiso a propósito: si no, el 403 vendría del permiso
    // faltante y la prueba sobreviviría a que se rompa el aislamiento.
    [Fact]
    public async Task GetForAnotherTenantIsForbiddenAndNotNotFound()
    {
        var factory = await sharedHost.StartTestAsync();
        using var owner = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        using var intruder = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ManagePermissions);

        var created = await ReadTaxRateAsync(
            await CreateTaxRateAsync(owner, TenantId, "IVA general", 19));

        var response = await intruder.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // CA-CAT-03-03: leer no es gestionar, y el rechazo no deja rastro.
    [Fact]
    public async Task CreateWithOnlyTheReadPermissionIsForbiddenAndPersistsNothing()
    {
        var factory = await sharedHost.StartTestAsync();
        using var reader = CreateClient(
            factory, SubjectId, TenantId, CatalogPermissions.TaxRateRead);

        var response = await CreateTaxRateAsync(reader, TenantId, "IVA general", 19);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ListAsync(reader, TenantId));
    }

    // CA-CAT-03-04
    [Fact]
    public async Task CreateReturnsCreatedAndTheTaxRateIsReadableAfterwards()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadTaxRateAsync(response);
        Assert.True(created.IsActive);
        Assert.Equal("IVA general", created.Name);
        Assert.Equal(19, created.Percentage);
        Assert.Equal(created.CreatedAt, created.UpdatedAt);

        var fetched = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
    }

    // CA-CAT-03-04, la mitad que el status HTTP no da: la auditoría tiene que estar en el outbox,
    // commiteada con la tasa. Se asserta sobre platform.outbox_messages y no sobre audit.entries
    // a propósito: catalog usa el camino de outbox, así que audit.entries recién aparece cuando
    // corre el worker de proyección, lo que volvería esta aserción una carrera.
    [Fact]
    public async Task CreateWritesExactlyOneAuditEventToTheOutbox()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var created = await ReadTaxRateAsync(
            await CreateTaxRateAsync(client, TenantId, "IVA general", 19));

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var events = await QueryAuditEventsAsync(connection, "catalog.tax_rate.created");
        var single = Assert.Single(events);
        Assert.Contains(TenantId, single, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SubjectId, single, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(created.Id.ToString(), single, StringComparison.OrdinalIgnoreCase);
    }

    // CA-CAT-03-05: el mapa de campos viene del validador de FluentValidation, no de la
    // excepción de dominio, que sólo lleva un código.
    [Fact]
    public async Task CreateWithABlankNameReturnsUnprocessableWithTheFieldMap()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await CreateTaxRateAsync(client, TenantId, "   ", 19);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("validation.failed", body, StringComparison.Ordinal);
        Assert.Contains("errors", body, StringComparison.Ordinal);
        Assert.Contains("Name", body, StringComparison.OrdinalIgnoreCase);
    }

    // CA-CAT-03-06: los dos extremos fuera de rango, no uno. Un guard escrito sólo contra
    // negativos deja pasar el 101, y el porcentaje llega a base sin que nadie se entere.
    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task CreateWithAPercentageOutOfRangeIsUnprocessable(int percentage)
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await CreateTaxRateAsync(client, TenantId, "IVA raro", percentage);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("Percentage", body, StringComparison.OrdinalIgnoreCase);
    }

    // CA-CAT-03-06, el lado positivo: 0 es el exento colombiano y 100 el límite superior. Sin
    // esto, un guard con > y < en vez de >= y <= pasa desapercibido hasta que alguien carga una
    // tasa exenta y le rebota.
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task CreateAcceptsTheBoundaryPercentages(int percentage)
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await CreateTaxRateAsync(client, TenantId, $"Tasa {percentage}", percentage);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(percentage, (await ReadTaxRateAsync(response)).Percentage);
    }

    // CA-CAT-03-07
    [Fact]
    public async Task GetUpdateAndDeactivateReturnNotFoundForAnUnknownId()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        var missing = Guid.CreateVersion7();

        var get = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{missing}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);

        var update = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{missing}",
            new { name = "IVA general", percentage = 19 },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);

        var deactivate = await client.PostAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{missing}/deactivate",
            content: null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, deactivate.StatusCode);
    }

    // CA-CAT-03-08 y CA-CAT-03-09: inactivar dos veces es un error de negocio, no un éxito
    // silencioso, y no tiene que llegar a la base como un 500.
    [Fact]
    public async Task DeactivateTurnsTheTaxRateInactiveAndRejectsASecondAttempt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var created = await ReadTaxRateAsync(
            await CreateTaxRateAsync(client, TenantId, "IVA general", 19));
        var url = $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}/deactivate";

        var first = await client.PostAsync(
            url, content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.False((await ReadTaxRateAsync(first)).IsActive);

        var second = await client.PostAsync(
            url, content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        var body = await second.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("catalog.tax_rate.already_inactive", body, StringComparison.Ordinal);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        Assert.Single(await QueryAuditEventsAsync(connection, "catalog.tax_rate.deactivated"));
    }

    /// <summary>
    /// Simétrico de <c>ATaxRateInUseByAProductIsRejectedAndSurvives</c>
    /// (<c>TaxRateDeletionApiTests</c>), del lado de desactivar: sin este chequeo no había nada
    /// —ni FK ni regla de dominio— que impidiera guardar una tasa inactiva mientras un producto
    /// activo la sigue resolviendo, así que el 422 tenía que agregarse a mano en el handler.
    /// </summary>
    [Fact]
    public async Task DeactivateRejectsATaxRateInUseByAProductAndLeavesItActive()
    {
        var factory = await sharedHost.StartTestAsync();
        // Unica prueba del archivo que ademas crea un producto —es como se pone la tasa "en uso"—,
        // asi que suma ProductManage a los permisos de tasas. Sin el, el POST de producto responde
        // 403 y el 422 que se esta buscando nunca llega a evaluarse.
        using var client = CreateClient(
            factory, SubjectId, TenantId, [.. ManagePermissions, CatalogPermissions.ProductManage]);

        var taxRateId = (await ReadTaxRateAsync(
            await CreateTaxRateAsync(client, TenantId, "IVA en uso", 19))).Id;
        var product = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            ProductBodies.Create("Vela de soja", "VS-201", taxRateId: taxRateId),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);

        var response = await client.PostAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{taxRateId}/deactivate",
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "catalog.tax_rate.in_use",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal);

        var stillActive = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{taxRateId}",
            TestContext.Current.CancellationToken);
        Assert.True((await ReadTaxRateAsync(stillActive)).IsActive);
    }

    // Actualizar cambia los campos, avanza updatedAt y deja su propia entrada de auditoría.
    [Fact]
    public async Task UpdateChangesTheFieldsAndAdvancesUpdatedAt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var created = await ReadTaxRateAsync(
            await CreateTaxRateAsync(client, TenantId, "IVA general", 19));

        var response = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}",
            new { name = "IVA reducido", percentage = 5 },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadTaxRateAsync(response);
        Assert.Equal("IVA reducido", updated.Name);
        Assert.Equal(5, updated.Percentage);
        Assert.True(updated.UpdatedAt >= created.UpdatedAt);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        Assert.Single(await QueryAuditEventsAsync(connection, "catalog.tax_rate.updated"));
    }

    /// <summary>
    /// CA-CAT-03-10. Dos mitades, y la segunda es la que importa.
    ///
    /// Que el permiso figure en /authorization/catalog prueba que existe su PermissionDefinition.
    /// Que una llamada autorizada devuelva 200 y no 500 prueba que existe su AddPolicy — la otra
    /// mitad, que se registra a mano y por separado. Sin ella RequireAuthorization no resuelve la
    /// política y el síntoma es 500, que no se parece en nada a su causa.
    /// </summary>
    [Fact]
    public async Task TaxRatePermissionsArePublishedAndTheirPoliciesResolve()
    {
        var factory = await sharedHost.StartTestAsync();
        // El catálogo de autorización está protegido por advisorship.read: tener los
        // permisos de catalog no alcanza para leer el catálogo que los publica.
        using var client = CreateClient(
            factory,
            SubjectId,
            TenantId,
            [.. ManagePermissions, "advisorship.read"]);

        var catalog = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/authorization/catalog",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        var body = await catalog.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains(CatalogPermissions.TaxRateRead, body, StringComparison.Ordinal);
        Assert.Contains(CatalogPermissions.TaxRateManage, body, StringComparison.Ordinal);

        // La política de lectura resuelve.
        var list = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        // Y la de gestión también: es la que RequireAuthorization no resolvería si faltara.
        var created = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    // CA-CAT-03-11: la violación de IX_tax_rates_tenant_name_percentage_base sale como 422 con su
    // código de dominio. Sin la traducción por nombre de índice es un 500 — la forma de SDD-CT-06.
    // Desde 2026-11-15 lo que no se repite es nombre + porcentaje + base mínima, no el nombre solo.
    [Fact]
    public async Task CreatingTheSameNameAndPercentageTwiceInATenantReturnsNameTaken()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var first = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        var body = await second.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("catalog.tax_rate.name_taken", body, StringComparison.Ordinal);
    }

    // Owner, 2026-11-15: el nombre se puede repetir con otro porcentaje.
    [Fact]
    public async Task TheSameNameWithAnotherPercentageIsAccepted()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var first = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await CreateTaxRateAsync(client, TenantId, "IVA general", 5);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    // Owner, 2026-11-15: la base mínima también distingue, y sin base cuenta como un valor (el índice
    // es NULLS NOT DISTINCT): dos «sin base» con el mismo nombre y porcentaje chocan.
    [Fact]
    public async Task TheMinimumBaseDistinguishesTwoRatesWithTheSameNameAndPercentage()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await AddTaxUnitValueAsync(factory, "CO", 2026, 49799m);
        var cityId = await FindSeededCityIdAsync(factory);

        var withBase = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", minimumBase = 4, cityId });
        var withoutBase = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", cityId });
        var repeatedBase = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", minimumBase = 4, cityId });
        var repeatedWithoutBase = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", cityId });

        Assert.Equal(HttpStatusCode.Created, withBase.StatusCode);
        Assert.Equal(HttpStatusCode.Created, withoutBase.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, repeatedBase.StatusCode);
        Assert.Contains(
            "catalog.tax_rate.name_taken",
            await repeatedBase.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, repeatedWithoutBase.StatusCode);
        Assert.Contains(
            "catalog.tax_rate.name_taken",
            await repeatedWithoutBase.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal);
    }

    // CA-CAT-03-11, segunda mitad: la unicidad es por tenant, no global.
    [Fact]
    public async Task TheSameNameIsAcceptedInADifferentTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        using var owner = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        using var other = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ManagePermissions);

        var first = await CreateTaxRateAsync(owner, TenantId, "IVA general", 19);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await CreateTaxRateAsync(other, OtherTenantId, "IVA general", 19);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    /// <summary>
    /// El defecto que la revisión de 4 lentes de CAT-02 encontró en Product, verificado acá
    /// antes de que pueda existir: los dos índices únicos del esquema catalog tienen que
    /// devolver códigos distintos. Colapsarlos en una sola rama manda al llamador a corregir el
    /// campo equivocado, que es exactamente SDD-CT-06.
    ///
    /// Desde la Tarea 5 el lado del producto ya no llega al índice: lo frena la comprobación previa
    /// del handler con el mismo código (catalog.product.code_taken). La prueba sigue afirmando que
    /// cada lado responde su código; la traducción por nombre del índice de código la cubre
    /// CatalogVariantPersistenceTests.SavingATakenCodeThrowsCodeTaken.
    /// </summary>
    [Fact]
    public async Task TheTwoUniqueIndexesOfTheSchemaReturnTheirOwnDomainCode()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(
            factory,
            SubjectId,
            TenantId,
            [.. ManagePermissions, CatalogPermissions.ProductManage]);

        await CreateTaxRateAsync(client, TenantId, "IVA general", 19);
        var taxRateClash = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);
        var taxRateBody = await taxRateClash.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);

        await client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            ProductBodies.Create("Vela de soja", "VS-001"),
            TestContext.Current.CancellationToken);
        var productClash = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            ProductBodies.Create("Otra vela", "VS-001"),
            TestContext.Current.CancellationToken);
        var productBody = await productClash.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);

        Assert.Contains("catalog.tax_rate.name_taken", taxRateBody, StringComparison.Ordinal);
        Assert.DoesNotContain("catalog.product.code_taken", taxRateBody, StringComparison.Ordinal);
        Assert.Contains("catalog.product.code_taken", productBody, StringComparison.Ordinal);
        Assert.DoesNotContain("catalog.tax_rate.name_taken", productBody, StringComparison.Ordinal);
    }

    /// <summary>
    /// Hallazgo `A` de la revisión de CAT-03: `Version` existía y **nada lo ejercitaba**.
    ///
    /// La prueba unitaria `UpdateAdvancesTheConcurrencyToken` sólo demuestra que un contador en
    /// memoria incrementa. No demuestra que `IsConcurrencyToken()` esté mapeado, que el `UPDATE`
    /// lleve la versión en su `WHERE`, ni que `DbUpdateConcurrencyException` se traduzca a
    /// `RequestConcurrencyException`. Sin esta prueba, borrar el `.IsConcurrencyToken()` del
    /// `CatalogDbContext` dejaba las 36 pruebas en verde.
    ///
    /// El escenario es el mismo con el que se cerró el hallazgo equivalente en `Product`: una
    /// edición que leyó la tasa activa y una inactivación que commitea en el medio.
    /// `EnsureActive()` ya pasó contra la copia en memoria del editor, y como esa edición no toca
    /// `IsActive`, EF no la incluye en el `SET`: sin token, el `UPDATE` entra sin condición sobre
    /// el estado real y queda una tasa **editada después de inactivarse**.
    ///
    /// El competidor va por la API y no por SQL a propósito: pasa por el dominio, que es quien
    /// incrementa la versión, y así la prueba no nombra la columna. Y va intercalado en vez de en
    /// paralelo porque una carrera de dos requests no falla de forma reproducible.
    /// </summary>
    [Fact]
    public async Task EditingATaxRateDeactivatedMidFlightIsRefusedInsteadOfOverwritingIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var created = await ReadTaxRateAsync(
            await CreateTaxRateAsync(client, TenantId, "IVA general", 19));

        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ITaxRateRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>();

        // El que va a perder lee primero: se lleva la tasa activa.
        var stale = await repository.FindAsync(
            Guid.Parse(TenantId),
            new TaxRateId(created.Id),
            TestContext.Current.CancellationToken);
        Assert.NotNull(stale);
        Assert.True(stale!.IsActive);

        // Otro request inactiva y commitea, en su propia unidad de trabajo.
        var deactivate = await client.PostAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}/deactivate",
            content: null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        // Recién ahora escribe el primero, sobre una copia que ya no refleja la base.
        stale.Update("IVA reducido", 5, null, DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => unitOfWork.SaveChangesAsync(TestContext.Current.CancellationToken));

        // Y la inactivación sigue en pie: la edición perdida no dejó rastro.
        var current = await ReadTaxRateAsync(
            await client.GetAsync(
                $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}",
                TestContext.Current.CancellationToken));
        Assert.False(current.IsActive);
        Assert.Equal("IVA general", current.Name);
        Assert.Equal(19, current.Percentage);
    }

    // Spec §9.2 / P7: un cuerpo viejo, sin tipo ni país, sigue siendo el IVA de Colombia, y no exige
    // empresas (el país implícito no se verifica).
    [Fact]
    public async Task LegacyCreateWithoutTypeOrCountryIsIvaColombia()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await CreateTaxRateAsync(client, TenantId, "IVA general", 19);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadTaxRateAsync(response);
        Assert.Equal("IVA", created.Type);
        Assert.Equal("CO", created.Country);
        Assert.Equal("Adds", created.Behavior);
        Assert.Null(created.MinimumBase);
        Assert.Null(created.MinimumBaseUnit);
    }

    [Fact]
    public async Task CreateReteIcaWithMinimumBaseReturnsUnit()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await AddTaxUnitValueAsync(factory, "CO", 2026, 49799m);
        var cityId = await FindSeededCityIdAsync(factory);

        var response = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", minimumBase = 4, cityId });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadTaxRateAsync(response);
        Assert.Equal(0.966m, created.Percentage);
        Assert.Equal("ReteICA", created.Type);
        Assert.Equal("Withholds", created.Behavior);
        Assert.Equal(4m, created.MinimumBase);
        Assert.Equal("UVT", created.MinimumBaseUnit);
    }

    [Fact]
    public async Task MinimumBaseWithoutAnyTaxUnitValueIs422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        var cityId = await FindSeededCityIdAsync(factory);

        var response = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", minimumBase = 4, cityId });

        await AssertProblemCodeAsync(response, "catalog.tax_rate.tax_unit_value_missing");
    }

    [Fact]
    public async Task ExplicitCountryWithoutCompanyIs422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");

        var response = await PostTaxRateAsync(
            client, new { name = "IVA España", percentage = 21, type = "IVA", country = "ES" });

        await AssertProblemCodeAsync(response, "catalog.tax_rate.country_not_available");
    }

    [Fact]
    public async Task ListFiltersByRepeatedType()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await PostTaxRateAsync(client, new { name = "IVA general", percentage = 19 });
        await PostTaxRateAsync(client, new { name = "Retefuente 2,5", percentage = 2.5m, type = "Retefuente", country = "CO" });
        var cityId = await FindSeededCityIdAsync(factory);
        await PostTaxRateAsync(client, new { name = "ReteICA 0,966", percentage = 0.966m, type = "ReteICA", country = "CO", cityId });

        var filtered = await ListAsync(client, TenantId, "?type=Retefuente&type=ReteICA");
        var all = await ListAsync(client, TenantId);

        Assert.Equal(["ReteICA", "Retefuente"], filtered.Select(rate => rate.Type).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public async Task UpdateIgnoresTypeAndCountryAndKeepsAbsentMinimumBase()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await AddTaxUnitValueAsync(factory, "CO", 2026, 49799m);
        var cityId = await FindSeededCityIdAsync(factory);
        var created = await ReadTaxRateAsync(await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", minimumBase = 4, cityId }));

        var response = await PutTaxRateAsync(
            client, created.Id, new { name = "ReteICA renombrada", percentage = 1m, type = "IVA", country = "ES" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadTaxRateAsync(response);
        Assert.Equal("ReteICA renombrada", updated.Name);
        Assert.Equal("ReteICA", updated.Type);
        Assert.Equal("CO", updated.Country);
        Assert.Equal(4m, updated.MinimumBase);
        Assert.Equal("UVT", updated.MinimumBaseUnit);
    }

    [Fact]
    public async Task UpdateWithNullMinimumBaseClearsIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await AddTaxUnitValueAsync(factory, "CO", 2026, 49799m);
        var cityId = await FindSeededCityIdAsync(factory);
        var created = await ReadTaxRateAsync(await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO", minimumBase = 4, cityId }));

        var response = await PutTaxRateAsync(
            client, created.Id, new { name = "ReteICA Bogotá", percentage = 0.966m, minimumBase = (decimal?)null });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadTaxRateAsync(response);
        Assert.Null(updated.MinimumBase);
        Assert.Null(updated.MinimumBaseUnit);
    }

    [Fact]
    public async Task UpdateWithANonNumericMinimumBaseIsValidationFailed()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        var created = await ReadTaxRateAsync(await CreateTaxRateAsync(client, TenantId, "IVA general", 19));

        var response = await PutTaxRateAsync(
            client, created.Id, new { name = "IVA general", percentage = 19, minimumBase = "cuatro" });

        var body = await AssertProblemCodeAsync(response, "validation.failed");
        Assert.True(body.RootElement.GetProperty("errors").TryGetProperty("MinimumBase", out _));
    }

    [Fact]
    public async Task OptionsListOnlyCountriesOfTheTenantCompanies()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await AddCompanyAsync(factory, TenantId, "ES");
        await AddCompanyAsync(factory, TenantId, "PT");

        var options = await ReadOptionsAsync(client, TenantId);
        var empty = await ReadOptionsAsync(other, OtherTenantId);

        // PT existe como empresa pero no como país de impuestos: la pantalla sólo ve lo que se puede elegir.
        Assert.Equal(["CO", "ES"], options.Countries.Select(country => country.Country).ToArray());
        var spain = options.Countries[1];
        Assert.Equal(["IVA", "Retencion"], spain.Types.Select(type => type.Type).ToArray());
        Assert.Equal(new TaxRateTypeOptionDto("Retencion", "Withholds", true, false, "National"), spain.Types[1]);
        var colombia = options.Countries[0];
        // Sin valores cargados no se lee el calendario: este tenant no tiene fila en tenancy.tenants y responde 200.
        Assert.Null(colombia.TaxUnitValue);
        Assert.Equal("CO", colombia.Country);
        Assert.Equal("UVT", colombia.TaxUnit);
        Assert.Equal("COP", colombia.Currency);
        Assert.Equal(["IVA", "Retefuente", "ReteICA"], colombia.Types.Select(type => type.Type).ToArray());
        var iva = colombia.Types[0];
        Assert.Equal("Adds", iva.Behavior);
        Assert.False(iva.AllowsFraction);
        Assert.False(iva.AllowsMinimumBase);
        var retefuente = colombia.Types[1];
        Assert.Equal("Withholds", retefuente.Behavior);
        Assert.True(retefuente.AllowsFraction);
        Assert.True(retefuente.AllowsMinimumBase);
        Assert.Empty(empty.Countries);
    }

    // El valor de la UVT lo elige el backend con el año de Bogotá, y viaja con estos nombres.
    [Theory]
    [InlineData(0, true)]
    [InlineData(-1, false)]
    public async Task OptionsCarryTheTaxUnitValueOfTheCurrentOrPreviousYear(int offset, bool isCurrentYear)
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await SeedTenantAsync(factory, TenantId);
        await AddCompanyAsync(factory, TenantId, "CO");
        var year = CurrentYearInBogota();
        await AddTaxUnitValueAsync(factory, "CO", year + offset, 49799m);

        var json = await client.GetStringAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rate-options", TestContext.Current.CancellationToken);

        Assert.SkipWhen(year != CurrentYearInBogota(), "El año cambió durante la prueba.");
        using var body = JsonDocument.Parse(json);
        var value = body.RootElement.GetProperty("countries")[0].GetProperty("taxUnitValue");
        Assert.Equal(year + offset, value.GetProperty("year").GetInt32());
        Assert.Equal(49799m, value.GetProperty("value").GetDecimal());
        Assert.Equal(isCurrentYear, value.GetProperty("isCurrentYear").GetBoolean());
    }

    [Fact]
    public async Task ASpanishCompanyEnablesIvaAndRetencion()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "ES");

        var iva = await PostTaxRateAsync(
            client, new { name = "IVA 21 %", percentage = 21, type = "IVA", country = "ES" });
        var retencion = await PostTaxRateAsync(
            client, new { name = "Retención IRPF 15 %", percentage = 15, type = "Retencion", country = "ES" });

        Assert.Equal(HttpStatusCode.Created, iva.StatusCode);
        Assert.Equal("ES", (await ReadTaxRateAsync(iva)).Country);
        Assert.Equal(HttpStatusCode.Created, retencion.StatusCode);
        var created = await ReadTaxRateAsync(retencion);
        Assert.Equal("Retencion", created.Type);
        Assert.Equal("Withholds", created.Behavior);
        Assert.Null(created.MinimumBaseUnit);
    }

    // La retención española es nacional y sin base: responde los mismos códigos que el IVA colombiano.
    [Theory]
    [InlineData("Retencion", "ES")]
    [InlineData("IVA", "CO")]
    public async Task ANationalRateWithoutBaseRejectsACityAndAMinimumBase(string type, string country)
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, country);
        var cityId = await FindSeededCityIdAsync(factory);

        var withCity = await PostTaxRateAsync(client, new { name = "Tasa", percentage = 15, type, country, cityId });
        var withBase = await PostTaxRateAsync(client, new { name = "Tasa", percentage = 15, type, country, minimumBase = 4 });

        using var cityProblem = await AssertProblemCodeAsync(withCity, "catalog.tax_rate.city_not_allowed");
        using var baseProblem = await AssertProblemCodeAsync(withBase, "catalog.tax_rate.minimum_base_not_allowed");
    }

    private static int CurrentYearInBogota() =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")).Year;

    // El calendario del tenant sale de su fila en tenancy.tenants, y con fila el stub enmascara por módulos: nace con todos.
    private static async Task SeedTenantAsync(QepApiFactory factory, string tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId));
        var now = DateTimeOffset.UtcNow;
        tenancy.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
            id,
            $"tax-{id.Value:N}",
            "Tax Rate Tests",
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

    [Fact]
    public async Task ValidationErrorsCarryTheField()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await CreateTaxRateAsync(client, TenantId, "IVA general", 101);

        var body = await AssertProblemCodeAsync(response, "validation.failed");
        Assert.True(body.RootElement.GetProperty("errors").TryGetProperty("Percentage", out _));
    }

    // Spec ReteICA por empresa §9.1: la tasa municipal lleva su municipio, y la respuesta lo trae resuelto para que la lista
    // pinte «Bogotá, D.C.» sin preguntarle a Geography.
    [Fact]
    public async Task CreatingAMunicipalRateReturnsItsCity()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        await AddTaxUnitValueAsync(factory, "CO", 2026, 49799m);
        var city = (await FindSeededCitiesAsync(factory, 1))[0];

        var response = await PostTaxRateAsync(client, new
        {
            name = "ReteICA Bogotá",
            percentage = 0.966m,
            type = "ReteICA",
            country = "CO",
            minimumBase = 4,
            cityId = city.Id,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadTaxRateAsync(response);
        Assert.Equal("Municipal", created.Scope);
        Assert.Equal(city.Id, created.CityId);
        Assert.NotNull(created.City);
        Assert.Equal(city.Id, created.City.Id);
        Assert.Equal(city.Name, created.City.Name);
        Assert.Equal(city.DepartmentId, created.City.DepartmentId);
        Assert.Equal(city.DepartmentName, created.City.DepartmentName);

        var read = await ReadTaxRateAsync(await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}", TestContext.Current.CancellationToken));
        Assert.Equal(city.Name, read.City?.Name);
        Assert.Equal(city.Name, Assert.Single(await ListAsync(client, TenantId)).City?.Name);
    }

    [Fact]
    public async Task MunicipalRateWithoutCityIs422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");

        var response = await PostTaxRateAsync(
            client, new { name = "ReteICA Bogotá", percentage = 0.966m, type = "ReteICA", country = "CO" });

        await AssertProblemCodeAsync(response, "catalog.tax_rate.city_required");
    }

    [Fact]
    public async Task NationalRateWithCityIs422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        var cityId = await FindSeededCityIdAsync(factory);

        var response = await PostTaxRateAsync(
            client, new { name = "Retefuente 2,5", percentage = 2.5m, type = "Retefuente", country = "CO", cityId });

        await AssertProblemCodeAsync(response, "catalog.tax_rate.city_not_allowed");
    }

    [Fact]
    public async Task UnknownCityIs422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");

        var response = await PostTaxRateAsync(client, new
        {
            name = "ReteICA Bogotá",
            percentage = 0.966m,
            type = "ReteICA",
            country = "CO",
            cityId = Guid.NewGuid(),
        });

        await AssertProblemCodeAsync(response, "catalog.tax_rate.city_invalid");
    }

    // A1: el municipio no se edita, como el tipo y el país; si el cuerpo lo trae, se ignora.
    [Fact]
    public async Task UpdateIgnoresCityId()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");
        var cities = await FindSeededCitiesAsync(factory, 2);
        var created = await ReadTaxRateAsync(await PostTaxRateAsync(client, new
        {
            name = "ReteICA Bogotá",
            percentage = 0.966m,
            type = "ReteICA",
            country = "CO",
            cityId = cities[0].Id,
        }));

        var response = await PutTaxRateAsync(
            client, created.Id, new { name = "ReteICA Bogotá", percentage = 0.8m, cityId = cities[1].Id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadTaxRateAsync(response);
        Assert.Equal(cities[0].Id, updated.CityId);
        Assert.Equal(cities[0].Name, updated.City?.Name);
    }

    [Fact]
    public async Task OptionsCarryTheScope()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        await AddCompanyAsync(factory, TenantId, "CO");

        var colombia = Assert.Single((await ReadOptionsAsync(client, TenantId)).Countries);

        Assert.Equal(
            [("IVA", "National"), ("Retefuente", "National"), ("ReteICA", "Municipal")],
            colombia.Types.Select(type => (type.Type, type.Scope)).ToArray());
    }

    [Fact]
    public async Task NationalRatesHaveNullCity()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var created = await ReadTaxRateAsync(await CreateTaxRateAsync(client, TenantId, "IVA general", 19));

        Assert.Equal("National", created.Scope);
        Assert.Null(created.CityId);
        Assert.Null(created.City);
    }

    // Spec 2026-11-18 §4.2: una retención declara a qué líneas aplica, por nombre, y se lee igual.
    [Fact]
    public async Task CreateRetefuenteForServicesRoundTrips()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await PostTaxRateAsync(
            client, new { name = "Retefuente servicios", percentage = 4m, type = "Retefuente", appliesTo = "Services" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadTaxRateAsync(response);
        Assert.Equal("Services", created.AppliesTo);
        var json = await client.GetStringAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}", TestContext.Current.CancellationToken);
        Assert.Contains("\"appliesTo\":\"Services\"", json, StringComparison.Ordinal);

        var vat = await ReadTaxRateAsync(await CreateTaxRateAsync(client, TenantId, "IVA general", 19));
        Assert.Equal("All", vat.AppliesTo);
    }

    // El alcance no se edita, como el tipo: el PUT que trae otro responde 422 y no cambia nada.
    [Fact]
    public async Task UpdateWithAnotherScopeIs422Immutable()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        var created = await ReadTaxRateAsync(await PostTaxRateAsync(
            client, new { name = "Retefuente bienes", percentage = 2.5m, type = "Retefuente", appliesTo = "Goods" }));

        var response = await PutTaxRateAsync(
            client, created.Id, new { name = "Retefuente bienes", percentage = 2.5m, appliesTo = "Services" });

        using var problem = await AssertProblemCodeAsync(response, "catalog.tax_rate.applies_to_immutable");
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("AppliesTo", out _));
        var json = await client.GetStringAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{created.Id}", TestContext.Current.CancellationToken);
        Assert.Contains("\"appliesTo\":\"Goods\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateWithTheSameScopeOrWithoutItSucceeds()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        var created = await ReadTaxRateAsync(await PostTaxRateAsync(
            client, new { name = "Retefuente servicios", percentage = 4m, type = "Retefuente", appliesTo = "Services" }));

        var same = await PutTaxRateAsync(
            client, created.Id, new { name = "Retefuente servicios", percentage = 6m, appliesTo = "Services" });
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal("Services", (await ReadTaxRateAsync(same)).AppliesTo);

        var without = await PutTaxRateAsync(
            client, created.Id, new { name = "Retefuente servicios", percentage = 3.5m });
        Assert.Equal(HttpStatusCode.OK, without.StatusCode);
        var updated = await ReadTaxRateAsync(without);
        Assert.Equal("Services", updated.AppliesTo);
        Assert.Equal(3.5m, updated.Percentage);
    }

    // Cambiar el alcance es crear otra tasa (spec 2026-11-18 §4.2): la misma Retefuente para bienes y para servicios
    // tiene que poder existir, así que el índice único cuenta el alcance.
    [Fact]
    public async Task TheSameNameAndPercentageCanExistForGoodsAndServices()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var goods = await PostTaxRateAsync(
            client, new { name = "Retefuente 4%", percentage = 4m, type = "Retefuente", appliesTo = "Goods" });
        var services = await PostTaxRateAsync(
            client, new { name = "Retefuente 4%", percentage = 4m, type = "Retefuente", appliesTo = "Services" });
        var repeated = await PostTaxRateAsync(
            client, new { name = "Retefuente 4%", percentage = 4m, type = "Retefuente", appliesTo = "Services" });

        Assert.Equal(HttpStatusCode.Created, goods.StatusCode);
        Assert.Equal(HttpStatusCode.Created, services.StatusCode);
        using var _ = await AssertProblemCodeAsync(repeated, "catalog.tax_rate.name_taken");
    }

    [Fact]
    public async Task AVatRateWithAScopeIs422()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var response = await PostTaxRateAsync(client, new { name = "IVA bienes", percentage = 19, appliesTo = "Goods" });

        using var _ = await AssertProblemCodeAsync(response, "catalog.tax_rate.applies_to_invalid");
        Assert.Empty(await ListAsync(client, TenantId));
    }

    private Task<HttpResponseMessage> PostTaxRateAsync(HttpClient client, object body) =>
        client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates", body, TestContext.Current.CancellationToken);

    private Task<HttpResponseMessage> PutTaxRateAsync(HttpClient client, Guid id, object body) =>
        client.PutAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/tax-rates/{id}", body, TestContext.Current.CancellationToken);

    private static async Task<JsonDocument> AssertProblemCodeAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        return body;
    }

    private static async Task<TaxRateOptionsDto> ReadOptionsAsync(HttpClient client, string tenantId)
    {
        var response = await client.GetAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rate-options", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var options = await response.Content.ReadFromJsonAsync<TaxRateOptionsDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(options);
        return options;
    }

    // Las empresas y la UVT se siembran por los repositorios: el módulo Catalog no tiene API para
    // ninguna de las dos. La empresa CO necesita una ciudad real (FK a geography.cities, que el arranque siembra).
    private static async Task AddCompanyAsync(QepApiFactory factory, string tenantId, string country)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var isColombia = country == "CO";
        var company = Company.Create(
            CompanyId.New(),
            Guid.Parse(tenantId),
            $"Empresa {country}",
            [new CompanyBankAccount { BankName = "Bancolombia", AccountNumber = $"CTA-{country}", Currency = "COP" }],
            "900111222",
            country,
            country switch
            {
                "CO" => CompanyDocumentType.Nit,
                "ES" => CompanyDocumentType.Nif,
                _ => CompanyDocumentType.TaxId,
            },
            isColombia ? await FindSeededCityIdAsync(factory) : null,
            isColombia ? null : "Madrid",
            new CompanyContactInfo(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ICompanyRepository>().Add(company);
        await scope.ServiceProvider.GetRequiredService<ICompaniesUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> FindSeededCityIdAsync(QepApiFactory factory)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:QepDatabase"];
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT id FROM geography.cities LIMIT 1", connection);
        var id = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return id is Guid cityId ? cityId : throw new InvalidOperationException("No seeded city.");
    }

    private sealed record SeededCity(Guid Id, string Name, Guid DepartmentId, string DepartmentName);

    // Los valores salen de Geography (el arranque siembra la DIVIPOLA): la respuesta tiene que traer esos mismos.
    private static async Task<IReadOnlyList<SeededCity>> FindSeededCitiesAsync(QepApiFactory factory, int count)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:QepDatabase"];
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.id, c.name, d.id, d.name
            FROM geography.cities c
            JOIN geography.departments d ON d.id = c.department_id
            ORDER BY c.divipola_code
            LIMIT @count
            """,
            connection);
        command.Parameters.AddWithValue("count", count);
        var cities = new List<SeededCity>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            cities.Add(new SeededCity(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3)));
        }

        return cities.Count == count ? cities : throw new InvalidOperationException("Not enough seeded cities.");
    }

    private static async Task AddTaxUnitValueAsync(QepApiFactory factory, string country, int year, decimal value)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITaxUnitValueRepository>().Add(
            TaxUnitValue.Create(country, year, value, Guid.Parse(SubjectId), DateTimeOffset.UtcNow, year));
        await scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static Task<HttpResponseMessage> CreateTaxRateAsync(
        HttpClient client,
        string tenantId,
        string name,
        int percentage) =>
        client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates",
            new { name, percentage },
            TestContext.Current.CancellationToken);

    private static async Task<TaxRateResponse> ReadTaxRateAsync(HttpResponseMessage response)
    {
        var taxRate = await response.Content.ReadFromJsonAsync<TaxRateResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(taxRate);
        return taxRate;
    }

    private static async Task<IReadOnlyCollection<TaxRateResponse>> ListAsync(
        HttpClient client,
        string tenantId,
        string query = "")
    {
        var response = await client.GetAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates{query}",
            TestContext.Current.CancellationToken);

        // El status se assertea acá y no en el llamador a propósito. Sin esto, un 403 o un 500
        // deserializan igual a TaxRatesResponse —con Items en null— y el fallo sale como
        // ArgumentNullException sobre 'collection', que no dice absolutamente nada de la causa.
        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<TaxRatesResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Items;
    }

    private static async Task<IReadOnlyList<string>> QueryAuditEventsAsync(
        NpgsqlConnection connection,
        string action)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT payload::text
            FROM platform.outbox_messages
            WHERE event_name = 'platform.audit.recorded.v1'
              AND payload->>'action' = @action
            ORDER BY occurred_at
            """,
            connection);
        command.Parameters.AddWithValue("action", action);

        var payloads = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(
            TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            payloads.Add(reader.GetString(0));
        }

        return payloads;
    }

    // El stub de desarrollo concede sólo los defaults de tenancy cuando X-Permissions no está,
    // así que un permiso de catalog hay que pedirlo explícitamente. Sin esto, una prueba
    // cross-tenant pasaría simplemente porque el llamador no tenía ningún permiso de catalog, y
    // seguiría pasando aunque se rompiera el aislamiento de tenant.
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
