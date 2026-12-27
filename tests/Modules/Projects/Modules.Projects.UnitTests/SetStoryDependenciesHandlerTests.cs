using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), paso 4: guardar las dependencias de una historia por su caso de uso. Los puertos hacia otros módulos
/// son dobles.</summary>
public sealed class SetStoryDependenciesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectAddedMilestoneRepository _addedMilestones = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsWorkCalendar _calendar = new();
    private readonly FakeTenantClock _clock = new(Noon);

    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, [], null, [], null, null, 0),
    };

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

    private static ProjectStory Story(Project project, int number) => project.Stories.Single(story => story.Number == number);

    private Task<ProjectScheduleDto> SaveAsync(Project project, int story, params int[] dependsOn) =>
        HandleAsync(Command(project, story, [.. dependsOn.Select(number => (Guid?)Story(project, number).Id)]));

    private static SetStoryDependenciesCommand Command(Project project, int story, IReadOnlyList<Guid?>? dependsOn) =>
        new(Tenant, project.Id, Story(project, story).Id, project.Version, new SetStoryDependenciesRequest(dependsOn));

    private Task<ProjectScheduleDto> HandleAsync(
        SetStoryDependenciesCommand command, bool withMembership = true, string[]? permissions = null)
    {
        var context = new FakeExecutionContext(Tenant, permissions ?? [ProjectsPermissions.Manage]);
        var handler = new SetStoryDependenciesHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Noon),
            _projects,
            _unitOfWork,
            _audit,
            new SetStoryDependenciesValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(withMembership ? MemberId : null), context),
            new ProjectScheduleComposer(
                context,
                _members,
                new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _addedMilestones),
                _clock,
                _calendar));
        return handler.HandleAsync(command, CancellationToken.None);
    }

    [Fact]
    public async Task SavingReturnsTheScheduleAndAuditsTheStory()
    {
        var project = Quoted(3);
        var (first, second) = (Story(project, 1).Id, Story(project, 2).Id);
        project.RescheduleStories(
            [new StoryScheduleChange(second, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 5))], MemberId, Noon);
        var version = project.Version;

        var schedule = await SaveAsync(project, 2, 1);

        Assert.Equal(version + 1, schedule.Version);
        Assert.Equal([first], schedule.Stories[1].DependsOnStoryIds);
        Assert.Equal(new DateOnly(2027, 3, 1), schedule.Stories[1].StartDate);
        Assert.Equal(new DateOnly(2027, 3, 5), schedule.Stories[1].DueDate);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal([(Tenant, "projects.story.updated", "story", second.ToString(), "success")], _audit.Entries);
        Assert.Equal(["dependsOnStoryIds"], Assert.Single(_audit.ChangedFields));
    }

    [Fact]
    public async Task TheSameListNeitherAuditsNorSaves()
    {
        var project = Quoted(3);
        await SaveAsync(project, 3, 1, 2);
        var version = project.Version;
        _audit.Entries.Clear();

        var schedule = await SaveAsync(project, 3, 2, 1);

        Assert.Equal(version, schedule.Version);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = Quoted(2);
        var unknown = Guid.CreateVersion7();
        var command = Command(project, 1, [Story(project, 2).Id]);
        var cycle = Command(project, 1, [Story(project, 1).Id]);

        var noPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(command, permissions: []));
        var onlyWork = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command, permissions: [ProjectsPermissions.Work]));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command with { TenantId = Guid.CreateVersion7() }));
        await Assert.ThrowsAsync<ValidationException>(() => HandleAsync(
            command with { ProjectId = unknown, Request = new SetStoryDependenciesRequest(null) }));
        var noMembership = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command with { ProjectId = unknown }, withMembership: false));
        var missingProject = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => HandleAsync(command with { ProjectId = unknown }));
        var missingStory = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => HandleAsync(command with { StoryId = unknown }));
        var closed = await Assert.ThrowsAsync<ProjectsDomainException>(() => HandleAsync(cycle));
        project.Pause(MemberId, Noon);
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => HandleAsync(cycle with { ExpectedVersion = project.Version - 1 }));
        var paused = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => HandleAsync(cycle with { ExpectedVersion = project.Version }));

        Assert.Equal("authorization.denied", noPermission.Code);
        Assert.Equal("authorization.denied", onlyWork.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("authorization.denied", noMembership.Code);
        Assert.Equal("projects.project.not_found", missingProject.Code);
        Assert.Equal("projects.story.not_found", missingStory.Code);
        Assert.Equal("projects.schedule.dependency_cycle", closed.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.paused", paused.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }
}
