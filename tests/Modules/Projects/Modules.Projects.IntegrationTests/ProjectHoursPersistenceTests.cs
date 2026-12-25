using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base suma del consumo de horas (tarjeta 790). Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectHoursPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static async Task LogAsync(QepApiFactory factory, Project project, ProjectStory story, int minutes)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var entry = project.LogTime(story.Id, Walter, new TimeEntryValues(Today, minutes, null), Today, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheScopeSumIsPerProjectAndSkipsWhatIsOutOfScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        // Agregada en un proyecto con cotización: queda fuera del alcance.
        var outOfScope = project.AddStory("Ajuste", null, Guid.CreateVersion7(), Walter, DateTimeOffset.UtcNow);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var other = await ProjectPersistenceTests.SaveNewProjectAsync(factory, "Otro proyecto");
        await LogAsync(factory, project, project.Stories[0], 30);
        await LogAsync(factory, project, project.Stories[1], 45);
        await LogAsync(factory, project, outOfScope, 99);
        await LogAsync(factory, other, other.Stories[0], 7);

        await using var scope = factory.Services.CreateAsyncScope();
        var entries = scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var ct = TestContext.Current.CancellationToken;
        var sums = await entries.SumInScopeMinutesByProjectAsync(Tenant, [project.Id, other.Id], ct);

        Assert.Equal(2, sums.Count);
        Assert.Equal(75, sums[project.Id]);
        Assert.Equal(7, sums[other.Id]);
        Assert.Empty(await entries.SumInScopeMinutesByProjectAsync(Guid.Parse(OtherTenantId), [project.Id, other.Id], ct));
        Assert.Empty(await entries.SumInScopeMinutesByProjectAsync(Tenant, [], ct));
    }
}
