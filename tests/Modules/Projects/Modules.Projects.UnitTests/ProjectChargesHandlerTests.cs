using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 633), pasos 5 y 6: marcar y anular un cobro. El puerto hacia Quotations, el reloj, la auditoría y la
/// base son dobles de borde; los esperados son los literales de la siembra de la 631 (Anticipo 4000000, Entrega de Descubrimiento 5000000,
/// Cierre 1000000, Soporte 500000), no lo que calcula el código.</summary>
public sealed class ProjectChargesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid ClosingId = Guid.Parse("01900000-0000-7000-8000-000000000b03");
    private static readonly Guid MarchCutId = Guid.Parse("01900000-0000-7000-8000-000000000b04");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectChargeNumberGenerator _numbers = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectChargeElectronicInvoices _electronic = new();
    private readonly FakeProjectChargeEventPublisher _events = new();
    private readonly FakeProjectBillingCutMarks _cutMarks = new();

    public ProjectChargesHandlerTests() => _members.Names[MemberId] = "Lina Líder";

    private static readonly string[] BillingOnly = [ProjectsPermissions.BillingManage];

    private static FakeExecutionContext Context(Guid? tenant = null, params string[] permissions) =>
        new(tenant ?? Tenant, permissions.Length == 0 ? BillingOnly : permissions);

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _projects,
        _numbers,
        _entries,
        _audit,
        _events,
        _cutMarks,
        new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
        TestChargeComposer.Create(_charges, _members, plans: _plans, electronic: _electronic),
        TestChargeComposer.PreInvoices(audit: _audit, context: context),
        TestChargeComposer.Gates(electronic: _electronic),
        TestChargeComposer.PurchaseOrders(_charges, context));

    private ProjectBillingPlanReader Reader() => new(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());

    private ChargeProjectMilestoneHandler MilestoneHandler(FakeExecutionContext? context = null, FakeTenantModules? modules = null)
    {
        context ??= Context();
        return new(context, modules ?? new FakeTenantModules(), _projects, Reader(), Writer(context));
    }

    private ChargeProjectSupportHandler SupportHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(context, new FakeTenantModules(), _projects, Reader(), Writer(context));
    }

    private VoidProjectMilestoneHandler VoidMilestoneHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(context, new FakeTenantModules(), _projects, Reader(), Writer(context), new VoidProjectChargeValidator());
    }

    private VoidProjectChargeHandler VoidChargeHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new VoidProjectChargeValidator());
    }

    private VoidProjectPreInvoiceHandler VoidPreInvoiceHandler()
    {
        var context = Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new VoidProjectChargeValidator());
    }

    private void SeedPlan(bool withSupport = true) =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            false,
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m, null)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null)),
                new ProjectsBillingMilestone(
                    ClosingId, "Cierre", ProjectMilestoneTrigger.Closing, null, null, 10m, new ProjectsBillingAmounts(1000000m, 0m, 1000000m, 0m, null)),
                new ProjectsBillingMilestone(
                    MarchCutId, "Corte de marzo", ProjectMilestoneTrigger.Date, null, new DateOnly(2027, 3, 31), null,
                    new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m, null)),
            ],
            withSupport ? new ProjectsBillingAmounts(500000m, 500000m, 0m, 95000m, null) : null,
            [], null, null, 0);

    private Project ProjectFromQuotation()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    public static TheoryData<ProjectMilestoneTrigger, Guid, string, decimal, decimal, decimal, decimal, decimal> EveryTrigger => new()
    {
        { ProjectMilestoneTrigger.Approval, AdvanceId, "Anticipo", 4000000m, 3000000m, 1000000m, 570000m, 4570000m },
        { ProjectMilestoneTrigger.PhaseDelivery, DeliveryId, "Entrega de Descubrimiento", 5000000m, 5000000m, 0m, 950000m, 5950000m },
        { ProjectMilestoneTrigger.Closing, ClosingId, "Cierre", 1000000m, 0m, 1000000m, 0m, 1000000m },
        { ProjectMilestoneTrigger.Date, MarchCutId, "Corte de marzo", 2000000m, 2000000m, 0m, 380000m, 2380000m },
    };

    // Tarjeta 731: el cobro de un hito copia el desglose del plan, marcado a mano o por fecha.
    [Fact]
    public async Task TheChargeOfAMilestoneTakesItsBreakdown()
    {
        SeedPlan();
        var plan = _plans.Plans[QuotationId];
        ProjectTaxedBase[] byHand = [new(19, 5000000m)];
        ProjectTaxedBase[] byDate = [new(19, 1500000m), new(5, 500000m)];
        _plans.Plans[QuotationId] = plan with
        {
            Milestones =
            [
                .. plan.Milestones.Select(milestone => milestone.Id == DeliveryId
                    ? milestone with { Amounts = milestone.Amounts with { TaxedBases = byHand } }
                    : milestone.Id == MarchCutId
                        ? milestone with { Amounts = milestone.Amounts with { TaxedBases = byDate } }
                        : milestone),
            ],
        };
        var project = ProjectFromQuotation();
        var seeded = _plans.Plans[QuotationId];

        await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, DeliveryId), TestContext.Current.CancellationToken);
        await Writer(Context()).ChargeDueMilestoneAsync(
            Tenant,
            new ProjectDueMilestone(
                project.Id, "Portal",
                ProjectChargeTarget.OfMilestone(seeded, seeded.Milestones.Single(milestone => milestone.Id == MarchCutId)),
                new DateOnly(2027, 3, 31)),
            Now,
            TestContext.Current.CancellationToken);

        Assert.Equal(byHand, _charges.Stored.Single(charge => charge.MilestoneId == DeliveryId).TaxedBases);
        Assert.Equal(byDate, _charges.Stored.Single(charge => charge.MilestoneId == MarchCutId).TaxedBases);
    }

    // Tarjeta 804: la página se leyó antes de la cancelación; la defensa es el estado releído bajo el candado.
    [Fact]
    public async Task AMilestoneOfAProjectCancelledMeanwhileIsNotCharged()
    {
        SeedPlan();
        var plan = _plans.Plans[QuotationId];
        var project = ProjectFromQuotation();
        _unitOfWork.StatusUnderLock = ProjectStatus.Cancelled;

        var charged = await Writer(Context()).ChargeDueMilestoneAsync(
            Tenant,
            new ProjectDueMilestone(
                project.Id, "Portal",
                ProjectChargeTarget.OfMilestone(plan, plan.Milestones.Single(milestone => milestone.Id == MarchCutId)),
                new DateOnly(2027, 3, 31)),
            Now,
            TestContext.Current.CancellationToken);

        Assert.False(charged);
        Assert.Empty(_charges.Stored);
        Assert.Empty(_events.MilestonesDue);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task TheCutOfAProjectCancelledMeanwhileStaysPending()
    {
        var project = ProjectFromQuotation();
        var cutOn = new DateOnly(2026, 11, 30);
        _unitOfWork.StatusUnderLock = ProjectStatus.Cancelled;

        var drafted = await Writer(Context()).CreateCutDraftAsync(
            Tenant, project, new ProjectDueCut(project.Id, "Portal", "COP", cutOn, new DateOnly(2026, 11, 1)), Now,
            TestContext.Current.CancellationToken);

        Assert.False(drafted);
        Assert.Empty(_charges.Stored);
        Assert.Equal(0, _unitOfWork.Commits);
        // La marca no se movió: quien la mueve ahora es el primero.
        Assert.True(await _cutMarks.TryHandleAsync(Tenant, project.Id, cutOn, Now, TestContext.Current.CancellationToken));
    }

    [Theory]
    [MemberData(nameof(EveryTrigger))]
    public async Task EveryTriggerCanBeMarkedByHand(
        ProjectMilestoneTrigger trigger, Guid milestoneId, string name, decimal @base, decimal taxable, decimal exempt, decimal tax, decimal total)
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        Assert.Equal(trigger, _plans.Plans[QuotationId].Milestones.Single(milestone => milestone.Id == milestoneId).Trigger);

        var charge = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, milestoneId), CancellationToken.None);

        Assert.Equal("Milestone", charge.Kind);
        Assert.Equal("Confirmed", charge.Status);
        Assert.Equal(name, charge.Concept);
        Assert.Equal(milestoneId, charge.MilestoneId);
        Assert.Equal(@base, charge.Base);
        Assert.Equal(taxable, charge.TaxableBase);
        Assert.Equal(exempt, charge.ExemptBase);
        Assert.Equal(tax, charge.TaxAmount);
        Assert.Equal(total, charge.Total);
        Assert.Equal(1, charge.Number);
        Assert.Equal(1, charge.Version);
        Assert.Equal("Lina Líder", charge.CreatedByName);
        Assert.Equal(["Void", "Invoice"], charge.AllowedActions);
        Assert.Null(charge.VoidReason);
        Assert.Null(charge.VoidedAt);
        Assert.Equal(Now, charge.CreatedAt);
    }

    [Fact]
    public async Task TheSupportIsChargedAsSupport()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var charge = await SupportHandler().HandleAsync(new ChargeProjectSupportCommand(Tenant, project.Id), CancellationToken.None);

        Assert.Equal("Support", charge.Kind);
        Assert.Equal("Confirmed", charge.Status);
        Assert.Equal("Soporte", charge.Concept);
        Assert.Null(charge.MilestoneId);
        Assert.Equal(500000m, charge.Base);
        Assert.Equal(95000m, charge.TaxAmount);
        Assert.Equal(595000m, charge.Total);
    }

    [Fact]
    public async Task AMilestoneOutsideThePlanIsNotFound()
    {
        SeedPlan(withSupport: false);
        var withPlan = ProjectFromQuotation();
        var blank = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(blank);

        var unknown = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            MilestoneHandler().HandleAsync(new ChargeProjectMilestoneCommand(Tenant, withPlan.Id, Guid.CreateVersion7()), CancellationToken.None));
        var inBlank = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            MilestoneHandler().HandleAsync(new ChargeProjectMilestoneCommand(Tenant, blank.Id, AdvanceId), CancellationToken.None));
        var noSupport = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            SupportHandler().HandleAsync(new ChargeProjectSupportCommand(Tenant, withPlan.Id), CancellationToken.None));
        var blankSupport = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            SupportHandler().HandleAsync(new ChargeProjectSupportCommand(Tenant, blank.Id), CancellationToken.None));

        Assert.Equal("projects.milestone.not_found", unknown.Code);
        Assert.Equal("projects.milestone.not_found", inBlank.Code);
        Assert.Equal("projects.milestone.not_found", noSupport.Code);
        Assert.Equal("projects.milestone.not_found", blankSupport.Code);
        Assert.Empty(_charges.Stored);
    }

    [Fact]
    public async Task AMilestoneWithALiveChargeIsAlreadyCharged()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var command = new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId);
        await MilestoneHandler().HandleAsync(command, CancellationToken.None);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            MilestoneHandler().HandleAsync(command, CancellationToken.None));
        await SupportHandler().HandleAsync(new ChargeProjectSupportCommand(Tenant, project.Id), CancellationToken.None);
        var supportError = await Assert.ThrowsAsync<ResourceConflictException>(() =>
            SupportHandler().HandleAsync(new ChargeProjectSupportCommand(Tenant, project.Id), CancellationToken.None));

        Assert.Equal("projects.charge.milestone_already_charged", error.Code);
        Assert.Equal("projects.charge.milestone_already_charged", supportError.Code);
        // El segundo clic no deja cobro ni auditoría: sólo los dos de las marcas que sí pasaron.
        Assert.Equal(2, _charges.Stored.Count);
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public async Task ChargingIsAudited()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var charge = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.charge.created", "charge", charge.Id.ToString(), "success"), entry);
        // Nombres de campos, nunca los montos ni los valores.
        Assert.All(_audit.ChangedFields[0], field => Assert.Matches("^[a-zA-Z]+$", field));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    [Fact]
    public async Task WithoutBillingManageOrInAnotherTenantNothingIsCharged()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var noPermission = Context(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);
        var otherTenant = Context(OtherTenant, ProjectsPermissions.BillingManage);

        var results = new List<RequestForbiddenException>
        {
            await Assert.ThrowsAsync<RequestForbiddenException>(() => MilestoneHandler(noPermission)
                .HandleAsync(new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => MilestoneHandler(otherTenant)
                .HandleAsync(new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => SupportHandler(noPermission)
                .HandleAsync(new ChargeProjectSupportCommand(Tenant, project.Id), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => SupportHandler(otherTenant)
                .HandleAsync(new ChargeProjectSupportCommand(Tenant, project.Id), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => VoidMilestoneHandler(noPermission)
                .HandleAsync(new VoidProjectMilestoneCommand(Tenant, project.Id, AdvanceId, Reason), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => VoidMilestoneHandler(otherTenant)
                .HandleAsync(new VoidProjectMilestoneCommand(Tenant, project.Id, AdvanceId, Reason), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => VoidChargeHandler(noPermission)
                .HandleAsync(new VoidProjectChargeCommand(Tenant, project.Id, Guid.CreateVersion7(), 1, Reason), CancellationToken.None)),
            await Assert.ThrowsAsync<RequestForbiddenException>(() => VoidChargeHandler(otherTenant)
                .HandleAsync(new VoidProjectChargeCommand(Tenant, project.Id, Guid.CreateVersion7(), 1, Reason), CancellationToken.None)),
        };

        Assert.All(results, error => Assert.Equal("authorization.denied", error.Code));
        Assert.Empty(_charges.Stored);
        Assert.Empty(_audit.Entries);
    }

    private static readonly VoidProjectChargeRequest Reason = new("Se marcó por error");

    [Fact]
    public async Task VoidingAPendingMilestoneLeavesAVoidedCharge()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var charge = await VoidMilestoneHandler().HandleAsync(
            new VoidProjectMilestoneCommand(Tenant, project.Id, DeliveryId, new VoidProjectChargeRequest("  Fuera del acuerdo  ")), CancellationToken.None);

        Assert.Equal("Voided", charge.Status);
        Assert.Equal("Milestone", charge.Kind);
        Assert.Equal("Entrega de Descubrimiento", charge.Concept);
        Assert.Equal(DeliveryId, charge.MilestoneId);
        Assert.Equal(5000000m, charge.Base);
        Assert.Equal(5950000m, charge.Total);
        Assert.Equal("Fuera del acuerdo", charge.VoidReason);
        Assert.Equal(charge.CreatedAt, charge.VoidedAt);
        Assert.Equal(1, charge.Number);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((Tenant, "projects.milestone.voided", "milestone", DeliveryId.ToString(), "success"), entry);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    [Fact]
    public async Task VoidingAMilestoneWithALiveChargeIsAlreadyCharged()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        await MilestoneHandler().HandleAsync(new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => VoidMilestoneHandler().HandleAsync(
            new VoidProjectMilestoneCommand(Tenant, project.Id, AdvanceId, Reason), CancellationToken.None));

        Assert.Equal("projects.charge.milestone_already_charged", error.Code);
        Assert.Equal(ProjectChargeStatus.Confirmed, Assert.Single(_charges.Stored).Status);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task VoidingAVoidedMilestoneIsAlreadyVoided()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var command = new VoidProjectMilestoneCommand(Tenant, project.Id, AdvanceId, Reason);
        await VoidMilestoneHandler().HandleAsync(command, CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => VoidMilestoneHandler().HandleAsync(command, CancellationToken.None));

        Assert.Equal("projects.charge.already_voided", error.Code);
        Assert.Single(_charges.Stored);
        Assert.Single(_audit.Entries);
    }

    /// <summary>Una hora de 60 minutos del proyecto, reclamada por ese cobro (tarjeta 651).</summary>
    private TimeEntry Claimed(Project project, Guid chargeId)
    {
        var epic = project.AddEpic("Fase", DateTimeOffset.UtcNow);
        var story = project.AddStory("Historia", epic.Id, Guid.CreateVersion7(), MemberId, DateTimeOffset.UtcNow);
        var entry = project.LogTime(
            story.Id, MemberId, new TimeEntryValues(new DateOnly(2026, 12, 20), 60, null), new DateOnly(2026, 12, 22), Now);
        project.ClaimTimeEntry(entry, chargeId, null, Now);
        _entries.Stored.Add(entry);
        return entry;
    }

    [Fact]
    public async Task VoidingAChargeReleasesItsHoursAndRaisesTheirVersion()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);
        var entry = Claimed(project, marked.Id);
        var version = entry.Version;

        await VoidChargeHandler().HandleAsync(
            new VoidProjectChargeCommand(Tenant, project.Id, marked.Id, marked.Version, Reason), CancellationToken.None);

        Assert.Equal((null, version + 1), (entry.ChargeId, entry.Version));
    }

    [Fact]
    public async Task VoidingAMilestoneChargeTouchesNoHourOfAnotherCharge()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);
        var otherCharge = Guid.CreateVersion7();
        var entry = Claimed(project, otherCharge);
        var version = entry.Version;

        await VoidChargeHandler().HandleAsync(
            new VoidProjectChargeCommand(Tenant, project.Id, marked.Id, marked.Version, Reason), CancellationToken.None);

        Assert.Equal((otherCharge, version), (entry.ChargeId, entry.Version));
    }

    [Fact]
    public async Task VoidingAChargeKeepsItsReason()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);

        var voided = await VoidChargeHandler().HandleAsync(
            new VoidProjectChargeCommand(Tenant, project.Id, marked.Id, marked.Version, new VoidProjectChargeRequest("Cobro duplicado")),
            CancellationToken.None);

        Assert.Equal("Voided", voided.Status);
        Assert.Equal("Cobro duplicado", voided.VoidReason);
        Assert.Equal(Now, voided.VoidedAt);
        Assert.Equal(2, voided.Version);
        Assert.Equal(marked.Id, voided.Id);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.Equal((Tenant, "projects.charge.voided", "charge", marked.Id.ToString(), "success"), _audit.Entries[1]);
    }

    [Fact]
    public async Task AStaleChargeVersionIsAConflict()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => VoidChargeHandler().HandleAsync(
            new VoidProjectChargeCommand(Tenant, project.Id, marked.Id, marked.Version + 1, Reason), CancellationToken.None));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(ProjectChargeStatus.Confirmed, Assert.Single(_charges.Stored).Status);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task AChargeOfAnotherProjectIsNotFound()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var other = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(other);
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);

        var wrongProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() => VoidChargeHandler().HandleAsync(
            new VoidProjectChargeCommand(Tenant, other.Id, marked.Id, marked.Version, Reason), CancellationToken.None));
        var unknownCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() => VoidChargeHandler().HandleAsync(
            new VoidProjectChargeCommand(Tenant, project.Id, Guid.CreateVersion7(), 1, Reason), CancellationToken.None));

        Assert.Equal("projects.charge.not_found", wrongProject.Code);
        Assert.Equal("projects.charge.not_found", unknownCharge.Code);
        Assert.Equal(ProjectChargeStatus.Confirmed, Assert.Single(_charges.Stored).Status);
    }

    [Fact]
    public async Task AVoidedMilestoneCanBeMarkedAgain()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        await VoidMilestoneHandler().HandleAsync(
            new VoidProjectMilestoneCommand(Tenant, project.Id, DeliveryId, new VoidProjectChargeRequest("Aún no se acuerda")), CancellationToken.None);

        var again = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, DeliveryId), CancellationToken.None);

        Assert.Equal("Confirmed", again.Status);
        Assert.Equal(2, again.Number);
        Assert.Equal(2, _charges.Stored.Count);
        var first = _charges.Stored.Single(charge => charge.Number == 1);
        Assert.Equal(ProjectChargeStatus.Voided, first.Status);
        Assert.Equal("Aún no se acuerda", first.VoidReason);
    }

    [Fact]
    public async Task APausedProjectCanBeCharged()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        project.Pause(MemberId, Now);

        var charge = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);

        Assert.Equal("Confirmed", charge.Status);
        Assert.Equal(ProjectStatus.Paused, project.Status);
    }
    [Fact]
    public async Task VoidingAsksForTheLiveInvoiceAfterTheLock()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);
        var saves = _unitOfWork.Saves;
        var commits = _unitOfWork.Commits;
        _unitOfWork.OnChargeLock = chargeId => _electronic.Live.Add(chargeId);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => VoidChargeHandler()
            .HandleAsync(new VoidProjectChargeCommand(Tenant, project.Id, marked.Id, marked.Version, Reason), CancellationToken.None));

        Assert.Equal("projects.charge.invoice_electronic", error.Code);
        Assert.Equal([marked.Id], _unitOfWork.LockedCharges);
        Assert.Equal(saves, _unitOfWork.Saves);
        Assert.Equal(commits, _unitOfWork.Commits);
    }

    [Fact]
    public async Task VoidingThePreInvoiceAsksForTheLiveInvoiceAfterTheLock()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);
        var stored = Assert.Single(_charges.Stored);
        stored.GeneratePreInvoice(1, new ProjectBillingPayee(Guid.CreateVersion7(), null), preInvoiceRequired: true, Now);
        stored.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        var saves = _unitOfWork.Saves;
        var commits = _unitOfWork.Commits;
        var audited = _audit.Entries.Count;
        _unitOfWork.OnChargeLock = chargeId => _electronic.Live.Add(chargeId);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => VoidPreInvoiceHandler()
            .HandleAsync(new VoidProjectPreInvoiceCommand(Tenant, project.Id, marked.Id, stored.Version, Reason), CancellationToken.None));

        Assert.Equal("projects.charge.invoice_electronic", error.Code);
        Assert.Equal([marked.Id], _unitOfWork.LockedCharges);
        Assert.Equal(saves, _unitOfWork.Saves);
        Assert.Equal(commits, _unitOfWork.Commits);
        Assert.Equal(audited, _audit.Entries.Count);
    }

    [Fact]
    public async Task TheActionsOfAChargeWithALiveInvoiceDoNotOfferVoidNorInvoice()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);
        _electronic.Live.Add(marked.Id);

        var charge = await TestChargeComposer.Create(_charges, _members, plans: _plans, electronic: _electronic)
            .ComposeOneAsync(Tenant, project, marked.Id, CancellationToken.None);

        Assert.Empty(charge.AllowedActions);
    }

    [Fact]
    public async Task TheActionsOfAnAcceptedPreInvoiceWithALiveInvoiceDoNotOfferVoidingIt()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var marked = await MilestoneHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, AdvanceId), CancellationToken.None);
        var stored = Assert.Single(_charges.Stored);
        stored.GeneratePreInvoice(1, new ProjectBillingPayee(Guid.CreateVersion7(), null), preInvoiceRequired: true, Now);
        stored.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        _electronic.Live.Add(marked.Id);

        var charge = await TestChargeComposer.Create(_charges, _members, plans: _plans, electronic: _electronic)
            .ComposeOneAsync(Tenant, project, marked.Id, CancellationToken.None);

        Assert.DoesNotContain("VoidPreInvoice", charge.AllowedActions);
    }
}
