using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 7: proponer fechas por su caso de uso. Los puertos hacia otros módulos son dobles.</summary>
public sealed class SuggestProjectScheduleHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Role = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Start = new(2026, 12, 24);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsWorkCalendar _calendar = new()
    {
        Days = [new(2026, 12, 25), new(2026, 12, 26), new(2026, 12, 27)],
    };

    private Project Quoted(int stories, decimal hours = 16)
    {
        var items = Enumerable.Range(1, stories)
            .Select(number => new QuotedItem(
                Guid.CreateVersion7(), $"Historia {number}", null, null, [new QuotedEstimate(Role, hours)]))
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

    private static SuggestProjectScheduleQuery Query(Project project, int? hoursPerDay = null) =>
        new(Tenant, project.Id, new SuggestProjectScheduleRequest(Start, hoursPerDay));

    private Task<ProjectScheduleSuggestionDto> HandleAsync(SuggestProjectScheduleQuery query, string[]? permissions = null) =>
        new SuggestProjectScheduleHandler(
                new FakeExecutionContext(Tenant, permissions ?? [ProjectsPermissions.Manage]),
                new FakeTenantModules(),
                _projects,
                new SuggestProjectScheduleValidator(),
                _calendar)
            .HandleAsync(query, CancellationToken.None);

    [Fact]
    public async Task WithoutHoursPerDayItUsesEight()
    {
        var project = Quoted(1);

        var suggestion = await HandleAsync(Query(project));

        var change = Assert.Single(suggestion.Changes);
        Assert.Equal(project.Stories[0].Id, change.StoryId);
        Assert.Equal(Start, change.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 28), change.DueDate);
        Assert.Empty(suggestion.WithoutEstimate);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task TheCalendarIsReadOnceForFiveYears(int stories)
    {
        var project = Quoted(stories);

        var suggestion = await HandleAsync(Query(project));

        Assert.Equal(stories, suggestion.Changes.Count);
        Assert.Equal((Tenant, Start, new DateOnly(2031, 12, 24)), Assert.Single(_calendar.Calls));
    }

    [Fact]
    public async Task WithoutCandidatesTheListsAreEmptyAndTheCalendarIsNotRead()
    {
        var dated = Quoted(1);
        dated.RescheduleStories([new StoryScheduleChange(dated.Stories[0].Id, Start, null)], MemberId, Noon);
        var blank = Project.CreateBlank(Tenant, "En blanco", MemberId, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Noon);
        _projects.Add(blank);

        foreach (var project in new[] { dated, blank })
        {
            var suggestion = await HandleAsync(Query(project));

            Assert.Empty(suggestion.Changes);
            Assert.Empty(suggestion.WithoutEstimate);
            Assert.Empty(suggestion.Conflicts);
        }

        Assert.Empty(_calendar.Calls);
    }

    [Fact]
    public async Task TheConflictsLeftByTheProposalTravel()
    {
        var project = Quoted(2);
        var (undated, dated) = (project.Stories[0].Id, project.Stories[1].Id);
        project.RescheduleStories([new StoryScheduleChange(dated, new DateOnly(2026, 12, 28), null)], MemberId, Noon);
        project.SetStoryDependencies(dated, [undated], MemberId, Noon);

        var suggestion = await HandleAsync(Query(project));

        Assert.Equal([new ProjectScheduleConflictDto(dated, undated)], suggestion.Conflicts);
        Assert.Equal([undated], suggestion.Changes.Select(change => change.StoryId));
    }

    [Fact]
    public async Task APastStartDateIsAccepted()
    {
        var project = Quoted(1, hours: 8);

        // Un lunes de hace años: el proyecto pudo empezar antes de cargar sus fechas.
        var suggestion = await HandleAsync(
            Query(project) with { Request = new SuggestProjectScheduleRequest(new DateOnly(2020, 3, 2), null) });

        var change = Assert.Single(suggestion.Changes);
        Assert.Equal(new DateOnly(2020, 3, 2), change.StartDate);
        Assert.Equal(new DateOnly(2020, 3, 2), change.DueDate);
    }

    [Fact]
    public async Task APausedProjectStillGetsAProposal()
    {
        var project = Quoted(1);
        project.Pause(MemberId, Noon);

        var suggestion = await HandleAsync(Query(project));

        Assert.Single(suggestion.Changes);
    }

    [Fact]
    public async Task TheProposalCanBeSavedAsIs()
    {
        var project = Quoted(2, hours: 8);
        var suggestion = await HandleAsync(Query(project));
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
            new ProjectScheduleComposer(
                context,
                new FakeProjectsMemberDirectory(),
                new ProjectBillingPlanReader(
                    new FakeProjectsBillingPlanSource
                    {
                        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, [], null, [], null, null, 0),
                    },
                    new FakeTenantDefaultCurrency(),
                    new FakeProjectAddedMilestoneRepository()),
                new FakeTenantClock(Noon),
                _calendar));

        var schedule = await save.HandleAsync(
            new SaveProjectScheduleCommand(
                Tenant,
                project.Id,
                project.Version,
                new SaveProjectScheduleRequest(
                    [.. suggestion.Changes.Select(change =>
                        new ProjectScheduleChangeRequest(change.StoryId, change.StartDate, change.DueDate))])),
            CancellationToken.None);

        // Sin responsable y en la misma épica: una tras otra, saltando el 25, 26 y 27.
        Assert.Equal([Start, new DateOnly(2026, 12, 28)], schedule.Stories.Select(story => story.StartDate));
        Assert.Equal([Start, new DateOnly(2026, 12, 28)], schedule.Stories.Select(story => story.DueDate));
        Assert.Empty((await HandleAsync(Query(project))).Changes);
    }

    [Fact]
    public async Task TheErrorsComeInOrder()
    {
        var project = Quoted(1);
        var unknown = Guid.CreateVersion7();
        var query = Query(project);

        var noPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(query, permissions: []));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(query with { TenantId = Guid.CreateVersion7() }));
        await Assert.ThrowsAsync<ValidationException>(() => HandleAsync(
            query with { ProjectId = unknown, Request = new SuggestProjectScheduleRequest(null, null) }));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => HandleAsync(query with { ProjectId = unknown }));

        Assert.Equal("authorization.denied", noPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Empty(_calendar.Calls);
    }
}
