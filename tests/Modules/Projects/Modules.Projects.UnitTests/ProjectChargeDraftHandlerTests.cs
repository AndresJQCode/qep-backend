using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary><c>POST …/charges/drafts</c> (spec 2026-12-23, tarjeta 650): el orden de los errores, el período y lo que queda reclamado. El candado y
/// la carrera se prueban contra Postgres (<c>ProjectChargeDraftsApiTests</c>).</summary>
public sealed class ProjectChargeDraftHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c11");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();

    private CreateProjectChargeDraftHandler Handler(params string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        var members = new FakeProjectsMemberDirectory();
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());
        var companies = new FakeProjectsCompanyLookup();
        var reader = TestChargeComposer.DraftReader(_entries, _plans, companies, _settings, _charges);
        var preInvoices = TestChargeComposer.PreInvoices(_settings, audit: _audit, context: context);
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
                new FakeProjectChargeEventPublisher(), new FakeProjectBillingCutMarks(), new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
                composer, preInvoices, TestChargeComposer.Gates(_settings),
                TestChargeComposer.PurchaseOrders(_charges, context)),
            new ProjectChargeDetailComposer(_charges, composer, reader, planReader, _settings, companies, members, new FakeTenantClock(Now)),
            new CreateProjectChargeDraftValidator());
    }

    private async Task<ProjectChargeDto> CreateAsync(Project project, DateOnly? through) =>
        (await Handler(ProjectsPermissions.BillingManage).HandleAsync(
            new CreateProjectChargeDraftCommand(Tenant, project.Id, new CreateProjectChargeDraftRequest(through)), CancellationToken.None)).Charge;

    private Project Quoted(ProjectBillingMode mode = ProjectBillingMode.Executed, bool withIssuer = true, int? cutDay = 15)
    {
        var project = Project.CreateFromQuotation(
            Tenant, "Portal", MemberId, new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [new QuotedItem(Guid.CreateVersion7(), "Talleres", null, null, [])])],
                [], string.Empty, string.Empty),
            null, Now);
        project.PullActivity();
        _projects.Add(project);
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            mode, "COP", false, [], null, [], cutDay, withIssuer ? new ProjectsBillingIssuer(Company, null, null, "COP", "CO", true) : null, 0);
        return project;
    }

    private TimeEntry Logged(Project project, DateOnly date)
    {
        var entry = project.LogTime(project.Stories[0].Id, MemberId, new TimeEntryValues(date, 60, null), Today, Now);
        _entries.Stored.Add(entry);
        return entry;
    }

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var fixedProject = Quoted(ProjectBillingMode.Fixed, withIssuer: false);
        var missing = new CreateProjectChargeDraftCommand(Tenant, Guid.CreateVersion7(), new CreateProjectChargeDraftRequest(null));

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Handler(ProjectsPermissions.Manage).HandleAsync(missing, CancellationToken.None));
        var invalid = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Handler(ProjectsPermissions.BillingManage).HandleAsync(missing, CancellationToken.None));
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => Handler(ProjectsPermissions.BillingManage).HandleAsync(
                missing with { Request = new CreateProjectChargeDraftRequest(Today) }, CancellationToken.None));
        var mode = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateAsync(fixedProject, Today.AddDays(1)));
        var executed = Quoted(withIssuer: false);
        var future = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateAsync(executed, Today.AddDays(1)));
        var company = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateAsync(executed, Today));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("Through", Assert.Single(invalid.Errors).PropertyName);
        Assert.Equal("projects.project.not_found", notFound.Code);
        Assert.Equal("projects.charge.mode_invalid", mode.Code);
        Assert.Equal("validation.failed", future.Code);
        Assert.Equal(["Through"], future.FieldErrors!.Keys);
        Assert.Equal("projects.charge.company_required", company.Code);
        Assert.Empty(_charges.Stored);
    }

    [Fact]
    public async Task ADateBeforeTheYear2000IsAValidationError()
    {
        var project = Quoted();

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => CreateAsync(project, new DateOnly(1, 1, 1)));

        Assert.Equal("Through", Assert.Single(error.Errors).PropertyName);
    }

    [Fact]
    public async Task ABlankProjectWithoutACompanyCannotDraft()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", Now);
        _projects.Add(project);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateAsync(project, Today));

        Assert.Equal("projects.charge.company_required", error.Code);
    }

    [Fact]
    public async Task AnOpenDraftIs409WithItsIdAndNothingToBillIs422()
    {
        var project = Quoted();

        var nothing = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateAsync(project, Today));
        Logged(project, new DateOnly(2026, 12, 20));
        var draft = await CreateAsync(project, Today);
        Logged(project, new DateOnly(2026, 12, 21));
        var open = await Assert.ThrowsAsync<ProjectChargeDraftOpenException>(() => CreateAsync(project, Today));

        Assert.Equal("projects.charge.nothing_to_bill", nothing.Code);
        Assert.Equal("projects.charge.draft_open", open.Code);
        Assert.Equal(draft.Id, open.ProblemExtensions["chargeId"]);
        Assert.Single(_charges.Stored);
    }

    [Fact]
    public async Task OnlyUnpriceableHoursStillMakeADraft()
    {
        var project = Quoted();
        var entry = Logged(project, new DateOnly(2026, 12, 1));
        var later = Logged(project, new DateOnly(2026, 12, 22));

        var draft = await CreateAsync(project, new DateOnly(2026, 12, 21));

        Assert.Equal(("Executed", "Draft", "Horas trabajadas"), (draft.Kind, draft.Status, draft.Concept));
        Assert.Equal(draft.Id, entry.ChargeId);
        Assert.Equal(2, entry.Version);
        // Lo posterior a `through` queda sin cobrar para el siguiente.
        Assert.Null(later.ChargeId);
    }

    [Fact]
    public async Task ThePeriodStartsTheDayAfterTheLastCut()
    {
        var project = Quoted(cutDay: 15);
        Logged(project, new DateOnly(2026, 12, 1));

        var draft = await CreateAsync(project, Today);

        Assert.Equal((new DateOnly(2026, 12, 16), Today), (draft.PeriodFrom, draft.PeriodTo));
    }

    [Fact]
    public async Task ItLeavesOneAuditEntry()
    {
        var project = Quoted();
        Logged(project, new DateOnly(2026, 12, 1));

        var draft = await CreateAsync(project, Today);

        var audited = Assert.Single(_audit.Entries);
        Assert.Equal(("projects.charge.created", "charge", draft.Id.ToString()), (audited.Action, audited.ResourceType, audited.ResourceId));
        Assert.Equal(1, _unitOfWork.Saves);
    }
}
