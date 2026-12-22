using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda del equipo de un proyecto y de dónde salen sus tarifas (spec 2026-12-22, tarjeta 645, pasos 3 y 4). Cada
/// escritura va en su propio scope, como las peticiones reales, y guarda por el repositorio, sin pasar por el handler.</summary>
public sealed class ProjectTeamPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);

    [Fact]
    public async Task ThePlanCarriesTheRatesFrozenInTheQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await ProjectsQuotationSeed.SetUpApprovedWithBillingAsync(
            factory,
            Modules.Quotations.Domain.ProjectBillingMode.Fixed,
            rates: [new ProjectRoleRate(ProjectsQuotationSeed.DevelopmentRole, "Desarrollo", 95_000m)]);
        // La configuración dice 120 000 para el mismo rol: la cotizada es la que viaja en el plan.
        await SeedRoleAndServiceTypeAsync(factory);

        var before = await FindPlanAsync(factory, setup.Quotation.Id);

        var frozen = Assert.Single(before.RoleRates);
        Assert.Equal(ProjectsQuotationSeed.DevelopmentRole, frozen.RoleId);
        Assert.Equal(95_000m, frozen.HourlyRate);

        // Subir la configuración no mueve lo congelado.
        using var catalog = CreateCatalogManager(factory);
        using var raised = await SendAsync(catalog, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[] { new { id = ProjectsQuotationSeed.DevelopmentRole, name = "Desarrollo", hourlyRate = 150_000m, archived = false } },
        });
        Assert.Equal(System.Net.HttpStatusCode.OK, raised.StatusCode);

        var after = await FindPlanAsync(factory, setup.Quotation.Id);
        var stillFrozen = Assert.Single(after.RoleRates);
        Assert.Equal(ProjectsQuotationSeed.DevelopmentRole, stillFrozen.RoleId);
        Assert.Equal(95_000m, stillFrozen.HourlyRate);
    }

    private static async Task<ProjectsBillingPlan> FindPlanAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var plan = await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>()
            .FindAsync(Tenant, quotationId, TestContext.Current.CancellationToken);
        Assert.NotNull(plan);
        return plan;
    }
}
