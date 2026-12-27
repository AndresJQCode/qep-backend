using System.Reflection;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), paso 7: la vista previa del corrimiento por su caso de uso. Los puertos hacia otros módulos son
/// dobles.</summary>
public sealed class PreviewProjectScheduleHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectAddedMilestoneRepository _addedMilestones = new();
    private readonly FakeProjectsWorkCalendar _calendar = new()
    {
        Days = [.. new[] { 6, 7, 13, 14, 20, 21, 22, 27, 28 }.Select(day => new DateOnly(2027, 3, day))],
    };

    private FakeProjectsBillingPlanSource _plans = PlansWith();

    private static FakeProjectsBillingPlanSource PlansWith(params ProjectsBillingMilestone[] milestones) => new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, milestones, null, [], null, null, 0),
    };

    private static DateOnly March(int day) => new(2027, 3, day);

    private Project Quoted(int stories)
    {
        var items = Enumerable.Range(1, stories)
            .Select(number => new QuotedItem(Guid.CreateVersion7(), $"Historia {number}", null, null, []))
            .ToArray();
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true, items)], [], string.Empty, string.Empty),
            null,
            Noon);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private static Guid Id(Project project, int number) => project.Stories.Single(story => story.Number == number).Id;

    private static void Stored(Project project, int number, int start, int due) =>
        project.RescheduleStories(
            [new StoryScheduleChange(Id(project, number), March(start), March(due))], MemberId, Noon);

    private static void Depends(Project project, int story, int on) =>
        project.SetStoryDependencies(Id(project, story), [Id(project, on)], MemberId, Noon);

    /// <summary>HU-1 1 a 3, HU-2 4 a 5 que depende de HU-1, y HU-3 8 a 9 que depende de HU-2.</summary>
    private Project Chain()
    {
        var project = Quoted(3);
        Stored(project, 1, 1, 3);
        Stored(project, 2, 4, 5);
        Stored(project, 3, 8, 9);
        Depends(project, 2, 1);
        Depends(project, 3, 2);
        project.PullActivity();
        return project;
    }

    private static PreviewProjectScheduleQuery Query(Project project, params (int Story, int Start, int Due)[] rows) =>
        new(
            Tenant,
            project.Id,
            new SaveProjectScheduleRequest(
                [.. rows.Select(row => new ProjectScheduleChangeRequest(Id(project, row.Story), March(row.Start), March(row.Due)))]));

    private ProjectScheduleComposer Composer(FakeExecutionContext context) =>
        new(
            context,
            new FakeProjectsMemberDirectory(),
            new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _addedMilestones),
            new FakeTenantClock(Noon),
            _calendar);

    private Task<ProjectSchedulePreviewDto> HandleAsync(PreviewProjectScheduleQuery query, string[]? permissions = null)
    {
        var context = new FakeExecutionContext(Tenant, permissions ?? [ProjectsPermissions.Manage]);
        return new PreviewProjectScheduleHandler(
                context,
                new FakeTenantModules(),
                _projects,
                new SaveProjectScheduleValidator(),
                _calendar,
                Composer(context))
            .HandleAsync(query, CancellationToken.None);
    }

    [Fact]
    public async Task ThePreviewShowsTheChainAndBothEnds()
    {
        var project = Chain();

        var preview = await HandleAsync(Query(project, (1, 1, 5)));

        Assert.Equal(
            [
                new ProjectSchedulePreviewChangeDto(Id(project, 1), March(1), March(5), false),
                new ProjectSchedulePreviewChangeDto(Id(project, 2), March(8), March(9), true),
                new ProjectSchedulePreviewChangeDto(Id(project, 3), March(10), March(11), true),
            ],
            preview.Changes);
        Assert.Empty(preview.Conflicts);
        Assert.Equal(March(11), preview.EndsOn);
        Assert.Equal(March(9), preview.PreviousEndsOn);

        _plans = PlansWith(
            new ProjectsBillingMilestone(
                Guid.CreateVersion7(), "Cierre", ProjectMilestoneTrigger.Date, null, March(31), 20m,
                new ProjectsBillingAmounts(100m, 100m, 0m, 19m, null)));
        var withMilestone = await HandleAsync(Query(project, (1, 1, 5)));

        Assert.Equal(March(31), withMilestone.EndsOn);
        Assert.Equal(March(31), withMilestone.PreviousEndsOn);
    }

    [Fact]
    public async Task AConflictThatStaysIsReported()
    {
        var project = Chain();

        var preview = await HandleAsync(Query(project, (1, 1, 5), (2, 4, 5)));

        Assert.Equal([new ProjectScheduleConflictDto(Id(project, 2), Id(project, 1))], preview.Conflicts);
    }

    [Fact]
    public async Task ThePreviewWritesNothing()
    {
        var project = Chain();
        var version = project.Version;

        await HandleAsync(Query(project, (1, 1, 5)));

        Assert.Equal(version, project.Version);
        Assert.Equal(
            [(March(1), March(3)), (March(4), March(5)), (March(8), March(9))],
            project.Stories.OrderBy(story => story.Number).Select(story => (story.StartDate!.Value, story.DueDate!.Value)));
        Assert.Empty(project.PullActivity());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task TheCalendarIsReadOnceAndOnlyIfSomethingMoves(int dependents)
    {
        var project = Quoted(dependents + 1);
        Stored(project, 1, 1, 3);
        for (var number = 2; number <= dependents + 1; number++)
        {
            Stored(project, number, 4, 5);
            Depends(project, number, 1);
        }

        await HandleAsync(Query(project, (1, 1, 2)));

        Assert.Empty(_calendar.Calls);

        var preview = await HandleAsync(Query(project, (1, 1, 5)));

        Assert.Equal(dependents + 1, preview.Changes.Count);
        Assert.Equal((Tenant, new DateOnly(2022, 3, 5), new DateOnly(2032, 3, 5)), Assert.Single(_calendar.Calls));
    }

    [Fact]
    public async Task ThePreviewCanBeSavedAsIs()
    {
        var project = Chain();
        var preview = await HandleAsync(Query(project, (1, 1, 5)));
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Manage);
        var save = new SaveProjectScheduleHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Noon),
            _projects,
            new FakeProjectsUnitOfWork(),
            new FakeProjectsAuditPublisher(),
            new SaveProjectScheduleValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
            Composer(context));

        var schedule = await save.HandleAsync(
            new SaveProjectScheduleCommand(
                Tenant,
                project.Id,
                project.Version,
                new SaveProjectScheduleRequest(
                    [.. preview.Changes.Select(change =>
                        new ProjectScheduleChangeRequest(change.StoryId, change.StartDate, change.DueDate))])),
            CancellationToken.None);

        Assert.Equal([March(1), March(8), March(10)], schedule.Stories.Select(story => story.StartDate!.Value));
        Assert.Equal([March(5), March(9), March(11)], schedule.Stories.Select(story => story.DueDate!.Value));
        Assert.Equal([false, false, false], schedule.Stories.Select(story => story.DependencyConflict));
    }

    /// <summary>El agregado que deja la carga partida: entre las dos consultas otra petición creó una historia y dejó a HU-2 dependiendo de
    /// ella, así que llega la dependencia sin su historia. Ninguna escritura del dominio lo arma, por eso se quita de la lista privada.</summary>
    private Project ChainWithADependencyWhoseStoryDidNotLoad()
    {
        var project = Quoted(4);
        Stored(project, 1, 1, 3);
        Stored(project, 2, 4, 5);
        Stored(project, 3, 8, 9);
        project.SetStoryDependencies(Id(project, 2), [Id(project, 1), Id(project, 4)], MemberId, Noon);
        Depends(project, 3, 2);
        project.PullActivity();
        var stories = (List<ProjectStory>)typeof(Project)
            .GetField("_stories", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(project)!;
        stories.RemoveAll(story => story.Number == 4);
        return project;
    }

    [Fact]
    public async Task TheScheduleIgnoresADependencyWhoseStoryDidNotLoad()
    {
        var project = ChainWithADependencyWhoseStoryDidNotLoad();
        var context = new FakeExecutionContext(Tenant, ProjectsPermissions.Read);

        var schedule = await Composer(context).ComposeAsync(Tenant, project, CancellationToken.None);

        Assert.Equal([0, 1, 1], schedule.Stories.Select(story => story.DependsOnStoryIds.Count));
        Assert.Equal([Id(project, 1)], schedule.Stories[1].DependsOnStoryIds);
        Assert.Equal([false, false, false], schedule.Stories.Select(story => story.DependencyConflict));
        // Leer no quita la fila: al guardar sigue estando.
        Assert.Equal(2, project.Stories.Single(story => story.Number == 2).Dependencies.Count);
    }

    [Fact]
    public async Task ThePreviewIgnoresADependencyWhoseStoryDidNotLoad()
    {
        var project = ChainWithADependencyWhoseStoryDidNotLoad();

        var preview = await HandleAsync(Query(project, (1, 1, 5)));

        Assert.Equal(
            [
                new ProjectSchedulePreviewChangeDto(Id(project, 1), March(1), March(5), false),
                new ProjectSchedulePreviewChangeDto(Id(project, 2), March(8), March(9), true),
                new ProjectSchedulePreviewChangeDto(Id(project, 3), March(10), March(11), true),
            ],
            preview.Changes);
        Assert.Empty(preview.Conflicts);
    }

    [Fact]
    public async Task APausedProjectStillGetsAPreview()
    {
        var project = Chain();
        project.Pause(MemberId, Noon);

        var preview = await HandleAsync(Query(project, (1, 1, 5)));

        Assert.Equal(3, preview.Changes.Count);
    }

    [Fact]
    public async Task WithoutAnyDateBothEndsAreNull()
    {
        var project = Quoted(1);
        var query = new PreviewProjectScheduleQuery(
            Tenant,
            project.Id,
            new SaveProjectScheduleRequest([new ProjectScheduleChangeRequest(Id(project, 1), null, null)]));

        var preview = await HandleAsync(query);

        Assert.Null(preview.EndsOn);
        Assert.Null(preview.PreviousEndsOn);
    }

    [Fact]
    public async Task TheErrorsComeInOrder()
    {
        var project = Chain();
        var unknown = Guid.CreateVersion7();
        var query = Query(project, (1, 1, 5));

        var noPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(query, permissions: []));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(query with { TenantId = Guid.CreateVersion7() }));
        await Assert.ThrowsAsync<ValidationException>(() => HandleAsync(
            query with { ProjectId = unknown, Request = new SaveProjectScheduleRequest([]) }));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => HandleAsync(query with { ProjectId = unknown }));
        var foreign = await Assert.ThrowsAsync<ProjectsDomainException>(() => HandleAsync(
            query with { Request = new SaveProjectScheduleRequest([new ProjectScheduleChangeRequest(unknown, March(1), null)]) }));

        Assert.Equal("authorization.denied", noPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Equal("validation.failed", foreign.Code);
        Assert.Equal(["Changes[0].StoryId"], foreign.FieldErrors.Keys);
        Assert.Empty(_calendar.Calls);
    }
}
