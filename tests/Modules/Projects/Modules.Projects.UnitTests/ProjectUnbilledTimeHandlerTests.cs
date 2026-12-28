using System.Reflection;
using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 648): <c>GET /projects/unbilled-time</c> con los puertos como dobles. Acá, el permiso, qué proyectos entran,
/// qué cuenta como sin cobrar (B-1, B-2) y que las consultas sean constantes; la consulta agrupada de verdad es SQL y se prueba contra Postgres
/// (<c>ProjectUnbilledTimeApiTests</c>).</summary>
public sealed class ProjectUnbilledTimeHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000e3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000e4");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Executed, "COP", false, [], null, [], null, null, 0),
    };

    public ProjectUnbilledTimeHandlerTests()
    {
        _members.Names[Walter] = "Walter Trabajador";
        _members.Names[Lina] = "Lina Líder";
        _roles.Stored.Add(ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 120_000m)), "COP", false, 1, Now));
    }

    private Project StoredProject(string name, Guid? quotationId = null)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            name,
            Responsible,
            new ProjectQuotationOrigin(quotationId ?? Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Developer, 8m)])])],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private TimeEntry Logged(Project project, Guid member, int minutes, DateOnly date)
    {
        var entry = project.LogTime(project.Stories[0].Id, member, new TimeEntryValues(date, minutes, null), Today, Now);
        _entries.Stored.Add(entry);
        return entry;
    }

    private void Team(Project project, params (Guid Member, Guid Role)[] assignments)
    {
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        settings.ReplaceTeam([.. assignments.Select(pair => new ProjectTeamAssignment(pair.Member, pair.Role))], Now);
        _settings.Stored.Add(settings);
    }

    private readonly CapturingLogger<ProjectBillingPlanReader> _log = new();

    private ListUnbilledTimeHandler Handler(params string[] permissions) => new(
        new FakeExecutionContext(Tenant, permissions),
        new FakeTenantModules(),
        new FakeTenantClock(Now),
        _projects,
        new ProjectMemberRatesLoader(
            new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository(), _log),
            _roles,
            _settings,
            new FakeTenantDefaultCurrency("COP")),
        _entries,
        _members);

    private static ListUnbilledTimeQuery Query(Guid? projectId = null, Guid? memberId = null, DateOnly? through = null) =>
        new(Tenant, projectId, memberId, through);

    private static string[] Billing => [ProjectsPermissions.BillingManage];

    [Fact]
    public async Task WithoutBillingManageOrInAnotherTenantItIsDenied()
    {
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Handler(ProjectsPermissions.Read, ProjectsPermissions.Manage).HandleAsync(Query(), CancellationToken.None));
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Handler(Billing).HandleAsync(new ListUnbilledTimeQuery(Guid.CreateVersion7(), null, null, null), CancellationToken.None));
    }

    [Fact]
    public async Task OnlyProjectsBilledByWhatWasExecutedEnterAndTheOthersAreNotEvenAnOption()
    {
        var executed = StoredProject("Mantenimiento");
        var quoted = Guid.CreateVersion7();
        var fixedProject = StoredProject("Portal por cotización", quoted);
        _plans.Plans[quoted] = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "COP", false, [], null, [], null, null, 0);
        Team(executed, (Walter, Developer));
        Logged(executed, Walter, 60, new DateOnly(2026, 12, 10));
        Logged(fixedProject, Walter, 600, new DateOnly(2026, 11, 1));

        var view = await Handler(Billing).HandleAsync(Query(), CancellationToken.None);

        Assert.Equal(60, view.Totals.Minutes);
        Assert.Equal(new DateOnly(2026, 12, 10), view.Totals.Oldest!.Date);
        Assert.Equal([executed.Id], view.ProjectOptions.Select(option => option.Id));
        Assert.Equal([executed.Id], Assert.Single(view.Items).Projects.Select(project => project.Id));
    }

    [Fact]
    public async Task AnHourInADraftCountsAsUnbilledAndAConfirmedOneDoesNotAndAVoidedOneIsUnbilledAgain()
    {
        var project = StoredProject("Mantenimiento");
        Team(project, (Walter, Developer));
        var draft = Logged(project, Walter, 60, new DateOnly(2026, 12, 1));
        var confirmed = Logged(project, Walter, 120, new DateOnly(2026, 12, 2));
        var voided = Logged(project, Walter, 30, new DateOnly(2026, 12, 3));
        Logged(project, Walter, 15, new DateOnly(2026, 12, 4));
        foreach (var (entry, status) in new[]
        {
            (draft, ProjectChargeStatus.Draft), (confirmed, ProjectChargeStatus.Confirmed), (voided, ProjectChargeStatus.Voided),
        })
        {
            var chargeId = Guid.CreateVersion7();
            TestEntries.ClaimedBy(entry, chargeId);
            _entries.ChargeStatuses[chargeId] = status;
        }

        var view = await Handler(Billing).HandleAsync(Query(), CancellationToken.None);

        // Borrador (60) + anulado (30) + libre (15); el confirmado no cuenta.
        Assert.Equal(105, view.Totals.Minutes);
        Assert.Equal(new DateOnly(2026, 12, 1), Assert.Single(view.Items).OldestDate);
    }

    [Fact]
    public async Task AChangedCutMovesOverdueOnlyFromTheNextCut()
    {
        // Sin día acordado el corte es el último del mes; hoy (22 de diciembre) se cambia al 10. El 10 de diciembre ya pasó pero nunca hubo
        // corte: sólo lo anterior al 30 de noviembre está vencido.
        var project = StoredProject("Mantenimiento");
        Team(project, (Walter, Developer), (Lina, Developer));
        _settings.Stored.Single().ChangeBilling(new ProjectBillingChange(10, null, null, false, false), null, Today, Now);
        Logged(project, Walter, 60, new DateOnly(2026, 12, 5));
        Logged(project, Lina, 45, new DateOnly(2026, 11, 30));

        var view = await Handler(Billing).HandleAsync(Query(), CancellationToken.None);

        Assert.False(view.Items.Single(row => row.MemberId == Walter).Overdue);
        Assert.True(view.Items.Single(row => row.MemberId == Lina).Overdue);
    }

    [Fact]
    public async Task TheQueriesAreConstantAndNeverOnePerRowOrPerProject()
    {
        var first = StoredProject("Alfa");
        var second = StoredProject("Beta");
        var third = StoredProject("Gamma");
        Team(first, (Walter, Developer));
        foreach (var project in new[] { first, second, third })
        {
            Logged(project, Walter, 60, new DateOnly(2026, 12, 5));
            Logged(project, Lina, 45, new DateOnly(2026, 12, 6));
        }

        var view = await Handler(Billing).HandleAsync(Query(), CancellationToken.None);

        Assert.Equal(2, view.Items.Count);
        Assert.Single(_plans.ManyCalls);
        Assert.Equal(1, _roles.ListCalls);
        Assert.Equal(1, _settings.ListCalls);
        Assert.Equal(1, _entries.UnbilledGroupCalls);
        Assert.Equal(1, _entries.UnbilledOldestCalls);
        Assert.Equal(1, _entries.UnbilledMemberCalls);
    }

    [Fact]
    public async Task AQuotedProjectWithoutAFrozenPlanIsSkippedAndLoggedAndTheOthersStillShow()
    {
        var healthy = StoredProject("Mantenimiento");
        var brokenQuotation = Guid.CreateVersion7();
        var broken = StoredProject("Portal roto", brokenQuotation);
        _plans.Missing.Add(brokenQuotation);
        Team(healthy, (Walter, Developer));
        Logged(healthy, Walter, 60, new DateOnly(2026, 12, 10));
        Logged(broken, Walter, 600, new DateOnly(2026, 11, 1));

        var view = await Handler(Billing).HandleAsync(Query(), CancellationToken.None);

        Assert.Equal(60, view.Totals.Minutes);
        Assert.Equal([healthy.Id], view.ProjectOptions.Select(option => option.Id));
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, entry.Level);
        Assert.Contains(broken.Id.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Contains(brokenQuotation.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Portal roto", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFilterThatMatchesNothingGivesTheEmptyViewWithItsOptions()
    {
        var project = StoredProject("Mantenimiento");
        Logged(project, Walter, 60, new DateOnly(2026, 12, 10));

        var view = await Handler(Billing).HandleAsync(Query(projectId: Guid.CreateVersion7()), CancellationToken.None);

        Assert.Empty(view.Items);
        Assert.Equal(0, view.Totals.Minutes);
        Assert.Null(view.Totals.Oldest);
        Assert.Equal([project.Id], view.ProjectOptions.Select(option => option.Id));
        Assert.Equal([Walter], view.MemberOptions.Select(option => option.Id));
    }

    [Fact]
    public async Task TheOverdueCutUsesTheTenantDayAndTheCutDayOfThePlan()
    {
        var quoted = Guid.CreateVersion7();
        var project = StoredProject("Mantenimiento", quoted);
        // Hoy es 22 de diciembre y el corte es el día 15: el último corte, estrictamente anterior a hoy, es el 15 de diciembre.
        _plans.Plans[quoted] = new ProjectsBillingPlan(ProjectBillingMode.Executed, "COP", false, [], null, [], 15, null, 0);
        Team(project, (Walter, Developer));
        Logged(project, Walter, 60, new DateOnly(2026, 12, 15));
        Logged(project, Lina, 60, new DateOnly(2026, 12, 16));

        var view = await Handler(Billing).HandleAsync(Query(), CancellationToken.None);

        Assert.True(view.Items.Single(row => row.MemberId == Walter).Overdue);
        Assert.False(view.Items.Single(row => row.MemberId == Lina).Overdue);
    }
}
