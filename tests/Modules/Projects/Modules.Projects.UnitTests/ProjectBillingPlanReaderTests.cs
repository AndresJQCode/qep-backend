using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El único sitio donde el hito de una fase opcional agregada se une al plan (spec 2026-12-23, tarjeta 670). El plan y los hitos
/// agregados son dobles de borde; los montos son literales.</summary>
public sealed class ProjectBillingPlanReaderTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Phase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectAddedMilestoneRepository _added = new();

    private ProjectBillingPlanReader Reader() => new(_plans, new FakeTenantDefaultCurrency("COP"), _added);

    private static ProjectsBillingPlan Plan(ProjectBillingMode mode = ProjectBillingMode.Fixed) =>
        new(
            mode, "COP", false,
            [
                new ProjectsBillingMilestone(
                    Guid.CreateVersion7(), "Cierre", ProjectMilestoneTrigger.Closing, null, null, 100m,
                    new ProjectsBillingAmounts(10m, 10m, 0m, 1.9m, null)),
            ],
            null, [], null, null, 0);

    private static Project Quoted(Guid quotationId)
    {
        var scope = new QuotedScope(
            [new QuotedPhase(Phase, "Integraciones", true, false, [new QuotedItem(Guid.CreateVersion7(), "Conector", null, null, [])])],
            [], string.Empty, string.Empty);
        return Project.CreateFromQuotation(
            Tenant, "Portal de pacientes", Responsible,
            new ProjectQuotationOrigin(quotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."), scope, null, Now);
    }

    private static Project Blank() =>
        Project.CreateBlank(Tenant, "Interno", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);

    private ProjectAddedMilestone Seed(Project project, decimal amount)
    {
        var added = ProjectAddedMilestone.Create(
            Tenant, project.Id, Phase, "Integraciones", OptionalPhasePaymentPlan.FixedAmount,
            new ProjectChargeAmounts(amount, amount, 0m, 0m), Now);
        _added.Stored.Add(added);
        return added;
    }

    [Fact]
    public async Task OneAndManyReadTheSameAddedMilestones()
    {
        var first = Quoted(Guid.CreateVersion7());
        var second = Quoted(Guid.CreateVersion7());
        _plans.Plans[first.QuotationId!.Value] = Plan();
        _plans.Plans[second.QuotationId!.Value] = Plan();
        var firstAdded = Seed(first, 2m);
        var secondAdded = Seed(second, 3m);
        var reader = Reader();

        var one = await reader.ReadAsync(Tenant, first, TestContext.Current.CancellationToken);
        _added.Calls.Clear();
        var many = await reader.ReadManyAsync(
            Tenant,
            [new ProjectBillingRef(first.Id, first.Name, first.QuotationId), new ProjectBillingRef(second.Id, second.Name, second.QuotationId)],
            TestContext.Current.CancellationToken);

        Assert.Equal([10m, 2m], one.Milestones.Select(milestone => milestone.Amounts.Base));
        Assert.Equal(firstAdded.Id, one.Milestones[1].Id);
        Assert.Equal(one.Milestones.Select(milestone => milestone.Id), many[first.Id].Milestones.Select(milestone => milestone.Id));
        Assert.Equal([10m, 3m], many[second.Id].Milestones.Select(milestone => milestone.Amounts.Base));
        Assert.Equal(secondAdded.Id, many[second.Id].Milestones[1].Id);
        Assert.Single(_added.Calls);
    }

    [Fact]
    public async Task AnExecutedOrBlankProjectHasNoPhasePrice()
    {
        var executed = Quoted(Guid.CreateVersion7());
        _plans.Plans[executed.QuotationId!.Value] = Plan(ProjectBillingMode.Executed);
        _plans.OptionalPhases[Phase] = new ProjectsBillingAmounts(2m, 2m, 0m, 0.38m, null);

        Assert.Null(await Reader().PriceOptionalPhaseAsync(Tenant, executed, Phase, TestContext.Current.CancellationToken));
        Assert.Null(await Reader().PriceOptionalPhaseAsync(Tenant, Blank(), Phase, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFixedProjectWithoutAPhasePriceFailsLoudly()
    {
        var project = Quoted(Guid.CreateVersion7());
        _plans.Plans[project.QuotationId!.Value] = Plan();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Reader().PriceOptionalPhaseAsync(Tenant, project, Phase, TestContext.Current.CancellationToken));
    }

    // Guarda de arquitectura: ningún caso visible distingue hoy a un lector que se salte la unión, porque el hito agregado no es anticipo ni
    // lleva fecha.
    [Fact]
    public void OnlyThePlanReaderDependsOnTheBillingPlanSource()
    {
        var dependents = typeof(ProjectBillingPlanReader).Assembly.GetTypes()
            .Where(type => type.GetConstructors()
                .Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IProjectsBillingPlanSource))))
            .Select(type => type.Name);

        Assert.Equal([nameof(ProjectBillingPlanReader)], dependents);
    }
}
