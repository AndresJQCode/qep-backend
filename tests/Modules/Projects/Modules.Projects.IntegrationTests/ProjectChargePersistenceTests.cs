using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda de los cobros (spec 2026-12-22, tarjeta 633, pasos 2 y 3): los índices únicos que cierran las carreras y el
/// consecutivo por empresa. Las pruebas de los índices guardan por el repositorio, sin pasar por el handler: la comprobación previa del handler
/// no ejercita el índice. Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectChargePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b02");

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory)
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static ProjectCharge Charge(Guid projectId, long number, Guid? milestoneId, ProjectChargeKind kind = ProjectChargeKind.Milestone) =>
        ProjectCharge.Mark(
            Tenant, projectId, number, kind, kind == ProjectChargeKind.Support ? "Soporte" : "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), milestoneId, null, DateTimeOffset.UtcNow);

    private static async Task SaveChargeAsync(QepApiFactory factory, ProjectCharge charge)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ASecondLiveChargeOfTheSameMilestoneIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Charge(project.Id, 1, AdvanceMilestone));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SaveChargeAsync(factory, Charge(project.Id, 2, AdvanceMilestone)));

        Assert.Equal("projects.charge.milestone_already_charged", conflict.Code);
    }

    [Fact]
    public async Task ASecondLiveSupportChargeIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Charge(project.Id, 1, null, ProjectChargeKind.Support));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SaveChargeAsync(factory, Charge(project.Id, 2, null, ProjectChargeKind.Support)));

        Assert.Equal("projects.charge.milestone_already_charged", conflict.Code);
    }

    [Fact]
    public async Task AVoidedChargeLeavesItsMilestoneFree()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var first = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, first);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
                .FindAsync(Tenant, project.Id, first.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(stored);
            stored.Void("Se marcó por error", DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await SaveChargeAsync(factory, Charge(project.Id, 2, AdvanceMilestone));

        await using var read = factory.Services.CreateAsyncScope();
        var all = await read.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .ListByProjectAsync(Tenant, project.Id, TestContext.Current.CancellationToken);
        Assert.Equal([2L, 1L], all.Select(charge => charge.Number));
        Assert.Equal([ProjectChargeStatus.Confirmed, ProjectChargeStatus.Voided], all.Select(charge => charge.Status));
    }

    /// <summary>Pide un número en su propio scope y transacción; con <paramref name="commit"/> falso suelta la transacción sin confirmar.</summary>
    private static async Task<long> NextNumberAsync(QepApiFactory factory, Guid tenantId, bool commit = true)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
            .BeginTransactionAsync(TestContext.Current.CancellationToken);
        var number = await scope.ServiceProvider.GetRequiredService<IProjectChargeNumberGenerator>()
            .NextAsync(tenantId, TestContext.Current.CancellationToken);
        if (commit)
        {
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        return number;
    }

    [Fact]
    public async Task TheNumberIsConsecutiveInTheTenantAndReturnsIfNotCommitted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var other = Guid.Parse(OtherTenantId);

        Assert.Equal(1L, await NextNumberAsync(factory, Tenant));
        Assert.Equal(2L, await NextNumberAsync(factory, Tenant));
        Assert.Equal(1L, await NextNumberAsync(factory, other));
        // Sin commit el número vuelve: el siguiente alta lo reutiliza.
        Assert.Equal(3L, await NextNumberAsync(factory, Tenant, commit: false));
        Assert.Equal(3L, await NextNumberAsync(factory, Tenant));
    }

    [Fact]
    public async Task TheNumberNeedsATransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await using var scope = factory.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
            .GetRequiredService<IProjectChargeNumberGenerator>()
            .NextAsync(Tenant, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheSameChargeNumberTwiceIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Charge(project.Id, 1, AdvanceMilestone));

        // Otro hito con el mismo número: sólo salta el índice del número, y no se confunde con el del hito.
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => SaveChargeAsync(factory, Charge(project.Id, 1, DeliveryMilestone)));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }
}
