using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 784), paso 3: guardar varias fechas del cronograma por su caso de uso. Los puertos hacia otros módulos son
/// dobles.</summary>
public sealed class SaveProjectScheduleHandlerTests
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

    private static DateOnly March(int day) => new(2027, 3, day);

    private static ProjectScheduleChangeRequest Change(Project project, int number, DateOnly? startDate, DateOnly? dueDate) =>
        new(Story(project, number).Id, startDate, dueDate);

    private static ProjectStory Story(Project project, int number) => project.Stories.Single(story => story.Number == number);

    private Task<ProjectScheduleDto> SaveAsync(Project project, params ProjectScheduleChangeRequest?[] changes) =>
        HandleAsync(new SaveProjectScheduleCommand(Tenant, project.Id, project.Version, new SaveProjectScheduleRequest(changes)));

    private Task<ProjectScheduleDto> HandleAsync(
        SaveProjectScheduleCommand command, Guid? memberId = null, bool withMembership = true, string[]? permissions = null)
    {
        var context = new FakeExecutionContext(Tenant, permissions ?? [ProjectsPermissions.Manage]);
        var handler = new SaveProjectScheduleHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(Noon),
            _projects,
            _unitOfWork,
            _audit,
            new SaveProjectScheduleValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(withMembership ? memberId ?? MemberId : null), context),
            new ProjectScheduleComposer(
                context,
                _members,
                new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _addedMilestones),
                _clock,
                _calendar));
        return handler.HandleAsync(command, CancellationToken.None);
    }

    [Fact]
    public async Task SavingReturnsTheWholeScheduleWithOneVersionAndAuditsEachStory()
    {
        var project = Quoted(3);
        var version = project.Version;

        var schedule = await SaveAsync(project, Change(project, 1, March(1), March(5)), Change(project, 2, null, March(9)));

        Assert.Equal(version + 1, schedule.Version);
        Assert.Equal(["HU-1", "HU-2", "HU-3"], schedule.Stories.Select(story => story.Key));
        Assert.Equal([March(1), null, null], schedule.Stories.Select(story => story.StartDate));
        Assert.Equal([March(5), March(9), null], schedule.Stories.Select(story => story.DueDate));
        Assert.Equal(["EditSchedule", "SetBaseline"], schedule.AllowedActions);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(
            [
                (Tenant, "projects.story.updated", "story", Story(project, 1).Id.ToString(), "success"),
                (Tenant, "projects.story.updated", "story", Story(project, 2).Id.ToString(), "success"),
            ],
            _audit.Entries);
        Assert.Equal(["startDate", "dueDate"], _audit.ChangedFields[0]);
        Assert.Equal(["dueDate"], _audit.ChangedFields[1]);
    }

    [Fact]
    public async Task AnInvalidChangeSavesNothing()
    {
        var project = Quoted(1);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => SaveAsync(
            project, Change(project, 1, March(1), March(5)), new ProjectScheduleChangeRequest(Guid.CreateVersion7(), March(1), null)));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Changes[1].StoryId"], exception.FieldErrors.Keys);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
        Assert.Null(Story(project, 1).StartDate);
        Assert.Null(Story(project, 1).DueDate);
    }

    [Fact]
    public async Task SavingTheSameDatesNeitherAuditsNorSaves()
    {
        var project = Quoted(1);
        await SaveAsync(project, Change(project, 1, March(1), March(5)));
        var version = project.Version;
        _audit.Entries.Clear();

        var schedule = await SaveAsync(project, Change(project, 1, March(1), March(5)));

        Assert.Equal(version, schedule.Version);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = Quoted(1);
        var unknown = Guid.CreateVersion7();
        var valid = new SaveProjectScheduleRequest([Change(project, 1, March(1), March(5))]);
        var empty = new SaveProjectScheduleRequest([]);
        var command = new SaveProjectScheduleCommand(Tenant, project.Id, project.Version, valid);

        var noPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(command, permissions: []));
        var onlyWork = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command, permissions: [ProjectsPermissions.Work]));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command with { TenantId = Guid.CreateVersion7() }));
        await Assert.ThrowsAsync<ValidationException>(() => HandleAsync(command with { ProjectId = unknown, Request = empty }));
        var noMembership = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command with { ProjectId = unknown }, withMembership: false));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => HandleAsync(command with { ProjectId = unknown }));
        project.Pause(MemberId, Noon);
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => HandleAsync(command with { ExpectedVersion = project.Version - 1 }));
        var paused = await Assert.ThrowsAsync<ProjectsDomainException>(() => HandleAsync(command with
        {
            ExpectedVersion = project.Version,
            Request = new SaveProjectScheduleRequest([new ProjectScheduleChangeRequest(unknown, null, null)]),
        }));

        Assert.Equal("authorization.denied", noPermission.Code);
        Assert.Equal("authorization.denied", onlyWork.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("authorization.denied", noMembership.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.paused", paused.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // De caracterización: ninguna lectura se repite por historia ni por cambio.
    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task ItReadsTheSameNumberOfTimesForAnySize(int stories)
    {
        var project = Quoted(stories);

        var schedule = await SaveAsync(
            project, [.. Enumerable.Range(1, stories).Select(number => Change(project, number, March(1), March(5)))]);

        Assert.Equal(stories, schedule.Stories.Count);
        Assert.Equal(1, _projects.FindCalls);
        Assert.Equal(1, _members.NameCalls);
        Assert.Equal(1, _plans.FindCalls);
        Assert.Equal(1, _clock.Calls);
        Assert.Single(_calendar.Calls);
    }
}
