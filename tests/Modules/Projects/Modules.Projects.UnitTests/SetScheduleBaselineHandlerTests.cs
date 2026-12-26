using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 788), paso 4: fijar la línea base por su caso de uso. Los puertos hacia otros módulos son dobles.</summary>
public sealed class SetScheduleBaselineHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid OtherMemberId = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextDay = new(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectAddedMilestoneRepository _addedMilestones = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsWorkCalendar _calendar = new();
    private readonly FakeTenantClock _clock = new(Noon);
    private Guid _subjectId;

    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", false, [], null, [], null, null, 0),
    };

    private Project Quoted()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0006", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Diseño", false, true, [new QuotedItem(Guid.CreateVersion7(), "Uno", null, null, [])])],
                [],
                string.Empty,
                string.Empty),
            null,
            Noon);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private static DateOnly March(int day) => new(2027, 3, day);

    private static void Schedule(Project project) =>
        project.RescheduleStories([new StoryScheduleChange(project.Stories[0].Id, March(1), March(5))], MemberId, Noon);

    private static SetScheduleBaselineCommand Command(Project project) => new(Tenant, project.Id, project.Version);

    private Task<ProjectScheduleDto> HandleAsync(
        SetScheduleBaselineCommand command,
        Guid? memberId = null,
        bool withMembership = true,
        string[]? permissions = null,
        DateTimeOffset? now = null)
    {
        var context = new FakeExecutionContext(Tenant, permissions ?? [ProjectsPermissions.Manage]);
        _subjectId = context.SubjectId;
        var handler = new SetScheduleBaselineHandler(
            context,
            new FakeTenantModules(),
            new FakeClock(now ?? Noon),
            _projects,
            _unitOfWork,
            _audit,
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
    public async Task SettingItReturnsTheScheduleAndAuditsIt()
    {
        var project = Quoted();
        Schedule(project);
        _members.Names[MemberId] = "Lina Líder";
        var version = project.Version;

        var schedule = await HandleAsync(Command(project));

        Assert.Equal(version + 1, schedule.Version);
        Assert.Equal(new ProjectScheduleBaselineDto(Noon, "Lina Líder", March(5)), schedule.Baseline);
        Assert.Equal(0, schedule.DelayBusinessDays);
        Assert.Equal(0, Assert.Single(schedule.Stories).DelayBusinessDays);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(
            (Tenant, "projects.project.baseline_set", "project", project.Id.ToString(), "success"), Assert.Single(_audit.Entries));
        Assert.Equal(_subjectId, Assert.Single(_audit.Actors));
        Assert.Equal(["baseline"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(schedule.Baseline?.SetAt, Assert.Single(_audit.OccurredAt));
    }

    [Fact]
    public async Task ReplacingItLeavesAnotherAuditEntry()
    {
        var project = Quoted();
        Schedule(project);
        _members.Names[OtherMemberId] = "Ada Asesora";
        await HandleAsync(Command(project));
        var first = _subjectId;

        var schedule = await HandleAsync(Command(project), memberId: OtherMemberId, now: NextDay);

        Assert.Equal(new ProjectScheduleBaselineDto(NextDay, "Ada Asesora", March(5)), schedule.Baseline);
        Assert.Equal(2, _unitOfWork.Saves);
        Assert.Equal(["projects.project.baseline_set", "projects.project.baseline_set"], _audit.Entries.Select(entry => entry.Action));
        Assert.Equal([first, _subjectId], _audit.Actors);
    }

    [Fact]
    public async Task NothingScheduledSavesNothing()
    {
        var project = Quoted();

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => HandleAsync(Command(project)));

        Assert.Equal("projects.schedule.nothing_scheduled", exception.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var project = Quoted();
        var unknown = Guid.CreateVersion7();
        var command = Command(project);

        var noPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(command, permissions: []));
        var onlyWork = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command, permissions: [ProjectsPermissions.Work]));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command with { TenantId = Guid.CreateVersion7() }));
        var noMembership = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => HandleAsync(command with { ProjectId = unknown }, withMembership: false));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => HandleAsync(command with { ProjectId = unknown }));
        var nothing = await Assert.ThrowsAsync<ProjectsDomainException>(() => HandleAsync(command));
        project.Pause(MemberId, Noon);
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => HandleAsync(command with { ExpectedVersion = project.Version - 1 }));
        // Pausado y sin nada programado: manda la pausa.
        var paused = await Assert.ThrowsAsync<ProjectsDomainException>(() => HandleAsync(Command(project)));

        Assert.Equal("authorization.denied", noPermission.Code);
        Assert.Equal("authorization.denied", onlyWork.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Equal("authorization.denied", noMembership.Code);
        Assert.Equal("projects.project.not_found", missing.Code);
        Assert.Equal("projects.schedule.nothing_scheduled", nothing.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.project.paused", paused.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }
}
