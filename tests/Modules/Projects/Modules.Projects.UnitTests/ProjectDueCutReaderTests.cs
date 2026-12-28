using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Qué cortes mensuales faltan por atender (spec 2026-12-23, tarjeta 653). El plan, los ajustes, la moneda y el reloj de la empresa son
/// dobles de borde; las fechas son literales resueltos a mano, con la empresa en America/Bogota (UTC-5).</summary>
public sealed class ProjectDueCutReaderTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid Quotation = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid FirstProject = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid SecondProject = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly DateTimeOffset February1 = new(2027, 2, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset April1 = new(2027, 4, 1, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<IReadOnlyList<ProjectDueCut>> ReadAsync(DateTimeOffset now, params ProjectBillingCutProject[] page) =>
        new ProjectDueCutReader(
                new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository()), _settings, new FakeTenantClock(now))
            .ListDueAsync(Tenant, now, page, Ct);

    private static ProjectBillingCutProject Blank(Guid id, DateTimeOffset createdAt) => new(id, "Mantenimiento", null, createdAt, null, ProjectStatus.Active);

    private static ProjectBillingCutProject Quoted(Guid id) => new(id, "Portal de pacientes", Quotation, February1, null, ProjectStatus.Active);

    private void ChooseCompany(Guid projectId)
    {
        var settings = ProjectBillingSettings.Create(Tenant, projectId, February1);
        settings.ChangeBilling(new ProjectBillingChange(null, Company, null, false, false), null, new DateOnly(2027, 2, 1), February1);
        _settings.Stored.Add(settings);
    }

    private static ProjectsBillingPlan Plan(ProjectBillingMode mode, ProjectsBillingIssuer? issuer) =>
        new(mode, "USD", false, [], null, [], 15, issuer, 0);

    private static ProjectsBillingIssuer Issuer() => new(Company, "Bancolombia", "123456", "USD", "CO", true);

    [Fact]
    public async Task TodayIsTheOneOfTheCompanyZone()
    {
        ChooseCompany(FirstProject);

        Assert.Empty(await ReadAsync(new DateTimeOffset(2027, 3, 1, 4, 59, 0, TimeSpan.Zero), Blank(FirstProject, February1)));

        var due = Assert.Single(
            await ReadAsync(new DateTimeOffset(2027, 3, 1, 5, 0, 0, TimeSpan.Zero), Blank(FirstProject, February1)));
        Assert.Equal(
            new ProjectDueCut(FirstProject, "Mantenimiento", "COP", new DateOnly(2027, 2, 28), new DateOnly(2027, 2, 1)), due);
    }

    [Fact]
    public async Task AProjectCountsFromTheDayItWasCreated()
    {
        ChooseCompany(FirstProject);
        var march10 = new DateTimeOffset(2027, 3, 10, 15, 0, 0, TimeSpan.Zero);
        var march31 = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

        Assert.Empty(await ReadAsync(new DateTimeOffset(2027, 3, 15, 15, 0, 0, TimeSpan.Zero), Blank(FirstProject, march10)));
        Assert.Equal(new DateOnly(2027, 3, 31), Assert.Single(await ReadAsync(April1, Blank(FirstProject, march10))).CutOn);
        Assert.Equal(new DateOnly(2027, 3, 31), Assert.Single(await ReadAsync(April1, Blank(FirstProject, march31))).CutOn);
    }

    // Corte el último día, 28 de febrero pendiente, y el 11 de marzo se cambia el día: el período arranca el día siguiente al corte del 31 de
    // enero, que se calcula con el día que regía antes, no con el nuevo.
    [Theory]
    [InlineData(15)]
    [InlineData(28)]
    public async Task APendingCutKeepsItsPeriodAfterTheCutDayChanges(int newCutDay)
    {
        ChooseCompany(FirstProject);
        ChangeCutDay(newCutDay, new DateOnly(2027, 3, 11));

        var due = Assert.Single(await ReadAsync(new DateTimeOffset(2027, 3, 12, 15, 0, 0, TimeSpan.Zero), Blank(FirstProject, February1)));

        Assert.Equal((new DateOnly(2027, 2, 28), new DateOnly(2027, 2, 1)), (due.CutOn, due.PeriodFrom));
    }

    [Fact]
    public async Task APendingCutKeepsItsPeriodAfterTwoChangesInARow()
    {
        ChooseCompany(FirstProject);
        ChangeCutDay(15, new DateOnly(2027, 3, 11));
        ChangeCutDay(28, new DateOnly(2027, 3, 12));

        var due = Assert.Single(await ReadAsync(new DateTimeOffset(2027, 3, 13, 15, 0, 0, TimeSpan.Zero), Blank(FirstProject, February1)));

        Assert.Equal((new DateOnly(2027, 2, 28), new DateOnly(2027, 2, 1)), (due.CutOn, due.PeriodFrom));
    }

    private void ChangeCutDay(int cutDay, DateOnly today) =>
        Assert.Single(_settings.Stored).ChangeBilling(new ProjectBillingChange(cutDay, Company, null, false, false), null, today, February1);

    [Fact]
    public async Task AHandledCutDoesNotComeOut()
    {
        ChooseCompany(FirstProject);

        var due = await ReadAsync(April1, Blank(FirstProject, February1) with { HandledThrough = new DateOnly(2027, 3, 31) });

        Assert.Empty(due);
    }

    [Fact]
    public async Task ACancelledProjectHasNoCut()
    {
        ChooseCompany(FirstProject);
        ChooseCompany(SecondProject);

        var due = await ReadAsync(
            April1,
            Blank(FirstProject, February1) with { Status = ProjectStatus.Cancelled },
            Blank(SecondProject, February1) with { Status = ProjectStatus.Closed });

        Assert.Equal(SecondProject, Assert.Single(due).ProjectId);
    }

    [Fact]
    public async Task ABlankProjectWithoutABillingCompanyWaits()
    {
        _plans.Plans[Quotation] = Plan(ProjectBillingMode.Executed, issuer: null);

        Assert.Empty(await ReadAsync(April1, Blank(FirstProject, February1), Quoted(SecondProject)));

        ChooseCompany(FirstProject);
        Assert.Equal(FirstProject, Assert.Single(await ReadAsync(April1, Blank(FirstProject, February1), Quoted(SecondProject))).ProjectId);
    }

    [Fact]
    public async Task AQuotedProjectUsesItsFrozenCutDayCurrencyAndIssuer()
    {
        _plans.Plans[Quotation] = Plan(ProjectBillingMode.Executed, Issuer());

        var due = Assert.Single(await ReadAsync(April1, Quoted(FirstProject)));

        Assert.Equal(
            new ProjectDueCut(FirstProject, "Portal de pacientes", "USD", new DateOnly(2027, 3, 15), new DateOnly(2027, 2, 16)), due);
    }

    [Fact]
    public async Task AFixedProjectHasNoCut()
    {
        _plans.Plans[Quotation] = Plan(ProjectBillingMode.Fixed, Issuer());

        Assert.Empty(await ReadAsync(April1, Quoted(FirstProject)));
    }

    [Fact]
    public async Task AQuotedProjectWithoutAPlanDoesNotStopThePage()
    {
        ChooseCompany(SecondProject);

        var due = await ReadAsync(April1, Quoted(FirstProject), Blank(SecondProject, February1));

        Assert.Equal(SecondProject, Assert.Single(due).ProjectId);
    }
}
