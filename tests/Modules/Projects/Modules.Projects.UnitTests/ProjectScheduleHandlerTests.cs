using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 782): la lectura del cronograma por su caso de uso. Los puertos hacia otros módulos son dobles.</summary>
public sealed class ProjectScheduleHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid UnnamedMemberId = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectAddedMilestoneRepository _addedMilestones = new();
    private FakeProjectsBillingPlanSource _plans = PlansWith();
    private FakeProjectsWorkCalendar _calendar = new();
    private FakeTenantClock _clock = new(Noon);

    private static FakeProjectsBillingPlanSource PlansWith(params ProjectsBillingMilestone[] milestones) => new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, milestones, null, [], null, null),
    };

    private static ProjectsBillingMilestone Milestone(string name, ProjectMilestoneTrigger trigger, DateOnly? date) =>
        new(Guid.CreateVersion7(), name, trigger, null, date, 20m, new ProjectsBillingAmounts(100m, 100m, 0m, 19m, null));

    private static QuotedItem Item(string text, params QuotedEstimate[] estimates) =>
        new(Guid.CreateVersion7(), text, null, null, estimates);

    /// <summary>Una épica («Diseño») con una historia por ítem.</summary>
    private Project Quoted(params QuotedItem[] items)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true, items)], [], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    private static void Schedule(Project project, int story, DateOnly? startDate, DateOnly? dueDate, Guid? assignee = null)
    {
        var target = project.Stories[story];
        project.EditStory(
            target.Id,
            assignee,
            new StoryEdit(target.Title, null, target.EpicId, startDate, dueDate, []),
            MemberId,
            DateTimeOffset.UtcNow);
    }

    private static DateOnly December(int day) => new(2026, 12, day);

    private static DateOnly March(int day) => new(2027, 3, day);

    private Task<ProjectScheduleDto> ReadAsync(Project project, params string[] permissions) =>
        HandleAsync(new GetProjectScheduleQuery(Tenant, project.Id), permissions);

    private Task<ProjectScheduleDto> HandleAsync(GetProjectScheduleQuery query, params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.Read] : permissions);
        var handler = new GetProjectScheduleHandler(
            context,
            new FakeTenantModules(),
            _projects,
            new ProjectScheduleComposer(
                context,
                _members,
                new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _addedMilestones),
                _clock,
                _calendar));
        return handler.HandleAsync(query, CancellationToken.None);
    }

    [Fact]
    public async Task StoriesKeepTheDatesTheyHave()
    {
        var project = Quoted(
            Item("Uno", new QuotedEstimate(Guid.CreateVersion7(), 8m)), Item("Dos"), Item("Tres"));
        project.AddStory("Cuatro", null, Guid.CreateVersion7(), MemberId, DateTimeOffset.UtcNow);
        Schedule(project, 0, December(14), null, MemberId);
        Schedule(project, 1, null, December(18), UnnamedMemberId);
        Schedule(project, 3, December(2), December(29));
        _members.Names[MemberId] = "Lina Líder";
        var epicId = project.Epics[0].Id;

        var schedule = await ReadAsync(project);

        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-4"], schedule.Stories.Select(story => story.Key));
        Assert.Equal(["Uno", "Dos", "Tres", "Cuatro"], schedule.Stories.Select(story => story.Title));
        Assert.Equal([December(14), null, null, December(2)], schedule.Stories.Select(story => story.StartDate));
        Assert.Equal([null, December(18), null, December(29)], schedule.Stories.Select(story => story.DueDate));
        Assert.Equal([epicId, epicId, epicId, null], schedule.Stories.Select(story => story.EpicId));
        Assert.Equal(["Lina Líder", null, null, null], schedule.Stories.Select(story => story.AssigneeName));
        Assert.All(schedule.Stories, story => Assert.Equal("ToDo", story.Column));
        Assert.Equal(480, schedule.Stories[0].EstimatedMinutes);
        Assert.Null(schedule.Stories[3].EstimatedMinutes);
        Assert.Equal(project.Stories[0].Id, schedule.Stories[0].Id);
        Assert.Equal(project.Version, schedule.Version);
        // La historia sin épica también cuenta en el rango del proyecto.
        Assert.Equal(December(2), schedule.StartsOn);
        Assert.Equal(December(29), schedule.EndsOn);
    }

    [Fact]
    public async Task EpicsTakeTheirDatesAndProgressFromTheirStories()
    {
        var project = Quoted(Item("Uno"), Item("Dos"));
        var empty = project.AddEpic("Vacía", DateTimeOffset.UtcNow);
        Schedule(project, 0, December(14), null);
        Schedule(project, 1, null, December(18));
        project.MoveStory(project.Stories[1].Id, StoryColumn.Done, false, MemberId, DateTimeOffset.UtcNow);

        var schedule = await ReadAsync(project);

        Assert.Equal(
            [
                new ProjectScheduleEpicDto(project.Epics[0].Id, "Diseño", December(14), December(18), 1, 2),
                new ProjectScheduleEpicDto(empty.Id, "Vacía", null, null, 0, 0),
            ],
            schedule.Epics);
    }

    [Fact]
    public async Task OnlyDateMilestonesAreListedByDate()
    {
        var closing = Milestone("Cierre", ProjectMilestoneTrigger.Date, new DateOnly(2027, 3, 31));
        var half = Milestone("Mitad", ProjectMilestoneTrigger.Date, new DateOnly(2027, 2, 15));
        _plans = PlansWith(
            Milestone("Anticipo", ProjectMilestoneTrigger.Approval, null),
            closing,
            Milestone("Entrega", ProjectMilestoneTrigger.PhaseDelivery, null),
            Milestone("Final", ProjectMilestoneTrigger.Closing, null),
            half);
        var project = Quoted(Item("Uno"));
        Schedule(project, 0, null, December(1));
        var blank = Project.CreateBlank(Tenant, "En blanco", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(blank);

        var schedule = await ReadAsync(project);
        var blankSchedule = await ReadAsync(blank);

        Assert.Equal(
            [
                new ProjectScheduleMilestoneDto(half.Id, "Mitad", new DateOnly(2027, 2, 15)),
                new ProjectScheduleMilestoneDto(closing.Id, "Cierre", new DateOnly(2027, 3, 31)),
            ],
            schedule.Milestones);
        Assert.Equal(December(1), schedule.StartsOn);
        Assert.Equal(new DateOnly(2027, 3, 31), schedule.EndsOn);
        Assert.Empty(blankSchedule.Milestones);
    }

    [Fact]
    public async Task AProjectWithoutDatesHasNoRangeAndDoesNotReadTheCalendar()
    {
        var project = Quoted(Item("Uno"));

        var schedule = await ReadAsync(project);

        Assert.Null(schedule.StartsOn);
        Assert.Null(schedule.EndsOn);
        Assert.Empty(schedule.NonWorkingDays);
        Assert.Empty(_calendar.Calls);
    }

    [Fact]
    public async Task TheCalendarIsAskedForTheWindowOnce()
    {
        _calendar = new FakeProjectsWorkCalendar { Days = [December(6), December(8)] };
        var project = Quoted(Item("Uno"));
        Schedule(project, 0, December(1), new DateOnly(2027, 1, 31));

        var schedule = await ReadAsync(project);

        Assert.Equal((Tenant, new DateOnly(2026, 10, 2), new DateOnly(2027, 4, 1)), Assert.Single(_calendar.Calls));
        Assert.Equal([December(6), December(8)], schedule.NonWorkingDays);
    }

    // 2026-12-20 04:30 UTC es todavía el 19 en Bogotá: el día lo pone la zona de la empresa, no UTC.
    [Theory]
    [InlineData("America/Bogota", 19, false)]
    [InlineData("UTC", 20, true)]
    public async Task TodayAndOverdueUseTheDayOfTheTenant(string timeZone, int today, bool overdue)
    {
        _clock = new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 4, 30, 0, TimeSpan.Zero), timeZone);
        var project = Quoted(Item("Uno"));
        Schedule(project, 0, null, December(19));

        var schedule = await ReadAsync(project);

        Assert.Equal(December(today), schedule.Today);
        Assert.Equal(overdue, Assert.Single(schedule.Stories).Overdue);
    }

    [Fact]
    public async Task EditScheduleNeedsManageAndAnActiveProject()
    {
        var project = Quoted(Item("Uno"));

        var manager = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var worker = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work);
        var context = new FakeExecutionContext(
            Tenant, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.Manage);
        var board = await new GetProjectHandler(context, new FakeTenantModules(), _projects, TestBoardComposer.Create(context, _members))
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
        var composer = new ProjectStoryDetailComposer(
            context, _projects, _members, new FakeServiceTypeRepository(), new FakeProjectStoryTimeProbe());
        var detail = await new GetProjectStoryHandler(context, new FakeTenantModules(), _projects, composer)
            .HandleAsync(new GetProjectStoryQuery(Tenant, project.Id, project.Stories[0].Id), CancellationToken.None);
        project.Pause(MemberId, DateTimeOffset.UtcNow);
        var paused = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        Assert.Equal(["EditSchedule"], manager.AllowedActions);
        Assert.Empty(worker.AllowedActions);
        Assert.Empty(paused.AllowedActions);
        Assert.DoesNotContain("EditSchedule", board.AllowedActions);
        Assert.Contains("EditStory", detail.Story.AllowedActions);
        Assert.DoesNotContain("EditSchedule", detail.Story.AllowedActions);
    }

    [Fact]
    public async Task AnotherTenantIsDeniedAndAnUnknownProjectIsNotFound()
    {
        var project = Quoted(Item("Uno"));

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(new GetProjectScheduleQuery(Guid.CreateVersion7(), project.Id)));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => HandleAsync(new GetProjectScheduleQuery(Tenant, Guid.CreateVersion7())));

        Assert.Equal("authorization.denied", denied.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
    }

    // Spec 2026-12-25 (tarjeta 786): la lista va por número de historia y el choque lo dice el backend, que cuenta las hechas y las fechas sueltas.
    [Fact]
    public async Task TheStoriesShowTheirDependenciesAndConflicts()
    {
        var project = Quoted(Item("Uno"), Item("Dos"), Item("Tres"));
        var (first, second, third) = (project.Stories[0].Id, project.Stories[1].Id, project.Stories[2].Id);
        Schedule(project, 0, March(1), March(5));
        Schedule(project, 1, March(5), March(8));
        Schedule(project, 2, March(9), March(10));
        project.SetStoryDependencies(second, [first], MemberId, DateTimeOffset.UtcNow);
        project.SetStoryDependencies(third, [second, first], MemberId, DateTimeOffset.UtcNow);

        var schedule = await ReadAsync(project);
        project.MoveStory(first, StoryColumn.Done, false, MemberId, DateTimeOffset.UtcNow);
        var withTheFirstDone = await ReadAsync(project);

        Assert.Collection(
            schedule.Stories.Select(story => story.DependsOnStoryIds),
            ids => Assert.Empty(ids),
            ids => Assert.Equal([first], ids),
            ids => Assert.Equal([first, second], ids));
        Assert.Equal([false, true, false], schedule.Stories.Select(story => story.DependencyConflict));
        Assert.Equal([false, false, false], withTheFirstDone.Stories.Select(story => story.DependencyConflict));
    }

    // De caracterización: ninguna lectura se repite por historia, por épica ni por día.
    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task TheScheduleAsksTheSameNumberOfQueriesForAnySize(int stories)
    {
        var project = Quoted([.. Enumerable.Range(1, stories).Select(number => Item($"Historia {number}"))]);
        for (var story = 0; story < stories; story++)
        {
            Schedule(project, story, December(1), December(19), MemberId);
        }

        var schedule = await ReadAsync(project);

        Assert.Equal(stories, schedule.Stories.Count);
        Assert.Equal(1, _projects.FindCalls);
        Assert.Equal(1, _members.NameCalls);
        Assert.Equal(1, _plans.FindCalls);
        Assert.Single(_addedMilestones.Calls);
        Assert.Equal(1, _clock.Calls);
        Assert.Single(_calendar.Calls);
    }
}
