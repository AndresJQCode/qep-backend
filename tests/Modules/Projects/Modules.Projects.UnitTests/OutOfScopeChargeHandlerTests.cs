using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary><c>POST …/charges/out-of-scope</c> (tarjeta 668): el orden de los errores y lo que audita. El plan de cotización, la empresa, el
/// reloj y la base son dobles de borde; el candado y el filtro de las horas van contra Postgres.</summary>
public sealed class OutOfScopeChargeHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c11");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();

    private CreateOutOfScopeChargeHandler Handler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);
        var members = new FakeProjectsMemberDirectory();
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());
        var companies = new FakeProjectsCompanyLookup();
        var reader = TestChargeComposer.DraftReader(_entries, _plans, companies, _settings, _charges);
        var composer = new ProjectChargeComposer(_charges, members, reader, TestChargeComposer.Gates(_settings));
        return new(
            context,
            new FakeTenantModules(),
            new FakeTenantClock(Now),
            _projects,
            _settings,
            planReader,
            new ProjectChargeWriter(
                new FakeClock(Now), context, _unitOfWork, _charges, _projects, new FakeProjectChargeNumberGenerator(), _entries, _audit,
                new FakeProjectChargeEventPublisher(), new FakeProjectBillingCutMarks(),
                new ProjectsCaller(new FakeMembershipDirectory(MemberId), context), composer,
                TestChargeComposer.PreInvoices(_settings, audit: _audit, context: context), TestChargeComposer.Gates(_settings),
                TestChargeComposer.PurchaseOrders(_charges, context)),
            new ProjectChargeDetailComposer(_charges, composer, reader, planReader, _settings, companies, members, new FakeTenantClock(Now)));
    }

    private Task<ProjectChargeDetailDto> CreateAsync(Project project, params string[] permissions) =>
        Handler(permissions).HandleAsync(new CreateOutOfScopeChargeCommand(Tenant, project.Id), CancellationToken.None);

    private Project Quoted(ProjectBillingMode mode = ProjectBillingMode.Fixed, bool withIssuer = true)
    {
        var project = Project.CreateFromQuotation(
            Tenant, "Portal", MemberId, new ProjectQuotationOrigin(QuotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty), null, Now);
        _projects.Add(project);
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            mode, "COP", false, [], null, [], null, withIssuer ? new ProjectsBillingIssuer(Company, null, null, "COP", "CO", true) : null, 0);
        return project;
    }

    private ProjectStory OutOfScopeStory(Project project)
    {
        var story = project.AddStory("Filtro por sede", null, Guid.CreateVersion7(), MemberId, Now);
        project.PullActivity();
        _entries.OutOfScopeStories.Add(story.Id);
        return story;
    }

    private static async Task<string> CodeOfAsync(Func<Task> action) => (await Assert.ThrowsAnyAsync<Exception>(action)) switch
    {
        ProjectsDomainException domain => domain.Code,
        ResourceNotFoundException notFound => notFound.Code,
        ResourceConflictException conflict => conflict.Code,
        RequestForbiddenException forbidden => forbidden.Code,
        var other => other.GetType().Name,
    };

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var missing = Project.CreateBlank(Tenant, "No guardado", MemberId, Guid.CreateVersion7(), "Cliente", Now);
        var blank = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, Guid.CreateVersion7(), "Cliente", Now);
        _projects.Add(blank);

        Assert.Equal("authorization.denied", await CodeOfAsync(() => CreateAsync(missing, ProjectsPermissions.Manage)));
        Assert.Equal("projects.project.not_found", await CodeOfAsync(() => CreateAsync(missing)));
        Assert.Equal("projects.charge.mode_invalid", await CodeOfAsync(() => CreateAsync(blank)));
        var executed = Quoted(ProjectBillingMode.Executed);
        Assert.Equal("projects.charge.mode_invalid", await CodeOfAsync(() => CreateAsync(executed)));
        var withoutCompany = Quoted(withIssuer: false);
        Assert.Equal("projects.charge.company_required", await CodeOfAsync(() => CreateAsync(withoutCompany)));

        var project = Quoted();
        Assert.Equal("projects.charge.nothing_to_bill", await CodeOfAsync(() => CreateAsync(project)));
        var open = ProjectCharge.StartOutOfScopeDraft(Tenant, project.Id, 1, "Fuera del alcance cotizado", "COP", null, Now);
        _charges.Stored.Add(open);
        var conflict = await Assert.ThrowsAsync<ProjectChargeDraftOpenException>(() => CreateAsync(project));
        Assert.Equal("projects.charge.draft_open", conflict.Code);
        Assert.Equal(open.Id, conflict.ProblemExtensions["chargeId"]);
    }

    [Fact]
    public async Task ItLeavesOneAuditEntry()
    {
        var project = Quoted();
        var story = OutOfScopeStory(project);
        _entries.Stored.Add(project.LogTime(story.Id, MemberId, new TimeEntryValues(Today, 90, null), Today, Now));

        var detail = await CreateAsync(project);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("projects.charge.created", "charge", detail.Charge.Id.ToString()), (entry.Action, entry.ResourceType, entry.ResourceId));
        Assert.Equal(["number", "kind", "status", "concept"], Assert.Single(_audit.ChangedFields));
    }
}
