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
    private readonly FakeProjectsMemberDirectory _members = new();

    public ProjectChargesHandlerTests() => _members.Names[MemberId] = "Lina Líder";

    private static readonly string[] BillingOnly = [ProjectsPermissions.BillingManage];

    private static FakeExecutionContext Context(Guid? tenant = null, params string[] permissions) =>
        new(tenant ?? Tenant, permissions.Length == 0 ? BillingOnly : permissions);

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _numbers,
        _audit,
        new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
        new ProjectChargeComposer(_charges, _members));

    private ProjectBillingPlanReader Reader() => new(_plans, new FakeTenantDefaultCurrency("COP"));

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

    private void SeedPlan(bool withSupport = true) =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", "Approval", null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega de Descubrimiento", "PhaseDelivery", DiscoveryPhase, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m)),
                new ProjectsBillingMilestone(
                    ClosingId, "Cierre", "Closing", null, null, 10m, new ProjectsBillingAmounts(1000000m, 0m, 1000000m, 0m)),
                new ProjectsBillingMilestone(
                    MarchCutId, "Corte de marzo", "Date", null, new DateOnly(2027, 3, 31), null,
                    new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m)),
            ],
            withSupport ? new ProjectsBillingAmounts(500000m, 500000m, 0m, 95000m) : null);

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

    public static TheoryData<string, Guid, string, decimal, decimal, decimal, decimal, decimal> EveryTrigger => new()
    {
        { "Approval", AdvanceId, "Anticipo", 4000000m, 3000000m, 1000000m, 570000m, 4570000m },
        { "PhaseDelivery", DeliveryId, "Entrega de Descubrimiento", 5000000m, 5000000m, 0m, 950000m, 5950000m },
        { "Closing", ClosingId, "Cierre", 1000000m, 0m, 1000000m, 0m, 1000000m },
        { "Date", MarchCutId, "Corte de marzo", 2000000m, 2000000m, 0m, 380000m, 2380000m },
    };

    [Theory]
    [MemberData(nameof(EveryTrigger))]
    public async Task EveryTriggerCanBeMarkedByHand(
        string trigger, Guid milestoneId, string name, decimal @base, decimal taxable, decimal exempt, decimal tax, decimal total)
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
        Assert.Equal(["Void"], charge.AllowedActions);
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
        };

        Assert.All(results, error => Assert.Equal("authorization.denied", error.Code));
        Assert.Empty(_charges.Stored);
        Assert.Empty(_audit.Entries);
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
}
