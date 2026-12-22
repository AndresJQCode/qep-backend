using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda del anticipo (spec 2026-12-22, tarjeta 638, pasos 2 y 3): la exigencia quitada y la consulta de los hitos
/// pagados. Cada escritura va en su propio scope, como las peticiones reales, y guarda por el repositorio, sin pasar por el handler.</summary>
public sealed class ProjectAdvancePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory)
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static async Task SaveWaiverAsync(QepApiFactory factory, ProjectAdvanceWaiver waiver)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectAdvanceWaiverRepository>().Add(waiver);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AWaiverSurvivesTheRoundTripAndIsReadByTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var other = await SaveNewProjectAsync(factory);
        var waivedAt = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
        await SaveWaiverAsync(
            factory, ProjectAdvanceWaiver.Create(Tenant, project.Id, "El cliente paga contra la primera entrega", waivedAt));

        await using var scope = factory.Services.CreateAsyncScope();
        var waivers = scope.ServiceProvider.GetRequiredService<IProjectAdvanceWaiverRepository>();
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal([project.Id], await waivers.ListProjectIdsAsync(Tenant, [project.Id, other.Id], ct));
        Assert.Empty(await waivers.ListProjectIdsAsync(Guid.Parse(OtherTenantId), [project.Id, other.Id], ct));
        var stored = await scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().AdvanceWaivers
            .AsNoTracking().SingleAsync(ct);
        Assert.Equal(Tenant, stored.TenantId);
        Assert.Equal("El cliente paga contra la primera entrega", stored.Reason);
        Assert.Equal(waivedAt, stored.WaivedAt);
    }

    [Fact]
    public async Task ASecondWaiverOfTheSameProjectIsNotPending()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await SaveWaiverAsync(factory, ProjectAdvanceWaiver.Create(Tenant, project.Id, "Primero", DateTimeOffset.UtcNow));

        var failure = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => SaveWaiverAsync(factory, ProjectAdvanceWaiver.Create(Tenant, project.Id, "Segundo", DateTimeOffset.UtcNow)));

        Assert.Equal("projects.project.advance_not_pending", failure.Code);
    }
}
