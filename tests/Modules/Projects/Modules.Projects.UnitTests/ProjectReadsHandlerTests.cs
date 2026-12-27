using System.Globalization;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-19 (limpieza tras la cotización), pasos 1 y 2: el texto de respaldo «Sin nombre» que viaja a la pantalla y el
/// bloque de cotizaciones sin proyecto, que sólo ve quien gestiona. Los puertos hacia otros módulos son dobles.</summary>
public sealed class ProjectReadsHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsQuotationSource _quotations = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeStoryTimerRepository _timers;
    private readonly CapturingLogger<ListProjectsHandler> _logger = new();

    public ProjectReadsHandlerTests() => _timers = new FakeStoryTimerRepository(_projects);

    private ListProjectsHandler ListHandler(params string[] permissions) => new(
        new FakeExecutionContext(Tenant, permissions),
        new FakeTenantModules(),
        _projects,
        _members,
        _quotations,
        TestAdvanceReader.Create(),
        new ProjectBillingPlanReader(
            new FakeProjectsBillingPlanSource(), new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository()),
        new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)),
        _entries,
        new ListProjectsValidator(),
        _logger);

    private Project Stored()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0002", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    [Fact]
    public async Task AMissingResponsibleOrCustomerNameShowsSinNombreInTheList()
    {
        Stored();
        _quotations.Approved.Add(new ProjectsApprovedQuotation(QuotationId, "COT-0001", "Portal de pacientes", null));

        var list = await ListHandler(ProjectsPermissions.Read, ProjectsPermissions.Manage)
            .HandleAsync(new ListProjectsQuery(Tenant, null, null, null, null), CancellationToken.None);

        Assert.Equal("Sin nombre", Assert.Single(list.Items).ResponsibleName);
        Assert.Equal("Sin nombre", Assert.Single(list.QuotationsWithoutProject!).CustomerName);
    }

    [Fact]
    public async Task AMissingResponsibleNameShowsSinNombreOnTheBoard()
    {
        var project = Stored();
        var handler = new GetProjectHandler(
            new FakeExecutionContext(Tenant, ProjectsPermissions.Read),
            new FakeTenantModules(),
            _projects,
            TestBoardComposer.Create(new FakeExecutionContext(Tenant, ProjectsPermissions.Read), _members));

        var board = await handler.HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal("Sin nombre", board.ResponsibleName);
    }

    [Fact]
    public async Task TheBoardCarriesStoriesDoneAndStoriesTotal()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0003", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [],
                [
                    new QuotedItem(Guid.CreateVersion7(), "Uno", null, null, []),
                    new QuotedItem(Guid.CreateVersion7(), "Dos", null, null, []),
                    new QuotedItem(Guid.CreateVersion7(), "Tres", null, null, []),
                ],
                string.Empty,
                string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        var handler = new GetProjectHandler(
            new FakeExecutionContext(Tenant, ProjectsPermissions.Read),
            new FakeTenantModules(),
            _projects,
            TestBoardComposer.Create(new FakeExecutionContext(Tenant, ProjectsPermissions.Read), _members));

        var board = await handler.HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal(0, board.StoriesDone);
        Assert.Equal(3, board.StoriesTotal);
    }

    [Fact]
    public async Task AReaderGetsNullQuotationsWithoutProjectAndAManagerGetsThem()
    {
        _quotations.Approved.Add(new ProjectsApprovedQuotation(QuotationId, "COT-0001", "Portal de pacientes", "Verde Esencial S.A.S."));

        var asReader = await ListHandler(ProjectsPermissions.Read)
            .HandleAsync(new ListProjectsQuery(Tenant, null, null, null, null), CancellationToken.None);
        var asManager = await ListHandler(ProjectsPermissions.Read, ProjectsPermissions.Manage)
            .HandleAsync(new ListProjectsQuery(Tenant, null, null, null, null), CancellationToken.None);

        Assert.Null(asReader.QuotationsWithoutProject);
        Assert.Equal([QuotationId], asManager.QuotationsWithoutProject!.Select(quotation => quotation.Id));
    }

    private async Task<ProjectBoardDto> BoardAsync(Project project, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        return await new GetProjectHandler(context, new FakeTenantModules(), _projects, TestBoardComposer.Create(context, _members))
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
    }

    [Fact]
    public async Task TheBoardOfAnActiveProjectHasNoPauseAndOffersPause()
    {
        var project = Stored();

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);

        Assert.Null(board.PausedAt);
        Assert.Null(board.PausedByName);
        Assert.Equal(
            ["MoveStory", "EditStory", "LogTime", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"],
            board.AllowedActions);
    }

    private static Project WithThreeStories(Guid tenant) =>
        Project.CreateFromQuotation(
            tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0004", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [],
                [
                    new QuotedItem(Guid.CreateVersion7(), "Uno", null, null, []),
                    new QuotedItem(Guid.CreateVersion7(), "Dos", null, null, []),
                    new QuotedItem(Guid.CreateVersion7(), "Tres", null, null, []),
                ],
                string.Empty,
                string.Empty),
            null,
            DateTimeOffset.UtcNow);

    private async Task<ProjectBoardDto> BoardWithTimeAsync(Project project, Guid? memberId)
    {
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Work);
        return await new GetProjectHandler(
                context, new FakeTenantModules(), _projects, TestBoardComposer.Create(context, _members, _entries, _timers, memberId))
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
    }

    [Fact]
    public async Task TheBoardCarriesLoggedMinutesPerStory()
    {
        var project = WithThreeStories(Tenant);
        _projects.Add(project);
        var today = new DateOnly(2026, 12, 20);
        _entries.Stored.Add(project.LogTime(project.Stories[0].Id, MemberId, new TimeEntryValues(today, 30, null), today, DateTimeOffset.UtcNow));
        _entries.Stored.Add(project.LogTime(project.Stories[0].Id, MemberId, new TimeEntryValues(today, 45, null), today, DateTimeOffset.UtcNow));

        var board = await BoardWithTimeAsync(project, MemberId);

        Assert.Equal([75, 0, 0], board.Stories.OrderBy(story => story.Key).Select(story => story.LoggedMinutes));
    }

    [Fact]
    public async Task TheBoardShowsMyRunningTimerOnlyForThisProject()
    {
        var project = WithThreeStories(Tenant);
        var other = WithThreeStories(Tenant);
        _projects.Add(project);
        _projects.Add(other);
        var startedAt = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        _timers.Stored.Add(project.StartTimer(project.Stories[1].Id, MemberId, startedAt));

        var mine = await BoardWithTimeAsync(project, MemberId);
        var elsewhere = await BoardWithTimeAsync(other, MemberId);
        var withoutMembership = await BoardWithTimeAsync(project, null);

        Assert.Equal(new MyRunningTimerDto(project.Stories[1].Id, startedAt), mine.MyRunningTimer);
        Assert.Null(elsewhere.MyRunningTimer);
        Assert.Null(withoutMembership.MyRunningTimer);
    }

    [Fact]
    public async Task ThePausedBoardShowsWhoAndWhenAndOffersUpdateAndResume()
    {
        var project = Stored();
        var pausedAt = DateTimeOffset.UtcNow;
        project.Pause(MemberId, pausedAt);
        _members.Names[MemberId] = "Lina Líder";

        var manager = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);
        var worker = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work);
        var reader = await BoardAsync(project, ProjectsPermissions.Read);

        Assert.Equal(pausedAt, manager.PausedAt);
        Assert.Equal("Lina Líder", manager.PausedByName);
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], manager.AllowedActions);
        Assert.Empty(worker.AllowedActions);
        Assert.Empty(reader.AllowedActions);
    }

    [Fact]
    public async Task TheBoardOfAnActiveProjectHasNoPausedActions()
    {
        var project = Stored();

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);

        Assert.NotNull(board.PausedActions);
        Assert.Empty(board.PausedActions);
    }

    [Fact]
    public async Task ThePausedBoardListsWhatEachCallerCouldDoOnceResumed()
    {
        var project = Stored();
        project.Pause(MemberId, DateTimeOffset.UtcNow);

        var manager = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);
        var onlyManage = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var worker = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work);
        var reader = await BoardAsync(project, ProjectsPermissions.Read);

        Assert.Equal(["MoveStory", "EditStory", "LogTime", "CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"], manager.PausedActions);
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], manager.AllowedActions);
        Assert.Equal(["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase"], onlyManage.PausedActions);
        Assert.Equal(["Update", "Resume", "Close", "Cancel"], onlyManage.AllowedActions);
        Assert.Equal(["MoveStory", "EditStory", "LogTime"], worker.PausedActions);
        Assert.Empty(worker.AllowedActions);
        Assert.Empty(reader.PausedActions);
        Assert.Empty(reader.AllowedActions);
    }

    [Fact]
    public async Task APauserWithoutNameShowsSinNombre()
    {
        var project = Stored();
        project.Pause(MemberId, DateTimeOffset.UtcNow);

        var board = await BoardAsync(project, ProjectsPermissions.Read);

        Assert.Equal("Sin nombre", board.PausedByName);
    }

    private static Project WithQuotedItems(params QuotedItem[] items) =>
        Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0005", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], items, string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);

    private static QuotedItem EightHourItem() =>
        new(Guid.CreateVersion7(), "Uno", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 8m)]);

    private static void EditFirstStory(Project project, DateOnly dueDate, params AcceptanceCriterionInput[] criteria) =>
        project.EditStory(
            project.Stories[0].Id,
            null,
            new StoryEdit(project.Stories[0].Title, null, null, null, dueDate, criteria),
            MemberId,
            DateTimeOffset.UtcNow);

    private async Task<ProjectBoardDto> BoardAtAsync(Project project, ITenantClock clock)
    {
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Read);
        return await new GetProjectHandler(
                context,
                new FakeTenantModules(),
                _projects,
                TestBoardComposer.Create(context, _members, _entries, _timers, clock: clock))
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
    }

    [Fact]
    public async Task TheBoardCarriesTheDueDateEstimateAndCriteriaOfEachStory()
    {
        var project = WithQuotedItems(EightHourItem());
        project.AddStory("Ajuste", null, Guid.CreateVersion7(), MemberId, DateTimeOffset.UtcNow);
        EditFirstStory(project, new DateOnly(2026, 12, 19), new AcceptanceCriterionInput(null, "Acta firmada", true), new AcceptanceCriterionInput(null, "Agenda", false));
        var today = new DateOnly(2026, 12, 20);
        _entries.Stored.Add(project.LogTime(project.Stories[0].Id, MemberId, new TimeEntryValues(today, 481, null), today, DateTimeOffset.UtcNow));
        _projects.Add(project);

        var board = await BoardAtAsync(project, new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)));

        var quoted = board.Stories[0];
        Assert.Equal(new DateOnly(2026, 12, 19), quoted.DueDate);
        Assert.Equal(480, quoted.EstimatedMinutes);
        Assert.True(quoted.OverEstimate);
        Assert.Equal(1, quoted.CriteriaDone);
        Assert.Equal(2, quoted.CriteriaTotal);
        var added = board.Stories[1];
        Assert.Null(added.DueDate);
        Assert.Null(added.EstimatedMinutes);
        Assert.False(added.OverEstimate);
        Assert.Equal(0, added.CriteriaDone);
        Assert.Equal(0, added.CriteriaTotal);
        Assert.False(added.Overdue);
    }

    // Tarjeta 790: el consumo de horas del proyecto y de cada épica.
    [Fact]
    public async Task TheBoardCarriesTheHoursOfTheProjectAndEachEpic()
    {
        var project = WithHoursScope();
        var today = new DateOnly(2026, 12, 20);
        _entries.Stored.Add(project.LogTime(project.Stories[0].Id, MemberId, new TimeEntryValues(today, 1440, null), today, DateTimeOffset.UtcNow));
        project.AddEpic("Soporte", DateTimeOffset.UtcNow);
        _projects.Add(project);

        var board = await BoardWithTimeAsync(project, MemberId);

        Assert.Equal((1440, 1920, "AtRisk"), (board.LoggedMinutes, board.EstimatedMinutes, board.HoursStatus));
        var discovery = board.Epics[0];
        Assert.Equal((1440, 960, "Over"), (discovery.LoggedMinutes, discovery.EstimatedMinutes, discovery.HoursStatus));
        var added = board.Epics[^1];
        Assert.Equal("Soporte", added.Name);
        Assert.Equal((0, null, null), (added.LoggedMinutes, added.EstimatedMinutes, added.HoursStatus));
    }

    /// <summary>1920 minutos: «Descubrimiento» con dos ítems de 8 h, «App móvil» con uno y uno suelto.</summary>
    private static Project WithHoursScope(string name = "Portal") =>
        Project.CreateFromQuotation(
            Tenant,
            name,
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true, [EightHourItem(), EightHourItem()]),
                    new QuotedPhase(Guid.CreateVersion7(), "App móvil", false, true, [EightHourItem()]),
                ],
                [EightHourItem()],
                string.Empty,
                string.Empty),
            null,
            DateTimeOffset.UtcNow);

    private static Project BlankWithStory()
    {
        var project = Project.CreateBlank(Tenant, "En blanco", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        project.AddStory("Una", null, Guid.CreateVersion7(), MemberId, DateTimeOffset.UtcNow);
        return project;
    }

    private Project StoredWithMinutes(Project project, int minutes)
    {
        var today = new DateOnly(2026, 12, 20);
        // Un registro a mano llega hasta 1440 minutos: lo que pasa va en otro.
        for (var left = minutes; left > 0; left -= 1440)
        {
            _entries.Stored.Add(project.LogTime(
                project.Stories[0].Id, MemberId, new TimeEntryValues(today, Math.Min(left, 1440), null), today, DateTimeOffset.UtcNow));
        }

        _projects.Add(project);
        return project;
    }

    private Task<ProjectListDto> ListByAsync(string? status, string? hoursStatus) =>
        ListHandler(ProjectsPermissions.Read)
            .HandleAsync(new ListProjectsQuery(Tenant, status, null, null, hoursStatus), CancellationToken.None);

    // Tarjeta 804: el estado manda sobre el permiso también al cerrar, cancelar y reabrir.
    [Theory]
    [InlineData(ProjectStatus.Active,
        "CreateStory CreateEpic RenameEpic AddOptionalPhase Update Pause Close Cancel", "")]
    [InlineData(ProjectStatus.Paused, "Update Resume Close Cancel", "CreateStory CreateEpic RenameEpic AddOptionalPhase")]
    [InlineData(ProjectStatus.Closed, "Reopen", "")]
    [InlineData(ProjectStatus.Cancelled, "Reopen", "")]
    public async Task TheActionsFollowTheStatus(ProjectStatus status, string allowed, string paused)
    {
        var project = InStatus(Stored(), status);

        var manager = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var worker = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work);

        Assert.Equal(allowed.Split(' ', StringSplitOptions.RemoveEmptyEntries), manager.AllowedActions);
        Assert.Equal(paused.Split(' ', StringSplitOptions.RemoveEmptyEntries), manager.PausedActions);
        var work = new[] { "MoveStory", "EditStory", "LogTime" };
        Assert.Equal(status == ProjectStatus.Active ? work : [], worker.AllowedActions);
        Assert.Equal(status == ProjectStatus.Paused ? work : [], worker.PausedActions);
    }

    // Tarjeta 806: el plazo de soporte. En estas pruebas hoy es 2026-12-26 en Bogotá.
    private static readonly DateOnly SupportToday = new(2026, 12, 26);

    private static FakeProjectsBillingPlanSource SupportPlans(int days, ProjectsBillingAmounts? amounts = null) => new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "COP", false, [], amounts, [], null, null, days),
    };

    private async Task<ProjectBoardDto> SupportBoardAsync(
        Project project, FakeProjectsBillingPlanSource plans, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        var composer = TestBoardComposer.Create(
            context, _members, clock: new FakeTenantClock(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero)), plans: plans);
        return await new GetProjectHandler(context, new FakeTenantModules(), _projects, composer)
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
    }

    private static void CloseOn(Project project, DateOnly closedOn) =>
        project.Close(closedOn, null, MemberId, false, SupportToday, DateTimeOffset.UtcNow);

    [Theory]
    [InlineData("Active", null, "NotStarted")]
    [InlineData("Paused", null, "NotStarted")]
    [InlineData("ClosedToday", "2027-01-25", "Active")]
    [InlineData("ClosedOn1126", "2026-12-26", "Active")]
    [InlineData("ClosedOn1125", "2026-12-25", "Ended")]
    [InlineData("Cancelled", null, null)]
    [InlineData("Reopened", null, "NotStarted")]
    public async Task TheBoardCarriesTheSupportTerm(string state, string? endsOn, string? status)
    {
        var project = Stored();
        switch (state)
        {
            case "Paused":
                project.Pause(MemberId, DateTimeOffset.UtcNow);
                break;
            case "ClosedToday":
                CloseOn(project, SupportToday);
                break;
            case "ClosedOn1126":
                CloseOn(project, new DateOnly(2026, 11, 26));
                break;
            case "ClosedOn1125":
                CloseOn(project, new DateOnly(2026, 11, 25));
                break;
            case "Cancelled":
                project.Cancel("Sin presupuesto", MemberId, DateTimeOffset.UtcNow);
                break;
            case "Reopened":
                CloseOn(project, SupportToday);
                project.Reopen(MemberId, DateTimeOffset.UtcNow);
                break;
        }

        var board = await SupportBoardAsync(project, SupportPlans(30), ProjectsPermissions.Read);

        var expected = status is null
            ? null
            : new ProjectSupportTermDto(
                30, endsOn is null ? null : DateOnly.ParseExact(endsOn, "yyyy-MM-dd", CultureInfo.InvariantCulture), status);
        Assert.Equal(expected, board.Support);
    }

    [Fact]
    public async Task WithoutQuotedSupportDaysTheBoardHasNoSupport()
    {
        var withoutDays = Stored();
        var blank = BlankWithStory();
        _projects.Add(blank);
        var priced = new ProjectsBillingAmounts(100m, 100m, 0m, 19m, null);

        Assert.Null((await SupportBoardAsync(withoutDays, SupportPlans(0), ProjectsPermissions.Read)).Support);
        Assert.Null((await SupportBoardAsync(blank, SupportPlans(30), ProjectsPermissions.Read)).Support);
        // Los montos de soporte no dicen que haya plazo: sólo los días.
        Assert.Null((await SupportBoardAsync(withoutDays, SupportPlans(0, priced), ProjectsPermissions.Read)).Support);
    }

    private async Task<ProjectListDto> SupportListAsync(
        FakeProjectsBillingPlanSource plans, string? status, ILogger<ProjectBillingPlanReader>? logger = null)
    {
        var reader = new ProjectBillingPlanReader(
            plans, new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository(), logger);
        var handler = new ListProjectsHandler(
            new FakeExecutionContext(Tenant, ProjectsPermissions.Read),
            new FakeTenantModules(),
            _projects,
            _members,
            _quotations,
            TestAdvanceReader.Create(plans),
            reader,
            new FakeTenantClock(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero)),
            _entries,
            new ListProjectsValidator(),
            _logger);
        return await handler.HandleAsync(new ListProjectsQuery(Tenant, status, null, null, null), CancellationToken.None);
    }

    [Fact]
    public async Task TheListCarriesTheSupportTermWithASingleReadOfThePlans()
    {
        var live = Stored();
        var closed = Stored();
        CloseOn(closed, SupportToday);
        var cancelled = Stored();
        cancelled.Cancel("Sin presupuesto", MemberId, DateTimeOffset.UtcNow);
        var blank = BlankWithStory();
        _projects.Add(blank);
        var plans = SupportPlans(30);

        var active = await SupportListAsync(plans, "Active");

        Assert.Equal(
            new ProjectSupportTermDto(30, null, "NotStarted"), Assert.Single(active.Items, item => item.Id == live.Id).Support);
        Assert.Null(Assert.Single(active.Items, item => item.Id == blank.Id).Support);
        Assert.Single(plans.ManyCalls);

        var finished = await SupportListAsync(plans, "Finished");

        Assert.Equal(
            new ProjectSupportTermDto(30, new DateOnly(2027, 1, 25), "Active"),
            Assert.Single(finished.Items, item => item.Id == closed.Id).Support);
        Assert.Null(Assert.Single(finished.Items, item => item.Id == cancelled.Id).Support);
        Assert.Equal(2, plans.ManyCalls.Count);
    }

    [Fact]
    public async Task AProjectWithoutAReadablePlanStaysInTheListWithoutSupport()
    {
        var broken = Stored();
        var healthy = Stored();
        var plans = SupportPlans(30);
        plans.Missing.Add(broken.QuotationId!.Value);
        var logger = new CapturingLogger<ProjectBillingPlanReader>();

        var list = await SupportListAsync(plans, null, logger);

        Assert.Null(Assert.Single(list.Items, item => item.Id == broken.Id).Support);
        Assert.Equal(
            new ProjectSupportTermDto(30, null, "NotStarted"), Assert.Single(list.Items, item => item.Id == healthy.Id).Support);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Entries).Level);
    }

    private static Project InStatus(Project project, ProjectStatus status)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (status == ProjectStatus.Paused)
        {
            project.Pause(MemberId, DateTimeOffset.UtcNow);
        }
        else if (status == ProjectStatus.Closed)
        {
            project.Close(today, "Entregado", MemberId, false, today, DateTimeOffset.UtcNow);
        }
        else if (status == ProjectStatus.Cancelled)
        {
            project.Cancel("Sin presupuesto", MemberId, DateTimeOffset.UtcNow);
        }

        return project;
    }

    // El contador protege un número constante de consultas en el tablero: una para todos los hitos si hay alguno que mirar, ninguna si no.
    [Theory]
    [InlineData("Uncharged", "Saldo final", 1)]
    [InlineData("Confirmed", "", 1)]
    [InlineData("VoidedAfterMarked", "Saldo final", 1)]
    [InlineData("VoidedWithoutCharging", "", 1)]
    [InlineData("Cancelled", "", 0)]
    [InlineData("WithoutManage", "", 0)]
    [InlineData("WithoutAClosingMilestone", "", 0)]
    public async Task TheBoardNamesWhatClosingWouldCharge(string state, string expected, int calls)
    {
        var project = Stored();
        var milestone = Guid.CreateVersion7();
        var trigger = state == "WithoutAClosingMilestone" ? ProjectMilestoneTrigger.Approval : ProjectMilestoneTrigger.Closing;
        var plans = new FakeProjectsBillingPlanSource
        {
            DefaultPlan = new ProjectsBillingPlan(
                ProjectBillingMode.Fixed, "COP", false,
                [new ProjectsBillingMilestone(
                    milestone, "Saldo final", trigger, null, null, null, new ProjectsBillingAmounts(100m, 100m, 0m, 19m, null))],
                null, [], null, null, 0),
        };
        var charges = new FakeProjectChargeRepository();
        var amounts = new ProjectChargeAmounts(100m, 100m, 0m, 19m);
        var at = DateTimeOffset.UtcNow;
        if (state is "Confirmed" or "VoidedAfterMarked")
        {
            var charge = ProjectCharge.Mark(
                Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Saldo final", "COP", amounts, milestone, null, at, null);
            if (state == "VoidedAfterMarked")
            {
                charge.Void("Se marcó por error", InvoiceGates.Of(), at.AddMinutes(1));
            }

            charges.Add(charge);
        }
        else if (state == "VoidedWithoutCharging")
        {
            charges.Add(ProjectCharge.BornVoided(
                Tenant, project.Id, 1, "Saldo final", "COP", amounts, milestone, null, "No se cobra", at));
        }
        else if (state == "Cancelled")
        {
            InStatus(project, ProjectStatus.Cancelled);
        }

        var permission = state == "WithoutManage" ? ProjectsPermissions.Work : ProjectsPermissions.Manage;

        var board = await DeliveryBoardAsync(project, plans, charges, ProjectsPermissions.Read, permission);

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), board.ClosingMilestones);
        Assert.Equal(calls, charges.LatestOfMilestonesCalls);
    }

    private Project Listed(string name, ProjectStatus status)
    {
        var project = Project.CreateBlank(Tenant, name, MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(InStatus(project, status));
        return project;
    }

    private void ListOneOfEachStatus()
    {
        foreach (var status in new[] { ProjectStatus.Active, ProjectStatus.Paused, ProjectStatus.Closed, ProjectStatus.Cancelled })
        {
            Listed(status.ToString(), status);
        }
    }

    [Fact]
    public async Task TheListWithoutStatusBringsOnlyTheLiveOnes()
    {
        ListOneOfEachStatus();

        var list = await ListByAsync(null, null);

        Assert.Equal(["Active", "Paused"], list.Items.Select(item => item.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Active", "Active")]
    [InlineData("Paused", "Paused")]
    [InlineData("Closed", "Closed")]
    [InlineData("Cancelled", "Cancelled")]
    [InlineData("Finished", "Cancelled Closed")]
    [InlineData("finished", "Cancelled Closed")]
    public async Task TheListFiltersByEachStatus(string filter, string expected)
    {
        ListOneOfEachStatus();

        var list = await ListByAsync(filter, null);

        Assert.Equal(expected.Split(' '), list.Items.Select(item => item.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Archived")]
    [InlineData("1")]
    public async Task AnUnknownStatusIsRejectedOnItsField(string filter)
    {
        var failure = await Assert.ThrowsAsync<ValidationException>(() => ListByAsync(filter, null));

        Assert.Equal(["status"], failure.Errors.Select(error => error.PropertyName));
    }

    [Fact]
    public async Task AFinishedRowCarriesItsEnding()
    {
        var closed = Listed("Closed", ProjectStatus.Closed);
        var cancelled = Listed("Cancelled", ProjectStatus.Cancelled);
        Listed("Active", ProjectStatus.Active);

        var finished = await ListByAsync("Finished", null);
        var live = await ListByAsync(null, null);

        var first = finished.Items.Single(item => item.Id == closed.Id);
        Assert.Equal((DateOnly.FromDateTime(DateTime.UtcNow), "Entregado", null, null), (first.ClosedOn, first.ClosingNote, first.CancelledAt, first.CancelReason));
        var second = finished.Items.Single(item => item.Id == cancelled.Id);
        Assert.Equal(cancelled.CancelledAt, second.CancelledAt);
        Assert.Equal((null, null, "Sin presupuesto"), (second.ClosedOn, second.ClosingNote, second.CancelReason));
        var alive = Assert.Single(live.Items);
        Assert.Equal((null, null, null, null), (alive.ClosedOn, alive.ClosingNote, alive.CancelledAt, alive.CancelReason));
    }

    // Tarjeta 790: cada fila de la lista trae su consumo; sin cotización no hay estimado ni estado.
    [Fact]
    public async Task TheListCarriesTheHoursOfEachProject()
    {
        var quoted = StoredWithMinutes(WithHoursScope(), 1440);
        var blank = StoredWithMinutes(BlankWithStory(), 45);

        var list = await ListByAsync(null, null);

        var first = Assert.Single(list.Items, item => item.Id == quoted.Id);
        Assert.Equal((1440, 1920, "AtRisk"), (first.LoggedMinutes, first.EstimatedMinutes, first.HoursStatus));
        var second = Assert.Single(list.Items, item => item.Id == blank.Id);
        Assert.Equal((45, null, null), (second.LoggedMinutes, second.EstimatedMinutes, second.HoursStatus));
    }

    [Theory]
    [InlineData("AtRisk", new[] { "Riesgo" }, new[] { "Riesgo" })]
    [InlineData("atrisk", new[] { "Riesgo" }, new[] { "Riesgo" })]
    [InlineData("Over", new[] { "Pasado" }, new string[0])]
    [InlineData("OnTrack", new[] { "Al día" }, new string[0])]
    [InlineData("", new[] { "Al día", "En blanco", "Pasado", "Riesgo" }, new[] { "En blanco", "Riesgo" })]
    public async Task TheListFiltersByHoursStatus(string filter, string[] expected, string[] expectedPaused)
    {
        Project Named(string name, int minutes)
        {
            return StoredWithMinutes(WithHoursScope(name), minutes);
        }

        Named("Riesgo", 1440).Pause(MemberId, DateTimeOffset.UtcNow);
        Named("Pasado", 1921);
        Named("Al día", 0);
        StoredWithMinutes(BlankWithStory(), 45).Pause(MemberId, DateTimeOffset.UtcNow);

        var all = await ListByAsync(null, filter);
        var paused = await ListByAsync("Paused", filter);

        Assert.Equal(expected, all.Items.Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.Equal(expectedPaused, paused.Items.Select(item => item.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Late")]
    [InlineData("1")]
    public async Task AnUnknownHoursStatusIsRejectedOnItsField(string filter)
    {
        var failure = await Assert.ThrowsAsync<ValidationException>(() => ListByAsync(null, filter));

        Assert.Equal(["hoursStatus"], failure.Errors.Select(error => error.PropertyName));
    }

    // CA-2: las horas de toda la lista salen de una sola suma, sea cual sea su tamaño.
    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task TheListAsksForTheHoursOnceForAnySize(int projects)
    {
        for (var number = 0; number < projects; number++)
        {
            StoredWithMinutes(WithHoursScope(), 60);
        }

        var list = await ListByAsync(null, null);

        Assert.Equal(projects, list.Items.Count);
        Assert.Equal(1, _entries.InScopeSumCalls);
    }

    // CA-1 (tarjeta 779): armar los datos de cada historia no cuesta una consulta por historia. Los criterios ya vienen con el proyecto.
    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task TheBoardAsksTheSameNumberOfQueriesForAnySize(int stories)
    {
        var project = WithQuotedItems(
            [.. Enumerable.Range(1, stories).Select(number => new QuotedItem(Guid.CreateVersion7(), $"Historia {number}", null, null, []))]);
        foreach (var story in project.Stories)
        {
            project.EditStory(
                story.Id,
                null,
                new StoryEdit(story.Title, null, null, null, new DateOnly(2026, 12, 19), [new AcceptanceCriterionInput(null, "Acta", true)]),
                MemberId,
                DateTimeOffset.UtcNow);
        }

        _projects.Add(project);
        var clock = new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

        // Un anticipo exigido y sin pagar, para que el tablero haga también las lecturas de exigencias quitadas y de pagos.
        var plans = new FakeProjectsBillingPlanSource
        {
            DefaultPlan = new ProjectsBillingPlan(
                ProjectBillingMode.Fixed, "USD", true,
                [new ProjectsBillingMilestone(
                    Guid.CreateVersion7(), "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 40m,
                    new ProjectsBillingAmounts(100m, 100m, 0m, 0m, null))],
                null, [], null, null, 0),
        };
        var added = new FakeProjectAddedMilestoneRepository();
        var charges = new FakeProjectChargeRepository();
        var waivers = new FakeProjectAdvanceWaiverRepository();
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Read);
        var composer = new ProjectBoardComposer(
            context,
            _members,
            _entries,
            _timers,
            new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
            new ProjectBillingPlanReader(plans, new FakeTenantDefaultCurrency(), added),
            TestAdvanceReader.Create(plans, charges, waivers, added),
            charges,
            clock);

        var board = await new GetProjectHandler(context, new FakeTenantModules(), _projects, composer)
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal(stories, board.Stories.Count);
        Assert.NotNull(board.AdvanceHold);
        Assert.Equal(1, clock.Calls);
        Assert.Equal(1, _entries.SumCalls);
        Assert.Equal(1, _members.NameCalls);
        Assert.Equal(1, _timers.FindCalls);
        Assert.Equal(1, plans.FindCalls);
        Assert.Single(added.Calls);
        Assert.Equal(1, waivers.Calls);
        Assert.Equal(1, charges.PaidMilestoneCalls);
    }

    // 2026-12-20 04:30 UTC es todavía el 19 en Bogotá: el día lo pone la zona de la empresa, no UTC.
    [Theory]
    [InlineData("America/Bogota", StoryColumn.ToDo, false)]
    [InlineData("UTC", StoryColumn.ToDo, true)]
    [InlineData("America/Bogota", StoryColumn.Done, false)]
    [InlineData("UTC", StoryColumn.Done, false)]
    public async Task TheBoardDecidesOverdueWithTheDayOfTheTenant(string timeZone, StoryColumn column, bool overdue)
    {
        var project = WithQuotedItems(EightHourItem());
        EditFirstStory(project, new DateOnly(2026, 12, 19));
        project.MoveStory(project.Stories[0].Id, column, false, MemberId, DateTimeOffset.UtcNow);
        _projects.Add(project);

        var board = await BoardAtAsync(project, new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 4, 30, 0, TimeSpan.Zero), timeZone));

        Assert.Equal(overdue, Assert.Single(board.Stories).Overdue);
    }

    // Tarjeta 812: un estimado que no se puede calcular es un dato de ese proyecto; no tumba la lista de la empresa. 40 000 000 h no caben en
    // minutos de un int, y decimal.MaxValue desborda al pasarlas a minutos.
    [Theory]
    [InlineData("40000000")]
    [InlineData("79228162514264337593543950335")]
    public async Task AProjectWhoseEstimateOverflowsStaysInTheListWithoutIt(string hours)
    {
        var item = new QuotedItem(
            Guid.CreateVersion7(), "Uno", null, null,
            [new QuotedEstimate(Guid.CreateVersion7(), decimal.Parse(hours, CultureInfo.InvariantCulture))]);
        var broken = Project.CreateFromQuotation(
            Tenant,
            "Proyecto roto",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0007", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [item], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        StoredWithMinutes(broken, 60);
        var healthy = StoredWithMinutes(WithHoursScope(), 1440);

        var list = await ListByAsync(null, null);

        Assert.Equal(2, list.Items.Count);
        var withoutEstimate = Assert.Single(list.Items, row => row.Id == broken.Id);
        Assert.Equal((60, null, null), (withoutEstimate.LoggedMinutes, withoutEstimate.EstimatedMinutes, withoutEstimate.HoursStatus));
        var whole = Assert.Single(list.Items, row => row.Id == healthy.Id);
        Assert.Equal((1440, 1920, "AtRisk"), (whole.LoggedMinutes, whole.EstimatedMinutes, whole.HoursStatus));
        var error = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Contains(broken.Id.ToString(), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Proyecto roto", error.Message, StringComparison.Ordinal);

        Assert.Equal([healthy.Id], (await ListByAsync(null, "AtRisk")).Items.Select(row => row.Id));
        Assert.Empty((await ListByAsync(null, "OnTrack")).Items);
    }

    private static readonly DateTimeOffset DeliveredAt = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    // Un proyecto cotizado con una fase por nombre, cada una con una historia hecha.
    private Project WithDonePhases(params string[] phases)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0008", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [.. phases.Select(name => new QuotedPhase(
                    Guid.CreateVersion7(), name, false, true, [new QuotedItem(Guid.CreateVersion7(), name, null, null, [])]))],
                [],
                string.Empty,
                string.Empty),
            null,
            DeliveredAt);
        foreach (var story in project.Stories.ToList())
        {
            project.MoveStory(story.Id, StoryColumn.Done, false, MemberId, DeliveredAt);
        }

        _projects.Add(project);
        return project;
    }

    private static void Deliver(Project project, ProjectEpic epic, Guid? recordedBy = null) =>
        project.DeliverEpic(
            epic.Id, new DateOnly(2026, 12, 19), "Marta Ruiz", "Acta firmada", recordedBy, new DateOnly(2026, 12, 20), DeliveredAt);

    // Un hito por entrega de cada fase del proyecto.
    private static FakeProjectsBillingPlanSource DeliveryPlans(Project project) => new()
    {
        DefaultPlan = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "COP", false,
            [.. project.Epics.Select(epic => new ProjectsBillingMilestone(
                Guid.CreateVersion7(), $"Entrega de {epic.Name}", ProjectMilestoneTrigger.PhaseDelivery, epic.SourcePhaseId, null, null,
                new ProjectsBillingAmounts(100m, 100m, 0m, 19m, null)))],
            null, [], null, null, 0),
    };

    private async Task<ProjectBoardDto> DeliveryBoardAsync(
        Project project, FakeProjectsBillingPlanSource plans, FakeProjectChargeRepository charges, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        var composer = TestBoardComposer.Create(context, _members, charges: charges, plans: plans);
        return await new GetProjectHandler(context, new FakeTenantModules(), _projects, composer)
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
    }

    [Fact]
    public async Task TheBoardCarriesTheDeliveryOfEachEpic()
    {
        var project = WithDonePhases("Con nombre", "Sin membresía", "Sin nombre", "Sin entregar");
        var named = Guid.CreateVersion7();
        _members.Names[named] = "Lina Líder";
        Deliver(project, project.Epics[0], named);
        Deliver(project, project.Epics[1]);
        Deliver(project, project.Epics[2], Guid.CreateVersion7());

        var board = await DeliveryBoardAsync(project, DeliveryPlans(project), new FakeProjectChargeRepository(), ProjectsPermissions.Read);

        var date = new DateOnly(2026, 12, 19);
        Assert.Equal(
            [
                new ProjectEpicDeliveryDto(date, "Marta Ruiz", "Acta firmada", "Lina Líder"),
                new ProjectEpicDeliveryDto(date, "Marta Ruiz", "Acta firmada", null),
                new ProjectEpicDeliveryDto(date, "Marta Ruiz", "Acta firmada", "Sin nombre"),
                null,
            ],
            board.Epics.Select(epic => epic.Delivery));
    }

    [Theory]
    [InlineData("Done", "RecordDelivery")]
    [InlineData("Open", "")]
    [InlineData("Delivered", "RevertDelivery")]
    [InlineData("DeliveredWithConfirmedCharge", "")]
    [InlineData("DeliveredWithVoidedCharge", "RevertDelivery")]
    [InlineData("DeliveredAndPaused", "")]
    [InlineData("DeliveredAndCancelled", "")]
    public async Task TheEpicActionsFollowTheirState(string state, string expected)
    {
        var project = WithDonePhases("Descubrimiento");
        var plans = DeliveryPlans(project);
        var charges = new FakeProjectChargeRepository();
        var milestoneId = plans.DefaultPlan!.Milestones[0].Id;
        var amounts = new ProjectChargeAmounts(100m, 100m, 0m, 19m);
        if (state == "Open")
        {
            project.MoveStory(project.Stories[0].Id, StoryColumn.InProgress, false, MemberId, DeliveredAt);
        }
        else if (state != "Done")
        {
            Deliver(project, project.Epics[0]);
        }

        if (state == "DeliveredWithConfirmedCharge")
        {
            charges.Add(ProjectCharge.Mark(
                Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Entrega", "COP", amounts, milestoneId, null, DeliveredAt, null));
        }
        else if (state == "DeliveredWithVoidedCharge")
        {
            charges.Add(ProjectCharge.BornVoided(
                Tenant, project.Id, 1, "Entrega", "COP", amounts, milestoneId, null, "No se cobra", DeliveredAt));
        }
        else if (state == "DeliveredAndPaused")
        {
            project.Pause(MemberId, DeliveredAt);
        }
        else if (state == "DeliveredAndCancelled")
        {
            project.Cancel("Sin presupuesto", MemberId, DeliveredAt);
        }

        var board = await DeliveryBoardAsync(project, plans, charges, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        Assert.Equal(
            expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), Assert.Single(board.Epics).AllowedActions);
    }

    // Spec 2026-12-27 (tarjeta 832): la pantalla no sabe de qué fase nació una historia, así que el tablero dice cuáles detienen cada entrega.
    [Fact]
    public async Task TheBoardSaysWhichStoriesHoldEachDelivery()
    {
        var project = WithDonePhases("Uno", "Dos", "Tres");
        var (one, two, three) = (project.Epics[0], project.Epics[1], project.Epics[2]);
        var moved = project.Stories.Single(story => story.EpicId == one.Id);
        var reopened = project.Stories.Single(story => story.EpicId == three.Id);
        project.MoveStory(moved.Id, StoryColumn.InProgress, false, MemberId, DeliveredAt);
        project.EditStory(moved.Id, null, new StoryEdit(moved.Title, null, two.Id, null, null, []), MemberId, DeliveredAt);
        Deliver(project, three);
        project.MoveStory(reopened.Id, StoryColumn.InProgress, false, MemberId, DeliveredAt);
        var plans = DeliveryPlans(project);
        var empty = project.AddEpic("Vacía", DeliveredAt);
        Task<ProjectBoardDto> ReadAsync(params string[] permissions) =>
            DeliveryBoardAsync(project, plans, new FakeProjectChargeRepository(), permissions);
        ProjectEpicDto Of(ProjectBoardDto board, ProjectEpic epic) => board.Epics.Single(candidate => candidate.Id == epic.Id);

        var held = await ReadAsync(ProjectsPermissions.Read, ProjectsPermissions.Manage);

        Assert.Equal([moved.Id], Of(held, one).DeliveryOpenStoryIds);
        Assert.Equal([moved.Id], Of(held, two).DeliveryOpenStoryIds);
        Assert.DoesNotContain("RecordDelivery", Of(held, one).AllowedActions);
        Assert.DoesNotContain("RecordDelivery", Of(held, two).AllowedActions);
        Assert.Empty(Of(held, three).DeliveryOpenStoryIds);
        // Lista vacía no es «se puede entregar»: sin historias que cuenten tampoco se ofrece.
        Assert.Empty(Of(held, empty).DeliveryOpenStoryIds);
        Assert.DoesNotContain("RecordDelivery", Of(held, empty).AllowedActions);

        var reader = await ReadAsync(ProjectsPermissions.Read);
        project.Pause(MemberId, DeliveredAt);
        var paused = await ReadAsync(ProjectsPermissions.Read, ProjectsPermissions.Manage);
        foreach (var board in new[] { reader, paused })
        {
            Assert.Equal([moved.Id], Of(board, one).DeliveryOpenStoryIds);
            Assert.Equal([moved.Id], Of(board, two).DeliveryOpenStoryIds);
            Assert.All(board.Epics, epic => Assert.Empty(epic.AllowedActions));
        }

        project.Resume(DeliveredAt);
        project.MoveStory(moved.Id, StoryColumn.Done, false, MemberId, DeliveredAt);
        var ready = await ReadAsync(ProjectsPermissions.Read, ProjectsPermissions.Manage);

        foreach (var epic in new[] { one, two })
        {
            Assert.Empty(Of(ready, epic).DeliveryOpenStoryIds);
            Assert.Equal(["RecordDelivery"], Of(ready, epic).AllowedActions);
        }
    }

    [Theory]
    [InlineData(ProjectsPermissions.Read)]
    [InlineData(ProjectsPermissions.Work)]
    public async Task WithoutManageNoEpicActionIsOffered(string permission)
    {
        var project = WithDonePhases("Descubrimiento", "Entrega");
        Deliver(project, project.Epics[0]);

        var board = await DeliveryBoardAsync(project, DeliveryPlans(project), new FakeProjectChargeRepository(), ProjectsPermissions.Read, permission);

        Assert.All(board.Epics, epic => Assert.Empty(epic.AllowedActions));
    }

    // El cobro está en el borde: cuántas veces se le pregunta es el comportamiento (sin N+1 y sin lecturas que no cambian la respuesta).
    [Theory]
    [InlineData("ThreeDelivered", 1)]
    [InlineData("NoneDelivered", 0)]
    [InlineData("WithoutManage", 0)]
    [InlineData("Paused", 0)]
    [InlineData("Cancelled", 0)]
    public async Task TheLiveMilestonesAreAskedOnceAndOnlyWhenNeeded(string state, int calls)
    {
        var project = WithDonePhases("Uno", "Dos", "Tres");
        if (state != "NoneDelivered")
        {
            foreach (var epic in project.Epics.ToList())
            {
                Deliver(project, epic);
            }
        }

        if (state == "Paused")
        {
            project.Pause(MemberId, DeliveredAt);
        }
        else if (state == "Cancelled")
        {
            project.Cancel("Sin presupuesto", MemberId, DeliveredAt);
        }

        var charges = new FakeProjectChargeRepository();
        var permission = state == "WithoutManage" ? ProjectsPermissions.Work : ProjectsPermissions.Manage;

        await DeliveryBoardAsync(project, DeliveryPlans(project), charges, ProjectsPermissions.Read, permission);

        Assert.Equal(calls, charges.LiveMilestoneCalls);
    }

    private static ProjectsBillingMilestone Milestone(string name, ProjectMilestoneTrigger trigger, Guid? phaseId = null) => new(
        Guid.CreateVersion7(), name, trigger, phaseId, null, null, new ProjectsBillingAmounts(100m, 100m, 0m, 19m, null));

    private static FakeProjectsBillingPlanSource PlanOf(params ProjectsBillingMilestone[] milestones) => new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "COP", false, [.. milestones], null, [], null, null, 0),
    };

    private static ProjectCharge Confirmed(Project project, Guid milestoneId) => ProjectCharge.Mark(
        Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Entrega", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 19m),
        milestoneId, null, DeliveredAt, null);

    // Spec 2026-12-27 (tarjeta 859): el diálogo «Registrar entrega» nombra lo que quedará cobrable, sin projects.billing.manage. El contador
    // protege que se pregunte una sola vez y sólo cuando cambia la respuesta.
    [Theory]
    [InlineData("Uncharged", "Entrega de Descubrimiento", 1)]
    [InlineData("Confirmed", "", 1)]
    [InlineData("VoidedAfterMarked", "Entrega de Descubrimiento", 1)]
    [InlineData("VoidedWithoutCharging", "", 1)]
    [InlineData("StoryOpen", "", 0)]
    [InlineData("Delivered", "", 0)]
    [InlineData("Paused", "", 0)]
    [InlineData("Cancelled", "", 0)]
    [InlineData("WithoutManage", "", 0)]
    [InlineData("WithoutADeliveryMilestone", "", 0)]
    public async Task TheBoardNamesWhatDeliveringThePhaseWouldCharge(string state, string expected, int calls)
    {
        var project = WithDonePhases("Descubrimiento");
        var milestone = state == "WithoutADeliveryMilestone"
            ? Milestone("Anticipo", ProjectMilestoneTrigger.Approval)
            : Milestone("Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, project.Epics[0].SourcePhaseId);
        var charges = new FakeProjectChargeRepository();
        switch (state)
        {
            case "Confirmed":
                charges.Add(Confirmed(project, milestone.Id));
                break;
            case "VoidedAfterMarked":
                var charge = Confirmed(project, milestone.Id);
                charge.Void("Se marcó por error", InvoiceGates.Of(), DeliveredAt.AddMinutes(1));
                charges.Add(charge);
                break;
            case "VoidedWithoutCharging":
                charges.Add(ProjectCharge.BornVoided(
                    Tenant, project.Id, 1, "Entrega", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 19m), milestone.Id, null,
                    "No se cobra", DeliveredAt));
                break;
            case "StoryOpen":
                project.MoveStory(project.Stories[0].Id, StoryColumn.InProgress, false, MemberId, DeliveredAt);
                break;
            case "Delivered":
                Deliver(project, project.Epics[0]);
                break;
            case "Paused":
                project.Pause(MemberId, DeliveredAt);
                break;
            case "Cancelled":
                project.Cancel("Sin presupuesto", MemberId, DeliveredAt);
                break;
        }

        var permission = state == "WithoutManage" ? ProjectsPermissions.Work : ProjectsPermissions.Manage;

        var board = await DeliveryBoardAsync(project, PlanOf(milestone), charges, ProjectsPermissions.Read, permission);

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), Assert.Single(board.Epics).DeliveryMilestones);
        Assert.Equal(calls, charges.LatestOfMilestonesCalls);
    }

    [Fact]
    public async Task APhaseWithSeveralMilestonesNamesTheOnesLeftToCharge()
    {
        var project = WithDonePhases("Descubrimiento");
        var phaseId = project.Epics[0].SourcePhaseId;
        var first = Milestone("Primera parte", ProjectMilestoneTrigger.PhaseDelivery, phaseId);
        var plans = PlanOf(first, Milestone("Segunda parte", ProjectMilestoneTrigger.PhaseDelivery, phaseId));
        var charges = new FakeProjectChargeRepository();
        async Task<IReadOnlyList<string>> NamedAsync() => Assert.Single(
            (await DeliveryBoardAsync(project, plans, charges, ProjectsPermissions.Read, ProjectsPermissions.Manage)).Epics)
            .DeliveryMilestones;

        Assert.Equal(["Primera parte", "Segunda parte"], await NamedAsync());

        charges.Add(Confirmed(project, first.Id));

        Assert.Equal(["Segunda parte"], await NamedAsync());
    }

    [Fact]
    public async Task ClosingAndEveryDeliveryAreAskedTogether()
    {
        var project = WithDonePhases("Uno", "Dos", "Tres");
        var plans = PlanOf(
            [
                .. project.Epics.Select(epic =>
                    Milestone($"Entrega de {epic.Name}", ProjectMilestoneTrigger.PhaseDelivery, epic.SourcePhaseId)),
                Milestone("Saldo final", ProjectMilestoneTrigger.Closing),
            ]);
        var charges = new FakeProjectChargeRepository();

        var board = await DeliveryBoardAsync(project, plans, charges, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        Assert.Equal(
            ["Entrega de Uno", "Entrega de Dos", "Entrega de Tres"],
            board.Epics.SelectMany(epic => epic.DeliveryMilestones));
        Assert.All(board.Epics, epic => Assert.Equal([$"Entrega de {epic.Name}"], epic.DeliveryMilestones));
        Assert.Equal(["Saldo final"], board.ClosingMilestones);
        Assert.Equal(1, charges.LatestOfMilestonesCalls);

        project.Pause(MemberId, DeliveredAt);
        var paused = await DeliveryBoardAsync(project, plans, charges, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        Assert.All(paused.Epics, epic => Assert.Empty(epic.DeliveryMilestones));
        Assert.Equal(["Saldo final"], paused.ClosingMilestones);
    }

    [Fact]
    public async Task AnEpicWithoutAQuotedPhaseNamesNoMilestone()
    {
        var project = WithDonePhases();
        var epic = project.AddEpic("Extra", DeliveredAt);
        var story = project.AddStory("Ajuste", epic.Id, Guid.CreateVersion7(), MemberId, DeliveredAt);
        project.MoveStory(story.Id, StoryColumn.Done, false, MemberId, DeliveredAt);
        var plans = PlanOf(Milestone("Entrega sin fase", ProjectMilestoneTrigger.PhaseDelivery));

        var board = await DeliveryBoardAsync(
            project, plans, new FakeProjectChargeRepository(), ProjectsPermissions.Read, ProjectsPermissions.Manage);

        var shown = Assert.Single(board.Epics);
        Assert.Equal(["RecordDelivery"], shown.AllowedActions);
        Assert.Empty(shown.DeliveryMilestones);
    }
}
