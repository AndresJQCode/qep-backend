using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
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
            rates: [new Modules.Quotations.Domain.ProjectRoleRate(ProjectsQuotationSeed.DevelopmentRole, "Desarrollo", 95_000m)]);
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

    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000b4");
    private static readonly Guid Ada = Guid.Parse("01900000-0000-7000-8000-0000000000b5");
    private static readonly Guid RoleX = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid RoleY = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory, string name = "Portal de pacientes")
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), name);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static async Task SaveSettingsAsync(
        QepApiFactory factory, Guid projectId, params ProjectTeamAssignment[] team)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var settings = ProjectBillingSettings.Create(Tenant, projectId, Now);
        settings.ReplaceTeam(team, Now);
        scope.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().Add(settings);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SettingsRoundTripWithTheirTeam()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var ct = TestContext.Current.CancellationToken;
        await SaveSettingsAsync(
            factory, project.Id, new ProjectTeamAssignment(Walter, RoleX), new ProjectTeamAssignment(Lina, RoleY));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>();
            var settings = await repository.FindAsync(Tenant, project.Id, ct);
            Assert.NotNull(settings);
            Assert.Equal(1, settings.Version);
            Assert.Equal(
                new Dictionary<Guid, Guid> { [Walter] = RoleX, [Lina] = RoleY },
                settings.Team.ToDictionary(member => member.MemberId, member => member.RoleId));
            Assert.All(settings.Team, member => Assert.Equal(Tenant, member.TenantId));

            // Cambiar un rol y guardar: la misma fila, con la versión nueva.
            Assert.True(settings.ReplaceTeam(
                [new ProjectTeamAssignment(Walter, RoleY), new ProjectTeamAssignment(Lina, RoleY)], Now.AddHours(1)));
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(ct);
        }

        await using var reread = factory.Services.CreateAsyncScope();
        var repositoryAfter = reread.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>();
        var changed = await repositoryAfter.FindAsync(Tenant, project.Id, ct);
        Assert.NotNull(changed);
        Assert.Equal(2, changed.Version);
        Assert.Equal(RoleY, changed.Team.Single(member => member.MemberId == Walter).RoleId);
        Assert.Equal(2, changed.Team.Count);
        // Otra empresa no la alcanza, ni siquiera sabiendo el proyecto.
        Assert.Null(await repositoryAfter.FindAsync(Guid.Parse(OtherTenantId), project.Id, ct));
    }

    [Fact]
    public async Task TheVersionAloneIsZeroWithoutRowTheRealOneWithRowAndZeroForAnotherTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var ct = TestContext.Current.CancellationToken;

        await using (var before = factory.Services.CreateAsyncScope())
        {
            var repository = before.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>();
            Assert.Equal(0, await repository.FindVersionAsync(Tenant, project.Id, ct));
        }

        await SaveSettingsAsync(factory, project.Id, new ProjectTeamAssignment(Walter, RoleX));
        await using var after = factory.Services.CreateAsyncScope();
        var reread = after.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>();
        Assert.Equal(1, await reread.FindVersionAsync(Tenant, project.Id, ct));
        Assert.Equal(0, await reread.FindVersionAsync(Guid.Parse(OtherTenantId), project.Id, ct));
    }

    [Fact]
    public async Task TwoFirstSavesAtOnceLeaveOneAndTheOtherIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        foreach (var (scope, member) in new[] { (first, Walter), (second, Walter) })
        {
            var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
            settings.ReplaceTeam([new ProjectTeamAssignment(member, RoleX)], Now);
            scope.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().Add(settings);
        }

        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", conflict.Code);
        // Con la llave foránea entre las dos tablas EF inserta primero los ajustes (el padre): el choque sale por su llave primaria.
        var postgres = Assert.IsType<PostgresException>(conflict.InnerException?.InnerException);
        Assert.Equal("PK_project_billing_settings", postgres.ConstraintName);
        await using var reread = factory.Services.CreateAsyncScope();
        var stored = await reread.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>()
            .FindAsync(Tenant, project.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(1, stored.Version);
        Assert.Single(stored.Team);
    }

    [Fact]
    public async Task TwoChangesOfTheSameVersionLeaveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var ct = TestContext.Current.CancellationToken;
        await SaveSettingsAsync(factory, project.Id, new ProjectTeamAssignment(Walter, RoleX));
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstSettings = await first.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().FindAsync(Tenant, project.Id, ct);
        var secondSettings = await second.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().FindAsync(Tenant, project.Id, ct);
        Assert.NotNull(firstSettings);
        Assert.NotNull(secondSettings);
        Assert.True(firstSettings.ReplaceTeam(
            [new ProjectTeamAssignment(Walter, RoleX), new ProjectTeamAssignment(Lina, RoleY)], Now.AddHours(1)));
        Assert.True(secondSettings.ReplaceTeam(
            [new ProjectTeamAssignment(Walter, RoleX), new ProjectTeamAssignment(Ada, RoleY)], Now.AddHours(1)));

        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(ct);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(ct));

        Assert.Equal("concurrency.conflict", conflict.Code);
        await using var reread = factory.Services.CreateAsyncScope();
        var stored = await reread.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().FindAsync(Tenant, project.Id, ct);
        Assert.NotNull(stored);
        Assert.Equal(2, stored.Version);
        // Gana el primero: Ada, que sólo traía el segundo, no quedó.
        Assert.Equal(new[] { Walter, Lina }.Order(), stored.Team.Select(member => member.MemberId).Order());
    }

    [Fact]
    public async Task MembersWithTimeComeOnceAndOnlyFromTheirProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var other = await SaveNewProjectAsync(factory, "Otro proyecto");
        await LogAsync(factory, project, 0, Walter);
        await LogAsync(factory, project, 0, Walter);
        await LogAsync(factory, project, 1, Walter);
        await LogAsync(factory, other, 0, Lina);

        await using var scope = factory.Services.CreateAsyncScope();
        var entries = scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal([Walter], await entries.ListMemberIdsByProjectAsync(Tenant, project.Id, ct));
        Assert.Equal([Lina], await entries.ListMemberIdsByProjectAsync(Tenant, other.Id, ct));
        Assert.Empty(await entries.ListMemberIdsByProjectAsync(Guid.Parse(OtherTenantId), project.Id, ct));
    }

    private static async Task LogAsync(QepApiFactory factory, Project project, int storyIndex, Guid memberId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var entry = project.LogTime(project.Stories[storyIndex].Id, memberId, new TimeEntryValues(Today, 30, null), Today, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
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
