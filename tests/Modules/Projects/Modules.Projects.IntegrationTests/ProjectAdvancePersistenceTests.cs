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

    private static readonly Guid Milestone1 = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Milestone2 = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid Milestone3 = Guid.Parse("01900000-0000-7000-8000-000000000b03");
    private static readonly Guid Milestone4 = Guid.Parse("01900000-0000-7000-8000-000000000b04");

    private static ProjectCharge NewCharge(Guid tenant, Guid projectId, long number, Guid milestoneId) =>
        ProjectCharge.Mark(
            tenant, projectId, number, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), milestoneId, null, DateTimeOffset.UtcNow);

    private static ProjectCharge Invoiced(ProjectCharge charge)
    {
        charge.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), DateTimeOffset.UtcNow);
        return charge;
    }

    private static ProjectCharge Paid(ProjectCharge charge)
    {
        Invoiced(charge).SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), DateTimeOffset.UtcNow);
        return charge;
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
    public async Task OnlyPaidMilestonesOfThoseProjectsAreListed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var other = Guid.Parse(OtherTenantId);
        var projectA = await SaveNewProjectAsync(factory);
        var projectB = await SaveNewProjectAsync(factory);
        var foreign = ProjectPersistenceTests.NewProject(
            other, Guid.CreateVersion7(), await SeedCustomerAsync(factory, other, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, foreign);
        var voided = NewCharge(Tenant, projectA.Id, 4, Milestone4);
        voided.Void("Se marcó por error", DateTimeOffset.UtcNow);
        // Los mismos ids de hito en dos proyectos (como en la siembra): el pago de uno no cuenta para el otro.
        await SaveChargesAsync(
            factory,
            Paid(NewCharge(Tenant, projectA.Id, 1, Milestone1)),
            NewCharge(Tenant, projectA.Id, 2, Milestone2),
            Invoiced(NewCharge(Tenant, projectA.Id, 3, Milestone3)),
            voided,
            NewCharge(Tenant, projectB.Id, 5, Milestone1),
            Paid(NewCharge(other, foreign.Id, 1, Milestone1)));

        await using var scope = factory.Services.CreateAsyncScope();
        var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var ct = TestContext.Current.CancellationToken;

        var paid = await charges.ListPaidMilestonesAsync(Tenant, [projectA.Id, projectB.Id, foreign.Id], ct);

        var only = Assert.Single(paid);
        Assert.Equal(projectA.Id, only.ProjectId);
        Assert.Equal(Milestone1, only.MilestoneId);
        Assert.Empty(await charges.ListPaidMilestonesAsync(Tenant, [projectB.Id], ct));
    }

    [Fact]
    public async Task ThePlansOfSeveralQuotationsAreReadAtOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await ProjectsQuotationSeed.SetUpApprovedWithBillingAsync(
            factory, Modules.Quotations.Domain.ProjectBillingMode.Fixed, advanceRequired: true);
        var second = await ProjectsQuotationSeed.CreateQuotationWithPlanAsync(
            factory, setup.Lead, setup.Members, setup.CustomerId);
        await ProjectsQuotationSeed.ApproveWithBillingAsync(
            factory, second.Id, Modules.Quotations.Domain.ProjectBillingMode.Executed);
        var unknown = Guid.CreateVersion7();

        await using var scope = factory.Services.CreateAsyncScope();
        var plans = await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>()
            .FindManyAsync(Tenant, [setup.Quotation.Id, second.Id, unknown], TestContext.Current.CancellationToken);

        Assert.Equal(2, plans.Count);
        Assert.DoesNotContain(unknown, plans.Keys);
        var fixedPlan = plans[setup.Quotation.Id];
        Assert.True(fixedPlan.AdvanceRequired);
        var advance = Assert.Single(fixedPlan.AdvanceMilestones);
        Assert.Equal(ProjectsQuotationSeed.AdvanceMilestone, advance.Id);
        Assert.Equal("Anticipo", advance.Name);
        Assert.Equal(40m, advance.Percent);
        Assert.Equal(4000000m, advance.Amounts.Base);
        var executedPlan = plans[second.Id];
        Assert.False(executedPlan.AdvanceRequired);
        Assert.Equal(Modules.Projects.Domain.ProjectBillingMode.Executed, executedPlan.BillingMode);
        Assert.Equal(2000000m, Assert.Single(executedPlan.AdvanceMilestones).Amounts.Base);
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
