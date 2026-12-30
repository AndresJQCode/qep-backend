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
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, milestones, null, [], null, null, 0),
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

    // Los no laborables de marzo de 2027 (spec de la 788, §2.3): fines de semana, el festivo del 22 y Semana Santa.
    private static readonly DateOnly[] MarchNonWorking =
    [
        March(6), March(7), March(13), March(14), March(20), March(21), March(22), March(25), March(26), March(27), March(28),
    ];

    /// <summary>HU-1 del 1 al 5, HU-2 del 8 al 12 y HU-3 sin fechas, fijadas como línea base.</summary>
    private Project Baselined()
    {
        _calendar = new FakeProjectsWorkCalendar { Days = MarchNonWorking };
        var project = Quoted(Item("Uno"), Item("Dos"), Item("Tres"));
        Schedule(project, 0, March(1), March(5));
        Schedule(project, 1, March(8), March(12));
        project.SetScheduleBaseline(MemberId, Noon);
        return project;
    }

    private static IEnumerable<int?> DelaysOf(ProjectScheduleDto schedule) => schedule.Stories.Select(story => story.DelayBusinessDays);

    [Fact]
    public async Task WithoutABaselineTheNewFieldsAreNull()
    {
        var project = Quoted(Item("Uno"));
        Schedule(project, 0, March(1), March(5));

        var schedule = await ReadAsync(project);

        Assert.Null(schedule.Baseline);
        Assert.Null(schedule.DelayBusinessDays);
        var story = Assert.Single(schedule.Stories);
        Assert.Null(story.BaselineStartDate);
        Assert.Null(story.BaselineDueDate);
        Assert.Null(story.DelayBusinessDays);
    }

    [Fact]
    public async Task TheDelayIsMeasuredAgainstTheBaseline()
    {
        var project = Baselined();
        Schedule(project, 0, March(1), March(9));
        Schedule(project, 1, March(8), March(11));
        project.AddStory("Cuatro", null, Guid.CreateVersion7(), MemberId, Noon);
        Schedule(project, 3, March(10), March(18));

        var schedule = await ReadAsync(project);

        Assert.Equal([2, -1, null, null], DelaysOf(schedule));
        Assert.Equal(4, schedule.DelayBusinessDays);
        Assert.Equal(March(12), schedule.Baseline?.EndsOn);
        Assert.Equal(Noon, schedule.Baseline?.SetAt);
        Assert.Equal([March(1), March(8), null, null], schedule.Stories.Select(story => story.BaselineStartDate));
        Assert.Equal([March(5), March(12), null, null], schedule.Stories.Select(story => story.BaselineDueDate));
    }

    [Fact]
    public async Task AnEarlierEndIsNegative()
    {
        var project = Baselined();
        Schedule(project, 0, March(1), March(4));
        Schedule(project, 1, March(8), March(10));

        var schedule = await ReadAsync(project);

        Assert.Equal([-1, -2, null], DelaysOf(schedule));
        Assert.Equal(-2, schedule.DelayBusinessDays);
    }

    [Fact]
    public async Task APaymentMilestoneDoesNotHideTheDelay()
    {
        _plans = PlansWith(Milestone("Cierre", ProjectMilestoneTrigger.Date, March(31)));
        var project = Baselined();
        Schedule(project, 1, March(8), March(15));

        var schedule = await ReadAsync(project);

        Assert.Equal(March(31), schedule.EndsOn);
        Assert.Equal(March(12), schedule.Baseline?.EndsOn);
        Assert.Equal(1, schedule.DelayBusinessDays);
    }

    [Fact]
    public async Task TheStoriesCarryTheirAcceptanceCriteriaCounts()
    {
        var project = Quoted(Item("Uno"), Item("Dos"));
        var target = project.Stories[0];
        project.EditStory(
            target.Id,
            null,
            new StoryEdit(
                target.Title,
                null,
                target.EpicId,
                null,
                null,
                [
                    new AcceptanceCriterionInput(null, "Agenda enviada", true),
                    new AcceptanceCriterionInput(null, "Acta firmada", true),
                    new AcceptanceCriterionInput(null, "Alcance revisado", false),
                ]),
            MemberId,
            DateTimeOffset.UtcNow);

        var schedule = await ReadAsync(project);

        Assert.Equal([2, 0], schedule.Stories.Select(story => story.CriteriaDone));
        Assert.Equal([3, 0], schedule.Stories.Select(story => story.CriteriaTotal));
    }

    [Fact]
    public async Task TheStoriesEndLeavesOutThePaymentMilestones()
    {
        _plans = PlansWith(Milestone("Cierre", ProjectMilestoneTrigger.Date, March(31)));
        var project = Quoted(Item("Uno"));
        Schedule(project, 0, March(1), March(5));

        var schedule = await ReadAsync(project);

        Assert.Equal(March(31), schedule.EndsOn);
        Assert.Equal(March(5), schedule.StoriesEndOn);
    }

    [Fact]
    public async Task WithoutDatedStoriesTheStoriesEndIsNullEvenWithMilestones()
    {
        _plans = PlansWith(Milestone("Cierre", ProjectMilestoneTrigger.Date, March(31)));
        var project = Quoted(Item("Uno"));

        var schedule = await ReadAsync(project);

        Assert.Equal(March(31), schedule.EndsOn);
        Assert.Null(schedule.StoriesEndOn);
    }

    [Fact]
    public async Task DoneOverdueAndUndatedStories()
    {
        _clock = new FakeTenantClock(new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero));
        _calendar = new FakeProjectsWorkCalendar { Days = MarchNonWorking };
        var project = Quoted(Item("Uno"), Item("Dos"), Item("Tres"));
        Schedule(project, 0, March(1), March(5));
        Schedule(project, 1, March(8), March(9));
        Schedule(project, 2, March(8), March(12));
        project.SetScheduleBaseline(MemberId, Noon);
        project.MoveStory(project.Stories[1].Id, StoryColumn.Done, false, MemberId, Noon);
        Schedule(project, 2, March(8), null);

        var schedule = await ReadAsync(project);
        Schedule(project, 0, null, null);
        Schedule(project, 1, null, null);
        Schedule(project, 2, null, null);
        var undated = await ReadAsync(project);

        Assert.True(schedule.Stories[0].Overdue);
        Assert.Equal([0, 0, null], DelaysOf(schedule));
        Assert.Equal(March(12), schedule.Stories[2].BaselineDueDate);
        Assert.Null(undated.DelayBusinessDays);
    }

    [Fact]
    public async Task ADateTooFarAwayIsNotMeasured()
    {
        var project = Baselined();
        Schedule(project, 1, March(8), new DateOnly(2099, 3, 12));

        var schedule = await ReadAsync(project);

        Assert.Equal([0, null, null], DelaysOf(schedule));
        Assert.Null(schedule.DelayBusinessDays);
    }

    [Fact]
    public async Task TheCalendarCoversTheBaselineInOneRead()
    {
        var project = Quoted(Item("Uno"));
        Schedule(project, 0, new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 12));
        project.SetScheduleBaseline(MemberId, Noon);
        Schedule(project, 0, December(1), December(18));

        var schedule = await ReadAsync(project);

        Assert.Equal((Tenant, new DateOnly(2026, 4, 11), new DateOnly(2027, 2, 16)), Assert.Single(_calendar.Calls));
        Assert.Equal(December(1), schedule.StartsOn);
        Assert.Equal(December(18), schedule.EndsOn);
    }

    [Fact]
    public async Task WhoSetTheBaselineIsNamed()
    {
        var project = Baselined();
        _members.Names[MemberId] = "Lina Líder";

        var named = await ReadAsync(project);
        var nameCalls = _members.NameCalls;
        _members.Names.Clear();
        var unnamed = await ReadAsync(project);

        Assert.Equal("Lina Líder", named.Baseline?.SetByName);
        Assert.Equal(1, nameCalls);
        Assert.Equal("Sin nombre", unnamed.Baseline?.SetByName);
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
        project.Cancel("Sin presupuesto", MemberId, DateTimeOffset.UtcNow);
        var finished = await ReadAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var finishedDetail = await new GetProjectStoryHandler(context, new FakeTenantModules(), _projects, composer)
            .HandleAsync(new GetProjectStoryQuery(Tenant, project.Id, project.Stories[0].Id), CancellationToken.None);

        Assert.Equal(["EditSchedule", "SetBaseline"], manager.AllowedActions);
        Assert.Empty(finished.AllowedActions);
        Assert.Empty(finishedDetail.Story.AllowedActions);
        Assert.Empty(worker.AllowedActions);
        Assert.Empty(paused.AllowedActions);
        Assert.DoesNotContain("EditSchedule", board.AllowedActions);
        Assert.DoesNotContain("SetBaseline", board.AllowedActions);
        Assert.Contains("EditStory", detail.Story.AllowedActions);
        Assert.DoesNotContain("EditSchedule", detail.Story.AllowedActions);
        Assert.DoesNotContain("SetBaseline", detail.Story.AllowedActions);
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

        project.SetScheduleBaseline(MemberId, Noon);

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
