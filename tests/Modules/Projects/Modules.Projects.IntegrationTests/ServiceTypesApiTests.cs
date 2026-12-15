using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Tenancy.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-15, tarea 2.3: los tipos de servicio por HTTP contra un catálogo sembrado de verdad (servicio con «IVA 19 %»,
/// producto físico y servicio desactivado). Datos de seed: «Desarrollo a la medida», «Desarrollo».</summary>
public sealed class ServiceTypesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string TypesUrl(string tenantId = ProjectsApiHarness.TenantId) => $"{ProjectsUrl(tenantId)}/service-types";

    private static object Write(string name, Guid variantId, bool isDefault = false) => new { name, variantId, isDefault };

    private static async Task<ServiceTypeDto> TypeOfAsync(HttpResponseMessage response)
    {
        var dto = await response.Content.ReadFromJsonAsync<ServiceTypeDto>(Ct);
        Assert.NotNull(dto);
        return dto;
    }

    private static async Task<List<ServiceTypeDto>> ListAsync(HttpClient client)
    {
        using var response = await client.GetAsync(TypesUrl(), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<ServiceTypeDto>>(Ct))!;
    }

    private static async Task<(string? Code, Dictionary<string, string[]> Errors)> ProblemOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var root = document.RootElement;
        var errors = new Dictionary<string, string[]>();
        if (root.TryGetProperty("errors", out var map))
        {
            foreach (var property in map.EnumerateObject())
            {
                errors[property.Name] = property.Value.EnumerateArray().Select(item => item.GetString()!).ToArray();
            }
        }

        return (root.TryGetProperty("code", out var code) ? code.GetString() : null, errors);
    }

    private static async Task<(Guid ServiceVariant, Guid ProductId)> SeedServiceAsync(
        HttpClient client, string name = "Desarrollo a la medida", string code = "SRV-DEV", Guid? taxRateId = null)
    {
        var product = await CreateCatalogProductAsync(client, name, code, "Service", taxRateId);
        return (product.Variants[0].Id, product.Id);
    }

    [Fact]
    public async Task CreatingAServiceTypeReturnsTheCatalogFacts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateCatalogManager(factory);
        var taxRate = await CreateTaxRateAsync(client);
        var (variantId, productId) = await SeedServiceAsync(client, taxRateId: taxRate);

        using var response = await SendAsync(
            client, HttpMethod.Post, TypesUrl(), Write("Desarrollo", variantId), "projects_service_type_created.json");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = await TypeOfAsync(response);
        Assert.Equal("Desarrollo", dto.Name);
        Assert.Equal((productId, variantId), (dto.ProductId, dto.VariantId));
        Assert.Equal("Desarrollo a la medida", dto.VariantName);
        Assert.Equal("SRV-DEV", dto.VariantCode);
        Assert.Equal((19, "IVA"), (dto.TaxPercentage, dto.TaxKind));
        Assert.Null(dto.SiigoCode);
        Assert.True(dto.VariantAvailable);
        Assert.False(dto.Archived);
        Assert.False(dto.IsDefault);
        Assert.Equal(dto, Assert.Single(await ListAsync(client)));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.service_type.created", dto.Id.ToString()));
    }

    [Fact]
    public async Task MarkingADefaultUnmarksThePreviousOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateCatalogManager(factory);
        var (variantA, _a) = await SeedServiceAsync(client, "Desarrollo a la medida", "SRV-A");
        var (variantB, _b) = await SeedServiceAsync(client, "Soporte técnico", "SRV-B");
        using var createdA = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("Desarrollo", variantA, isDefault: true));
        var typeA = await TypeOfAsync(createdA);
        using var createdB = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("Soporte", variantB));
        var typeB = await TypeOfAsync(createdB);
        Assert.True(typeA.IsDefault);
        Assert.False(typeB.IsDefault);

        using var response = await SendAsync(
            client,
            HttpMethod.Put,
            $"{TypesUrl()}/{typeB.Id}",
            Write("Soporte", variantB, isDefault: true),
            "projects_service_type_default_moved.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await TypeOfAsync(response)).IsDefault);
        var list = await ListAsync(client);
        Assert.Equal([false, true], list.OrderBy(type => type.Name).Select(type => type.IsDefault));
        Assert.Equal("Desarrollo", list.Single(type => !type.IsDefault).Name);
    }

    [Theory]
    [InlineData("physical")]
    [InlineData("deactivated")]
    [InlineData("unknown")]
    public async Task AVariantThatIsNotAnActiveServiceIs422VariantInvalid(string scenario)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateCatalogManager(factory);
        Guid variantId;
        switch (scenario)
        {
            case "physical":
                variantId = (await CreateCatalogProductAsync(client, "Camiseta", "CAM-001", "Physical")).Variants[0].Id;
                break;
            case "deactivated":
                var service = await CreateCatalogProductAsync(client, "Servicio retirado", "SRV-OFF", "Service");
                await DeactivateCatalogProductAsync(client, service.Id);
                variantId = service.Variants[0].Id;
                break;
            default:
                variantId = Guid.CreateVersion7();
                break;
        }

        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            TypesUrl(),
            Write("Desarrollo", variantId),
            scenario == "physical" ? "projects_service_type_variant_invalid.json" : null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.service_type.variant_invalid", code);
        Assert.Contains("variantId", errors.Keys);
        Assert.Empty(await ListAsync(client));
    }

    [Fact]
    public async Task ARepeatedNameIgnoringCaseIs422NameTaken()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateCatalogManager(factory);
        var (variantId, _p) = await SeedServiceAsync(client);
        using var first = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("Desarrollo", variantId));
        var created = await TypeOfAsync(first);

        using var repeated = await SendAsync(
            client, HttpMethod.Post, TypesUrl(), Write("DESARROLLO", variantId), "projects_service_type_name_taken.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, repeated.StatusCode);
        var (code, errors) = await ProblemOfAsync(repeated);
        Assert.Equal("projects.service_type.name_taken", code);
        Assert.Contains("name", errors.Keys);

        // También contra uno archivado.
        using var archived = await SendAsync(client, HttpMethod.Post, $"{TypesUrl()}/{created.Id}/archive");
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        using var againstArchived = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("desarrollo", variantId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, againstArchived.StatusCode);
        Assert.Equal("projects.service_type.name_taken", (await ProblemOfAsync(againstArchived)).Code);
        Assert.Single(await ListAsync(client));
    }

    [Fact]
    public async Task ArchiveAndRestore()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateCatalogManager(factory);
        var (variantId, _p) = await SeedServiceAsync(client);
        using var created = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("Desarrollo", variantId, isDefault: true));
        var type = await TypeOfAsync(created);

        using var archived = await SendAsync(
            client, HttpMethod.Post, $"{TypesUrl()}/{type.Id}/archive", evidenceFile: "projects_service_type_archived.json");
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        var archivedDto = await TypeOfAsync(archived);
        Assert.True(archivedDto.Archived);
        Assert.False(archivedDto.IsDefault);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.service_type.archived", type.Id.ToString()));

        // Archivar otra vez responde 200 sin auditar de nuevo.
        using var again = await SendAsync(client, HttpMethod.Post, $"{TypesUrl()}/{type.Id}/archive");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.service_type.archived", type.Id.ToString()));

        using var markArchived = await SendAsync(client, HttpMethod.Put, $"{TypesUrl()}/{type.Id}", Write("Desarrollo", variantId, isDefault: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, markArchived.StatusCode);
        var (code, errors) = await ProblemOfAsync(markArchived);
        Assert.Equal("validation.failed", code);
        Assert.Contains("isDefault", errors.Keys);

        using var restored = await SendAsync(client, HttpMethod.Post, $"{TypesUrl()}/{type.Id}/restore");
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var restoredDto = await TypeOfAsync(restored);
        Assert.False(restoredDto.Archived);
        Assert.False(restoredDto.IsDefault);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.service_type.restored", type.Id.ToString()));

        using var missing = await SendAsync(client, HttpMethod.Post, $"{TypesUrl()}/{Guid.CreateVersion7()}/archive");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("projects.service_type.not_found", (await ProblemOfAsync(missing)).Code);
    }

    [Fact]
    public async Task ADeactivatedVariantShowsAsUnavailable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateCatalogManager(factory);
        var product = await CreateCatalogProductAsync(client, "Desarrollo a la medida", "SRV-DEV", "Service");
        using var created = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("Desarrollo", product.Variants[0].Id));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        await DeactivateCatalogProductAsync(client, product.Id);

        var type = Assert.Single(await ListAsync(client));
        Assert.False(type.VariantAvailable);
        Assert.Equal(("Desarrollo a la medida", "SRV-DEV"), (type.VariantName, type.VariantCode));
    }

    [Fact]
    public async Task WithOnlyReadTheServiceTypesAreListedAndWritesAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);
        using var manager = CreateCatalogManager(factory);
        var (variantId, _p) = await SeedServiceAsync(manager);

        using var list = await reader.GetAsync(TypesUrl(), Ct);
        using var write = await SendAsync(reader, HttpMethod.Post, TypesUrl(), Write("Desarrollo", variantId));

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Empty(await ListAsync(manager));
    }

    // Es la prueba que amarra el SQL crudo de ProjectsSiigoCodes al esquema real de siigo.variant_links (sql-entre-modulos.md).
    [Fact]
    public async Task TheSiigoCodeComesFromTheMostRecentVariantLinkWithTheSiigoModuleOn()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId, TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Siigo));
        using var client = CreateCatalogManager(factory);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId,
            ProjectsPermissions.Read, ProjectsPermissions.Manage, "catalog.product.read", "catalog.product.manage");
        var (variantId, _p) = await SeedServiceAsync(client);
        var otherProduct = await CreateCatalogProductAsync(outsider, "Desarrollo a la medida", "SRV-DEV", "Service", tenantId: OtherTenantId);
        using var created = await SendAsync(client, HttpMethod.Post, TypesUrl(), Write("Desarrollo", variantId));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var otherCreated = await SendAsync(
            outsider, HttpMethod.Post, TypesUrl(OtherTenantId), Write("Desarrollo", otherProduct.Variants[0].Id));
        Assert.Equal(HttpStatusCode.Created, otherCreated.StatusCode);
        // Dos conexiones de Siigo por tenant; la variante vinculada en ambas con códigos distintos: gana el vínculo de hoy.
        await LinkVariantAsync(factory, Guid.Parse(ProjectsApiHarness.TenantId), variantId, "SRV-OLD", DateTimeOffset.UtcNow.AddDays(-1));
        await LinkVariantAsync(factory, Guid.Parse(ProjectsApiHarness.TenantId), variantId, "SRV-NEW", DateTimeOffset.UtcNow);
        await LinkVariantAsync(factory, Guid.Parse(OtherTenantId), otherProduct.Variants[0].Id, "SRV-OTHER", DateTimeOffset.UtcNow);

        using var on = await SendAsync(client, HttpMethod.Get, TypesUrl(), evidenceFile: "projects_service_type_siigo_code.json");
        using var off = await outsider.GetAsync(TypesUrl(OtherTenantId), Ct);

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal("SRV-NEW", Assert.Single((await on.Content.ReadFromJsonAsync<List<ServiceTypeDto>>(Ct))!).SiigoCode);
        // Con el módulo siigo apagado el código no sale aunque el vínculo exista.
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Null(Assert.Single((await off.Content.ReadFromJsonAsync<List<ServiceTypeDto>>(Ct))!).SiigoCode);
    }

    // Una conexión nueva de Siigo (sólo lo que la tabla exige) y el vínculo de la variante con su código.
    private static async Task LinkVariantAsync(
        QepApiFactory factory, Guid tenantId, Guid variantId, string code, DateTimeOffset linkedAt)
    {
        var connectionId = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(
            factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        await using var settings = new NpgsqlCommand(
            "INSERT INTO siigo.settings (connection_id, tenant_id) VALUES (@connection, @tenant)", connection);
        settings.Parameters.AddWithValue("connection", connectionId);
        settings.Parameters.AddWithValue("tenant", tenantId);
        await settings.ExecuteNonQueryAsync(Ct);
        await using var link = new NpgsqlCommand(
            """
            INSERT INTO siigo.variant_links
                (connection_id, variant_id, tenant_id, siigo_product_code, siigo_product_id, siigo_product_name, linked_by, linked_at, origin)
            VALUES (@connection, @variant, @tenant, @code, @code, 'Producto de prueba', @by, @linkedAt, 'Manual')
            """,
            connection);
        link.Parameters.AddWithValue("connection", connectionId);
        link.Parameters.AddWithValue("variant", variantId);
        link.Parameters.AddWithValue("tenant", tenantId);
        link.Parameters.AddWithValue("code", code);
        link.Parameters.AddWithValue("by", Guid.CreateVersion7());
        link.Parameters.AddWithValue("linkedAt", linkedAt);
        await link.ExecuteNonQueryAsync(Ct);
    }
}
