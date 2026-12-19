using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Spec 2026-12-15, tarea 3.4 (CA-5): el purgador de Proyectos deja sin filas lo de la empresa que se elimina y no toca nada de la otra.
/// Cada empresa tiene dos roles, un tipo de servicio (sobre un servicio del catálogo) y una plantilla, sembrados por la API.
/// </summary>
public sealed class ProjectsTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SeedProjectsDataAsync(QepApiFactory factory, string subjectId, string tenantId)
    {
        using var client = CreateClient(
            factory, subjectId, tenantId,
            ProjectsPermissions.Read, ProjectsPermissions.Manage, "catalog.product.read", "catalog.product.manage");
        var developer = Guid.CreateVersion7();
        using var roles = await SendAsync(client, HttpMethod.Put, $"{ProjectsUrl(tenantId)}/roles", new
        {
            roles = new[]
            {
                new { id = developer, name = "Desarrollador", hourlyRate = 120_000m, archived = false },
                new { id = Guid.CreateVersion7(), name = "Diseñador", hourlyRate = 90_000m, archived = false },
            },
        });
        Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
        var service = await CreateCatalogProductAsync(client, "Desarrollo a la medida", "SRV-DEV", "Service", tenantId: tenantId);
        using var type = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl(tenantId)}/service-types",
            new { name = "Desarrollo", variantId = service.Variants[0].Id, isDefault = false });
        Assert.Equal(HttpStatusCode.Created, type.StatusCode);
        using var template = await SendAsync(client, HttpMethod.Post, $"{ProjectsUrl(tenantId)}/scope-templates", new
        {
            name = "Tienda en línea",
            content = new
            {
                phases = new object[]
                {
                    new
                    {
                        name = "Descubrimiento",
                        optional = false,
                        items = new object[] { new { text = "Talleres", detail = (string?)null, estimates = new object[] { new { roleId = developer, hours = 8m } } } },
                    },
                },
                items = Array.Empty<object>(),
                assumptions = "",
                exclusions = "",
            },
        });
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        // Un proyecto con sus épicas e historias, por el repositorio: la cotización de origen es una referencia blanda.
        await ProjectPersistenceTests.SaveAsync(
            factory.Services, ProjectPersistenceTests.NewProject(Guid.Parse(tenantId), Guid.CreateVersion7()));
    }

    [Fact]
    public async Task ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedProjectsDataAsync(factory, SubjectId, ProjectsApiHarness.TenantId);
        await SeedProjectsDataAsync(factory, OtherSubjectId, OtherTenantId);
        var connectionString = database.GetConnectionString();
        var tenant = Guid.Parse(ProjectsApiHarness.TenantId);
        var witness = Guid.Parse(OtherTenantId);
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(candidate => candidate.Source == "projects");
        Assert.Equal(
            ["projects.project_epics", "projects.project_stories", "projects.projects", "projects.roles", "projects.scope_templates", "projects.service_types"],
            purger.Tables.Select(table => $"{table.Schema}.{table.Table}").Order());
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.Equal(before.Values.Sum(), purged);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0L, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
    }
}
