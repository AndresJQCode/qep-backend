using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El caso de uso de la rentabilidad (spec 2026-12-23, tarjeta 673): permiso, 404, qué se lee y los nombres. Los dobles son los de
/// borde.</summary>
public sealed class ProjectProfitabilityHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 1, 10);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "COP", false, [], null, [], null, null, 0),
    };
    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectRoleCostRepository _costs = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectAddedMilestoneRepository _addedMilestones = new();

    public ProjectProfitabilityHandlerTests() =>
        _roles.Stored.AddRange(ProjectRoleCatalog.Replace(
            Tenant, [], [new ProjectRoleInput(Developer, "Desarrollo", RoleRates.Of(("COP", 100_000m)), false)], "COP", Now));

    private GetProjectProfitabilityHandler Handler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), _addedMilestones);
        return new GetProjectProfitabilityHandler(
            context, new FakeTenantModules(), _projects, _entries,
            new ProjectMemberRatesLoader(planReader, _roles, _settings, new FakeTenantDefaultCurrency("COP")),
            planReader, _costs, _charges, _members);
    }

    private Task<ProjectProfitabilityDto> GetAsync(Guid projectId, params string[] permissions) =>
        Handler(permissions).HandleAsync(new GetProjectProfitabilityQuery(Tenant, projectId), CancellationToken.None);

    // Un proyecto cotizado con <paramref name="count"/> fases de un ítem, y una persona con una hora en cada una.
    private Project Stored(int count, out List<Guid> memberIds)
    {
        var phases = Enumerable.Range(1, count)
            .Select(index => new QuotedPhase(
                Guid.CreateVersion7(), $"Fase {index}", false, true,
                [new QuotedItem(Guid.CreateVersion7(), "Ítem", null, Guid.CreateVersion7(), [new QuotedEstimate(Developer, 1m)])]))
            .ToList();
        var project = Project.CreateFromQuotation(
            Tenant, "Portal de pacientes", Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(phases, [], string.Empty, string.Empty), null, Now);
        _projects.Add(project);
        _plans.ItemValues = [.. phases.Select(phase => new ProjectsQuotedItemValue(phase.Id, 500_000m))];
        memberIds = [];
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        var team = new List<ProjectTeamAssignment>();
        foreach (var story in project.Stories)
        {
            var member = Guid.CreateVersion7();
            memberIds.Add(member);
            team.Add(new ProjectTeamAssignment(member, Developer));
            _entries.Stored.Add(Log(project, story.Id, member, 60));
        }

        settings.ReplaceTeam(team, Now);
        _settings.Stored.Add(settings);
        return project;
    }

    private static TimeEntry Log(Project project, Guid storyId, Guid memberId, int minutes) =>
        project.LogTime(storyId, memberId, new TimeEntryValues(Day, minutes, null), new DateOnly(2026, 12, 23), Now);

    [Theory]
    [InlineData(ProjectsPermissions.Read)]
    [InlineData(ProjectsPermissions.Manage)]
    public async Task WithoutBillingManageNothingIsRead(string permission)
    {
        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => GetAsync(Guid.CreateVersion7(), permission));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(
            (0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            (_entries.CostedCalls, _projects.FindCalls, _plans.FindCalls, _plans.ItemValueCalls, _addedMilestones.Calls.Count,
                _roles.ListCalls, _settings.FindCalls, _costs.ListCalls, _charges.ListByProjectCalls, _members.NameCalls));
    }

    [Fact]
    public async Task AnUnknownProjectIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => GetAsync(Guid.CreateVersion7()));

        Assert.Equal("projects.project.not_found", error.Code);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task ItAsksTheSameNumberOfQueriesForAnySize(int size)
    {
        var project = Stored(size, out _);

        var dto = await GetAsync(project.Id);

        Assert.Equal(size, dto.ByMember.Count);
        Assert.Equal(
            (1, 1, 1, 1, 1, 1, 1, 1, 1),
            (_entries.CostedCalls, _projects.FindCalls, _plans.FindCalls, _plans.ItemValueCalls, _roles.ListCalls, _settings.FindCalls,
                _costs.ListCalls, _charges.ListByProjectCalls, _members.NameCalls));
    }

    [Fact]
    public async Task TheQuotedValuesAreOnlyReadForAFixedProject()
    {
        var project = Stored(1, out _);
        _plans.Plans[project.QuotationId!.Value] =
            new ProjectsBillingPlan(ProjectBillingMode.Executed, "COP", false, [], null, [], null, null, 0);

        var dto = await GetAsync(project.Id);

        Assert.Equal(0, _plans.ItemValueCalls);
        Assert.Null(dto.Agreed);
        Assert.Equal((decimal?)100_000m, Assert.Single(dto.ByPhase).Value);
    }

    [Fact]
    public async Task TheChargesTravelByName()
    {
        var project = Stored(1, out _);
        _charges.Stored.Add(ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(100_000m, 0m, 100_000m, 0m), Guid.CreateVersion7(), null, Now));
        _charges.Stored.Add(ProjectCharge.StartOutOfScopeDraft(
            Tenant, project.Id, 2, "Fuera del alcance cotizado", "COP", null, Now));

        var charged = await GetAsync(project.Id);
        _charges.Stored.Clear();
        var uncharged = await GetAsync(project.Id);

        Assert.Equal("Milestone", Assert.Single(charged.RevenueCharges).Kind);
        Assert.Equal("Draft", charged.OutOfScope.ChargeStatus);
        Assert.Null(uncharged.OutOfScope.ChargeStatus);
        Assert.Empty(uncharged.RevenueCharges);
    }

    [Fact]
    public async Task AnHourOfAStoryThatIsGoneIsLeftOutOfEverySum()
    {
        var project = Stored(1, out var members);
        var orphan = Log(project, project.Stories[0].Id, members[0], 30);
        typeof(TimeEntry).GetProperty(nameof(TimeEntry.StoryId))!.SetValue(orphan, Guid.CreateVersion7());
        _entries.Stored.Add(orphan);

        var dto = await GetAsync(project.Id);

        Assert.Equal((60, 60, 60), (dto.Minutes, dto.ByPhase.Sum(phase => phase.Minutes), dto.ByMember.Sum(member => member.Minutes)));
    }

    [Fact]
    public async Task MembersComeByNameAndTheOnesWithoutOneAsUnnamed()
    {
        var project = Stored(3, out var members);
        _members.Names[members[0]] = "Zoe";
        _members.Names[members[1]] = "Ana";

        var dto = await GetAsync(project.Id);

        Assert.Equal(["Ana", "Sin nombre", "Zoe"], dto.ByMember.Select(member => member.Name));
        Assert.Equal(("Desarrollo", "COP"), (dto.ByMember[0].RoleName, dto.Currency));
        Assert.All(dto.ByPhase, phase => Assert.Equal("InProgress", phase.Status));
    }
}
