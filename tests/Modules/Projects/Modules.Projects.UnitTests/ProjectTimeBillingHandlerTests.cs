using System.Reflection;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 647), tareas 3 y 4: listar las horas de un proyecto con su estado de cobro y apartarlas del cobro. El filtro
/// y la página de verdad son SQL y se prueban contra Postgres (<c>ProjectTimeEntriesBillingApiTests</c>); acá, los permisos, el orden de los
/// errores, el valor de cada hora y el todo o nada, con los puertos como dobles.</summary>
public sealed class ProjectTimeBillingHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Executed, "COP", false, [], null, [], null, null, 0),
    };

    public ProjectTimeBillingHandlerTests()
    {
        _members.Names[Walter] = "Walter Trabajador";
        _members.Names[Lina] = "Lina Líder";
        _roles.Stored.Add(ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 120_000m)), "COP", false, 1, Now));
    }

    private Project StoredProject()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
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

    private TimeEntry StoredEntry(Project project, int minutes = 60)
    {
        var entry = project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(new DateOnly(2026, 12, 19), minutes, null), Today, Now);
        _entries.Stored.Add(entry);
        return entry;
    }

    private static ProjectTimeEntryRow Row(
        Guid member, int minutes, DateOnly date, bool billable = true, ProjectChargeStatus? status = null, Guid? chargeId = null) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 3, "Talleres", false, member, date, minutes, null, billable, chargeId, status);

    private ListProjectTimeEntriesHandler ListHandler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        return new ListProjectTimeEntriesHandler(
            context,
            new FakeTenantModules(),
            _projects,
            _entries,
            _members,
            new ProjectMemberRatesLoader(
                new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository()), _roles, _settings, new FakeTenantDefaultCurrency("COP")),
            new ListProjectTimeEntriesValidator());
    }

    private SetTimeEntriesBillableHandler SetHandler(params string[] permissions) =>
        new(
            new FakeExecutionContext(Tenant, permissions),
            new FakeTenantModules(),
            new FakeTenantClock(Now),
            _projects,
            _entries,
            _unitOfWork,
            _audit,
            new SetTimeEntriesBillableValidator());

    private static string[] Read => [ProjectsPermissions.Read];

    private static string[] Billing => [ProjectsPermissions.Read, ProjectsPermissions.BillingManage];

    private static ListProjectTimeEntriesQuery Query(
        Guid projectId, string? state = null, DateOnly? from = null, DateOnly? to = null, int? page = null, int? pageSize = null) =>
        new(Tenant, projectId, from, to, null, state, page, pageSize);

    [Fact]
    public async Task WithoutBillingManageNoValueTravelsAndNeitherThePlanNorTheRatesAreRead()
    {
        var project = StoredProject();
        _entries.ProjectRows.Add(Row(Walter, 90, Today));

        var page = await ListHandler(Read).HandleAsync(Query(project.Id), CancellationToken.None);

        var item = Assert.Single(page.Items);
        Assert.Null(item.Value);
        Assert.Null(page.Currency);
        // Sin projects.billing.manage no se lee nada del dinero: ni los roles, ni el plan (uno ni varios), ni el equipo.
        Assert.Equal(0, _roles.ListCalls);
        Assert.Equal(0, _plans.FindCalls);
        Assert.Empty(_plans.ManyCalls);
    }

    [Fact]
    public async Task WithBillingManageEachHourIsValuedByTheRoleOfItsPersonAndNullWithoutRole()
    {
        var project = StoredProject();
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        settings.ReplaceTeam([new ProjectTeamAssignment(Walter, Developer)], Now);
        _settings.Stored.Add(settings);
        _entries.ProjectRows.Add(Row(Walter, 50, Today));
        _entries.ProjectRows.Add(Row(Lina, 60, Today.AddDays(-1)));

        var page = await ListHandler(Billing).HandleAsync(Query(project.Id), CancellationToken.None);

        Assert.Equal("COP", page.Currency);
        Assert.Equal(100_000m, page.Items[0].Value);
        Assert.Null(page.Items[1].Value);
        Assert.Equal(1, _roles.ListCalls);
    }

    [Fact]
    public async Task TheStateIsDerivedAndTheChargeTravelsOnlyInADraftOrBilled()
    {
        var project = StoredProject();
        var charge = Guid.CreateVersion7();
        _entries.ProjectRows.Add(Row(Walter, 10, Today));
        _entries.ProjectRows.Add(Row(Walter, 10, Today.AddDays(-1), status: ProjectChargeStatus.Draft, chargeId: charge));
        _entries.ProjectRows.Add(Row(Walter, 10, Today.AddDays(-2), status: ProjectChargeStatus.Paid, chargeId: charge));
        _entries.ProjectRows.Add(Row(Walter, 10, Today.AddDays(-3), status: ProjectChargeStatus.Voided, chargeId: charge));
        _entries.ProjectRows.Add(Row(Walter, 10, Today.AddDays(-4), billable: false));

        var page = await ListHandler(Read).HandleAsync(Query(project.Id), CancellationToken.None);

        Assert.Equal(
            [("Unbilled", null), ("InDraft", charge), ("Billed", charge), ("Unbilled", null), ("NonBillable", null)],
            page.Items.Select(item => (item.State, item.ChargeId)));
        Assert.Equal("HU-3", page.Items[0].StoryKey);
        Assert.Equal("Walter Trabajador", page.Items[0].MemberName);
    }

    [Fact]
    public async Task TheStateFilterAndThePageComeFromThePort()
    {
        var project = StoredProject();
        for (var day = 0; day < 30; day++)
        {
            _entries.ProjectRows.Add(Row(Walter, 10, Today.AddDays(-day), billable: day % 2 == 0));
        }

        var apart = await ListHandler(Read).HandleAsync(Query(project.Id, state: "nonbillable", pageSize: 7, page: 2), CancellationToken.None);

        Assert.Equal(15, apart.Total);
        Assert.Equal(7, apart.Items.Count);
        Assert.Equal(2, apart.Page);
        Assert.Equal(7, apart.PageSize);
        Assert.All(apart.Items, item => Assert.Equal("NonBillable", item.State));
    }

    [Theory]
    [InlineData(null, null, 1, 25)]
    [InlineData(0, 0, 1, 25)]
    [InlineData(-5, 500, 1, 100)]
    [InlineData(3, 100, 3, 100)]
    public async Task ThePageAndItsSizeAreNormalizedNotRejected(int? page, int? pageSize, int expectedPage, int expectedSize)
    {
        var project = StoredProject();

        var result = await ListHandler(Read).HandleAsync(Query(project.Id, page: page, pageSize: pageSize), CancellationToken.None);

        Assert.Equal(expectedPage, result.Page);
        Assert.Equal(expectedSize, result.PageSize);
    }

    [Fact]
    public async Task AnUnknownStateIs422OnStateAndAFromAfterToIs422OnToBeforeTheProjectIsRead()
    {
        var project = StoredProject();

        var state = await Assert.ThrowsAsync<ValidationException>(
            () => ListHandler(Read).HandleAsync(Query(project.Id, state: "1"), CancellationToken.None));
        var range = await Assert.ThrowsAsync<ValidationException>(
            () => ListHandler(Read).HandleAsync(Query(project.Id, from: Today, to: Today.AddDays(-1)), CancellationToken.None));
        var sameDay = await ListHandler(Read).HandleAsync(Query(project.Id, from: Today, to: Today), CancellationToken.None);

        Assert.Equal(["State"], state.Errors.Select(error => error.PropertyName));
        Assert.Equal(["To"], range.Errors.Select(error => error.PropertyName));
        Assert.Empty(sameDay.Items);
        Assert.Equal(1, _entries.ProjectListCalls);
    }

    [Fact]
    public async Task ListingNeedsReadAndAnUnknownProjectIs404()
    {
        var project = StoredProject();

        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ListHandler(ProjectsPermissions.Work).HandleAsync(Query(project.Id), CancellationToken.None));
        await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => ListHandler(Read).HandleAsync(Query(Guid.CreateVersion7()), CancellationToken.None));
    }

    [Fact]
    public async Task SettingAsideChangesOnlyWhatDiffersAndAuditsEachOneInTheSameSave()
    {
        var project = StoredProject();
        var first = StoredEntry(project);
        var second = StoredEntry(project);
        var third = StoredEntry(project);
        project.SetTimeEntryBillable(third, false, null, Now);

        await SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([first.Id, second.Id, third.Id, first.Id], false)),
            CancellationToken.None);

        Assert.False(first.Billable);
        Assert.False(second.Billable);
        Assert.Equal(2, first.Version);
        Assert.Equal(2, third.Version);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, entry => Assert.Equal("projects.time_entry.updated", entry.Action));
        Assert.All(_audit.ChangedFields, fields => Assert.Equal(["billable"], fields));
        Assert.Equal(new[] { first.Id, second.Id }.Select(id => id.ToString()).Order(), _audit.Entries.Select(entry => entry.ResourceId).Order());
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public async Task AskingForWhatAlreadyIsSavesAndAuditsNothing()
    {
        var project = StoredProject();
        var entry = StoredEntry(project);

        await SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([entry.Id], true)), CancellationToken.None);

        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(1, entry.Version);
    }

    [Fact]
    public async Task MarkingNonBillableAnEntryInADraftReleasesItAndTheAuditSaysSo()
    {
        var project = StoredProject();
        var entry = StoredEntry(project);
        var charge = Guid.CreateVersion7();
        TestEntries.ClaimedBy(entry, charge);
        _entries.ChargeStatuses[charge] = ProjectChargeStatus.Draft;

        await SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([entry.Id], false)), CancellationToken.None);

        Assert.False(entry.Billable);
        Assert.Null(entry.ChargeId);
        Assert.Equal(1, _unitOfWork.Saves);
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal("projects.time_entry.updated", audit.Action);
        Assert.Equal(entry.Id.ToString(), audit.ResourceId);
        Assert.Equal(["billable"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task OneBilledEntryChangesNoneOfTheList()
    {
        var project = StoredProject();
        var free = StoredEntry(project);
        var billed = StoredEntry(project);
        var charge = Guid.CreateVersion7();
        TestEntries.ClaimedBy(billed, charge);
        _entries.ChargeStatuses[charge] = ProjectChargeStatus.Invoiced;

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([free.Id, billed.Id], false)),
            CancellationToken.None));

        Assert.Equal("projects.time_entry.billed", error.Code);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnEntryOfAnotherProjectIs404EvenWhenAnotherOneInTheListIsBilled()
    {
        var project = StoredProject();
        var other = StoredProject();
        var billed = StoredEntry(project);
        var foreign = StoredEntry(other);
        var charge = Guid.CreateVersion7();
        TestEntries.ClaimedBy(billed, charge);
        _entries.ChargeStatuses[charge] = ProjectChargeStatus.Paid;

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([billed.Id, foreign.Id], false)),
            CancellationToken.None));

        Assert.Equal("projects.time_entry.not_found", error.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task SettingAsideWorksOnAPausedProject()
    {
        var project = StoredProject();
        var entry = StoredEntry(project);
        project.Pause(null, Now);

        await SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([entry.Id], false)), CancellationToken.None);

        Assert.False(entry.Billable);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task SettingAsideNeedsBillingManageNotManageOrWork()
    {
        var project = StoredProject();
        var entry = StoredEntry(project);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => SetHandler(
            ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, project.Id, new SetTimeEntriesBillableRequest([entry.Id], false)), CancellationToken.None));

        Assert.True(entry.Billable);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnUnknownProjectIs404()
    {
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => SetHandler(Billing).HandleAsync(
            new SetTimeEntriesBillableCommand(Tenant, Guid.CreateVersion7(), new SetTimeEntriesBillableRequest([Guid.CreateVersion7()], false)),
            CancellationToken.None));
    }

    [Fact]
    public void TheValidatorWantsOneToFiveHundredIdsWithoutAnEmptyGuidAndABillableValue()
    {
        var validator = new SetTimeEntriesBillableValidator();
        IEnumerable<string> Fields(IReadOnlyList<Guid>? ids, bool? billable) =>
            validator.Validate(new SetTimeEntriesBillableRequest(ids, billable)).Errors.Select(error => error.PropertyName).Distinct();

        Assert.Empty(Fields([Guid.CreateVersion7()], true));
        Assert.Empty(Fields(Enumerable.Range(0, 500).Select(_ => Guid.CreateVersion7()).ToList(), false));
        Assert.Equal(["EntryIds"], Fields(null, true));
        Assert.Equal(["EntryIds"], Fields([], true));
        Assert.Equal(["EntryIds"], Fields(Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7()).ToList(), true));
        Assert.Equal(["EntryIds"], Fields([Guid.Empty], true));
        Assert.Equal(["Billable"], Fields([Guid.CreateVersion7()], null));
    }
}
