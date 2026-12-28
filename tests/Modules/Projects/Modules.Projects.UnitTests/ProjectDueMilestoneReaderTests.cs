using Microsoft.Extensions.Logging;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Qué hitos por fecha están vencidos y sin tocar (spec 2026-12-22, tarjeta 640). El plan, el reloj de la empresa y los cobros son
/// dobles de borde; las fechas y los montos son los literales de la siembra de la 631 (Corte de marzo, 2027-03-31, 2000000), no lo que
/// calcula el código.</summary>
public sealed class ProjectDueMilestoneReaderTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid MarchCutId = Guid.Parse("01900000-0000-7000-8000-000000000b04");
    private static readonly Guid FirstQuotation = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid SecondQuotation = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid FirstProject = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid SecondProject = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly DateTimeOffset Created = new(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly ProjectChargeAmounts Amounts = new(2000000m, 2000000m, 0m, 380000m);

    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();

    // El plan de la 631: sólo «Corte de marzo» va por fecha; los otros llevan una fecha trampa que no cuenta si el disparador no es Date.
    private static ProjectsBillingPlan Plan() => new(
        ProjectBillingMode.Fixed,
        "USD",
        false,
        [
            new ProjectsBillingMilestone(
                AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, new DateOnly(2027, 1, 1), 40m,
                new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m, null)),
            new ProjectsBillingMilestone(
                DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, null, new DateOnly(2027, 1, 2), null,
                new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null)),
            new ProjectsBillingMilestone(
                MarchCutId, "Corte de marzo", ProjectMilestoneTrigger.Date, null, new DateOnly(2027, 3, 31), null,
                new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m, null)),
        ],
        null,
        [],
        null, null, 0);

    private static ProjectDueMilestoneProject ProjectOf(Guid id, Guid quotationId, ProjectStatus status = ProjectStatus.Active) =>
        new(id, quotationId, "Portal de pacientes", status);

    private ProjectDueMilestoneReader Reader(DateTimeOffset now, string timeZone = "America/Bogota") =>
        new(PlanReader(), _charges, new FakeTenantClock(now, timeZone));

    private ProjectBillingPlanReader PlanReader(ILogger<ProjectBillingPlanReader>? logger = null) =>
        new(_plans, new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository(), logger);

    private static ProjectCharge Confirmed(Guid projectId, Guid milestoneId, long number) =>
        ProjectCharge.Mark(
            Tenant, projectId, number, ProjectChargeKind.Milestone, "Corte de marzo", "USD", Amounts, milestoneId, null, Created);

    [Theory]
    [InlineData("America/Bogota", 2027, 3, 31, 4, 59, 0)]
    [InlineData("America/Bogota", 2027, 3, 31, 5, 0, 1)]
    [InlineData("Europe/Madrid", 2027, 3, 30, 21, 59, 0)]
    [InlineData("Europe/Madrid", 2027, 3, 30, 22, 0, 1)]
    public async Task TodayIsTheOneOfTheCompanyZone(string zone, int year, int month, int day, int hour, int minute, int expected)
    {
        _plans.Plans[FirstQuotation] = Plan();
        var now = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);

        var due = await Reader(now, zone).ListDueAsync(Tenant, now, [ProjectOf(FirstProject, FirstQuotation)], TestContext.Current.CancellationToken);

        Assert.Equal(expected, due.Count);
        if (expected == 1)
        {
            var milestone = Assert.Single(due);
            Assert.Equal(FirstProject, milestone.ProjectId);
            Assert.Equal("Portal de pacientes", milestone.ProjectName);
            Assert.Equal(MarchCutId, milestone.Target.MilestoneId);
            Assert.Equal("Corte de marzo", milestone.Target.Concept);
            Assert.Equal("USD", milestone.Target.Currency);
            Assert.Equal(2000000m, milestone.Target.Amounts.Base);
            Assert.Equal(new DateOnly(2027, 3, 31), milestone.DueOn);
        }
    }

    [Fact]
    public async Task AMilestoneOfADayThatAlreadyPassedIsStillDue()
    {
        _plans.Plans[FirstQuotation] = Plan();
        var now = new DateTimeOffset(2027, 4, 5, 15, 0, 0, TimeSpan.Zero);

        var due = await Reader(now).ListDueAsync(Tenant, now, [ProjectOf(FirstProject, FirstQuotation)], TestContext.Current.CancellationToken);

        Assert.Equal(new DateOnly(2027, 3, 31), Assert.Single(due).DueOn);
    }

    // Tarjeta 804: en un cancelado nada nace solo; en un cerrado sus fechas acordadas sí se cobran.
    [Fact]
    public async Task ACancelledProjectHasNothingDue()
    {
        _plans.Plans[FirstQuotation] = Plan();
        _plans.Plans[SecondQuotation] = Plan();
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

        var due = await Reader(now).ListDueAsync(
            Tenant,
            now,
            [
                ProjectOf(FirstProject, FirstQuotation, ProjectStatus.Cancelled),
                ProjectOf(SecondProject, SecondQuotation, ProjectStatus.Closed),
            ],
            TestContext.Current.CancellationToken);

        Assert.Equal(SecondProject, Assert.Single(due).ProjectId);
    }

    public static TheoryData<string> EveryKindOfPriorCharge => new() { "Confirmed", "VoidedAfterMarking", "BornVoided" };

    [Theory]
    [MemberData(nameof(EveryKindOfPriorCharge))]
    public async Task AMilestoneWithAnyChargeIsSkipped(string kind)
    {
        _plans.Plans[FirstQuotation] = Plan();
        var charge = kind == "BornVoided"
            ? ProjectCharge.BornVoided(Tenant, FirstProject, 1, "Corte de marzo", "USD", Amounts, MarchCutId, null, "No se cobra", Created)
            : Confirmed(FirstProject, MarchCutId, 1);
        if (kind == "VoidedAfterMarking")
        {
            charge.Void("Se marcó por error", InvoiceGates.Of(), Created.AddMinutes(5));
        }

        _charges.Stored.Add(charge);
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

        var due = await Reader(now).ListDueAsync(Tenant, now, [ProjectOf(FirstProject, FirstQuotation)], TestContext.Current.CancellationToken);

        Assert.Empty(due);
    }

    [Fact]
    public async Task TheSameMilestoneIdInAnotherProjectIsStillDue()
    {
        _plans.Plans[FirstQuotation] = Plan();
        _plans.Plans[SecondQuotation] = Plan();
        _charges.Stored.Add(Confirmed(FirstProject, MarchCutId, 1));
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

        var due = await Reader(now).ListDueAsync(
            Tenant,
            now,
            [ProjectOf(FirstProject, FirstQuotation), ProjectOf(SecondProject, SecondQuotation)],
            TestContext.Current.CancellationToken);

        var only = Assert.Single(due);
        Assert.Equal(SecondProject, only.ProjectId);
        Assert.Equal(MarchCutId, only.Target.MilestoneId);
    }

    [Fact]
    public async Task AProjectWithoutAPlanDoesNotStopThePage()
    {
        _plans.Plans[SecondQuotation] = Plan();
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

        var due = await Reader(now).ListDueAsync(
            Tenant,
            now,
            [ProjectOf(FirstProject, FirstQuotation), ProjectOf(SecondProject, SecondQuotation)],
            TestContext.Current.CancellationToken);

        Assert.Equal(SecondProject, Assert.Single(due).ProjectId);
    }

    [Fact]
    public async Task AProjectWithoutAPlanIsLoggedAndTheOthersAreListed()
    {
        _plans.Plans[SecondQuotation] = Plan();
        var logger = new CapturingLogger<ProjectBillingPlanReader>();
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

        var due = await new ProjectDueMilestoneReader(PlanReader(logger), _charges, new FakeTenantClock(now, "America/Bogota")).ListDueAsync(
            Tenant,
            now,
            [ProjectOf(FirstProject, FirstQuotation), ProjectOf(SecondProject, SecondQuotation)],
            TestContext.Current.CancellationToken);

        Assert.Equal(SecondProject, Assert.Single(due).ProjectId);
        var (level, message) = Assert.Single(logger.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, level);
        Assert.Contains(FirstProject.ToString(), message, StringComparison.Ordinal);
        Assert.Contains(FirstQuotation.ToString(), message, StringComparison.Ordinal);
        Assert.DoesNotContain("Portal de pacientes", message, StringComparison.Ordinal);
    }
}
