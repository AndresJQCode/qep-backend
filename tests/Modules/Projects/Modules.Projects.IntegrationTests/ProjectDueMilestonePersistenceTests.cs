using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda y lee para el cobro automático de los hitos por fecha (spec 2026-12-22, tarjeta 640, pasos 2 y 3): la lista
/// de proyectos por páginas, los hitos ya tocados y el alta como sistema. Cada escritura va en su propio scope, como las corridas reales.</summary>
public sealed class ProjectDueMilestonePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Other = Guid.Parse(OtherTenantId);
    private static readonly Guid Milestone1 = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Milestone2 = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly ProjectChargeAmounts Amounts = new(4000000m, 3000000m, 1000000m, 570000m);

    private static async Task<Project> SaveProjectAsync(QepApiFactory factory, Guid tenant, string name = "Portal de pacientes")
    {
        var project = ProjectPersistenceTests.NewProject(
            tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, tenant, "Verde Esencial S.A.S."), name);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static async Task SaveChargesAsync(QepApiFactory factory, params ProjectCharge[] charges)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        foreach (var charge in charges)
        {
            repository.Add(charge);
        }

        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheFeedPagesOnlyProjectsFromAQuotationOfThatTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var first = await SaveProjectAsync(factory, Tenant);
        var second = await SaveProjectAsync(factory, Tenant);
        var third = await SaveProjectAsync(factory, Tenant);
        var foreign = await SaveProjectAsync(factory, Other);
        var blankId = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        // El orden de la lista es el de la base (uuid byte a byte), que es el del texto hexadecimal del id, no el de Guid.CompareTo de .NET.
        var expected = new[] { first.Id, second.Id, third.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();
        await using var scope = factory.Services.CreateAsyncScope();
        var feed = scope.ServiceProvider.GetRequiredService<IProjectDueMilestoneFeed>();
        var ct = TestContext.Current.CancellationToken;

        var one = Assert.Single(await feed.ListProjectsAsync(Tenant, null, 1, ct));
        var two = Assert.Single(await feed.ListProjectsAsync(Tenant, one.Id, 1, ct));
        var three = Assert.Single(await feed.ListProjectsAsync(Tenant, two.Id, 1, ct));

        Assert.Equal(expected, [one.Id, two.Id, three.Id]);
        Assert.Empty(await feed.ListProjectsAsync(Tenant, three.Id, 1, ct));
        var everything = await feed.ListProjectsAsync(Tenant, null, 10, ct);
        Assert.Equal(3, everything.Count);
        var firstRow = Assert.Single(everything, row => row.Id == first.Id);
        Assert.Equal(first.QuotationId, firstRow.QuotationId);
        Assert.Equal("Portal de pacientes", firstRow.Name);
        Assert.DoesNotContain(everything, row => row.Id == blankId || row.Id == foreign.Id);
        Assert.Equal(new[] { Tenant, Other }.OrderBy(id => id.ToString(), StringComparer.Ordinal), await feed.ListTenantIdsAsync(ct));
    }

    [Fact]
    public async Task TouchedMilestonesIncludeEveryStatusButNotTheSupport()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var projectA = await SaveProjectAsync(factory, Tenant);
        var projectB = await SaveProjectAsync(factory, Tenant);
        var untouched = await SaveProjectAsync(factory, Tenant);
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);
        await SaveChargesAsync(
            factory,
            ProjectCharge.Mark(Tenant, projectA.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "USD", Amounts, Milestone1, null, now),
            ProjectCharge.BornVoided(Tenant, projectA.Id, 2, "Entrega", "USD", Amounts, Milestone2, null, "No se cobra", now),
            // El soporte no tiene hito: no es un par proyecto-hito.
            ProjectCharge.Mark(Tenant, projectA.Id, 3, ProjectChargeKind.Support, "Soporte", "USD", Amounts, null, null, now),
            ProjectCharge.Mark(Tenant, projectB.Id, 4, ProjectChargeKind.Milestone, "Anticipo", "USD", Amounts, Milestone1, null, now));
        await using var scope = factory.Services.CreateAsyncScope();
        var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();

        var touched = await charges.ListTouchedMilestonesAsync(
            Tenant, [projectA.Id, projectB.Id, untouched.Id], TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { (projectA.Id, Milestone1), (projectA.Id, Milestone2), (projectB.Id, Milestone1) }.Order(),
            touched.Select(row => (row.ProjectId, row.MilestoneId)).Order());
        Assert.Empty(await charges.ListTouchedMilestonesAsync(Tenant, [untouched.Id], TestContext.Current.CancellationToken));
        Assert.Empty(await charges.ListTouchedMilestonesAsync(Other, [projectA.Id], TestContext.Current.CancellationToken));
    }
}
