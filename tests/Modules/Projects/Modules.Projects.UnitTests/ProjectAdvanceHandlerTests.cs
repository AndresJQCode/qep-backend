using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El anticipo en los casos de uso (spec 2026-12-22, tarjeta 638, pasos 4 a 7). El puerto hacia Quotations, los cobros, las
/// exigencias quitadas, el reloj y la auditoría son dobles de borde. Los pagos se logran con las transiciones reales de
/// <see cref="ProjectCharge"/>, no con un doble que diga «pagado». Los esperados son los literales de la siembra: Anticipo de 40 % y
/// 4000000 de base en <c>Fixed</c>.</summary>
public sealed class ProjectAdvanceHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000d9");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000d2");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000d3");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectAdvanceWaiverRepository _waivers = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeServiceTypeRepository _types = new();
    private readonly FakeProjectStoryTimeProbe _time = new();

    private static FakeExecutionContext Context(Guid? tenant = null, params string[] permissions) =>
        new(tenant ?? Tenant, permissions);

    private ProjectAdvanceReader Advances() => TestAdvanceReader.Create(_plans, _charges, _waivers);

    private MoveProjectStoryHandler MoveHandler()
    {
        var context = Context(permissions: ProjectsPermissions.Work);
        return new(
            context,
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            _unitOfWork,
            _audit,
            new MoveProjectStoryValidator(),
            new ProjectsCaller(new FakeMembershipDirectory(Lina), context),
            new ProjectStoryDetailComposer(context, _projects, _members, _types, _time),
            Advances());
    }

    private void SeedPlan(bool advanceRequired = true, ProjectBillingMode mode = ProjectBillingMode.Fixed) =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            mode,
            "USD",
            advanceRequired,
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", "Approval", null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega de Descubrimiento", "PhaseDelivery", null, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m)),
            ],
            null);

    private Project ProjectFromQuotation()
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [],
                [
                    new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 8m)]),
                    new QuotedItem(Guid.CreateVersion7(), "Mapa de procesos", null, null, [new QuotedEstimate(Guid.CreateVersion7(), 8m)]),
                ],
                string.Empty,
                string.Empty),
            Lina,
            Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private Project BlankProject()
    {
        var project = Project.CreateBlank(Tenant, "Soporte mensual", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);
        project.AddStory("Primera historia", null, null, Lina, Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private ProjectCharge MarkAdvance(Project project, long number = 1)
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, number, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), AdvanceId, null, Now);
        _charges.Add(charge);
        return charge;
    }

    private ProjectCharge PayAdvance(Project project, long number = 1)
    {
        var charge = MarkAdvance(project, number);
        charge.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Now);
        charge.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Now);
        return charge;
    }

    private Task<ProjectStoryResult> MoveToInProgressAsync(Project project, ProjectStory story, long? version = null) =>
        MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, project.Id, story.Id, version ?? project.Version, new MoveProjectStoryRequest("InProgress")),
            CancellationToken.None);

    [Fact]
    public async Task MovingToInProgressWaitsForTheAdvance()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var first = project.Stories[0];

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => MoveToInProgressAsync(project, first));

        Assert.Equal("projects.project.advance_unpaid", exception.Code);
        Assert.Contains("Column", exception.FieldErrors.Keys);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
        Assert.Equal(StoryColumn.ToDo, first.Column);
        // Nunca hay pausa automática por el anticipo.
        Assert.Equal(ProjectStatus.Active, project.Status);

        var charge = PayAdvance(project);
        var moved = await MoveToInProgressAsync(project, first);

        Assert.Equal(StoryColumn.InProgress, first.Column);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal("projects.story.moved", Assert.Single(_audit.Entries).Action);
        Assert.Equal(project.Version, moved.Version);

        // Quitar el pago vuelve a bloquear sin otro paso.
        charge.RemovePayment(Now.AddMinutes(1));
        var second = project.Stories[1];
        var blocked = await Assert.ThrowsAsync<ProjectsDomainException>(() => MoveToInProgressAsync(project, second));
        Assert.Equal("projects.project.advance_unpaid", blocked.Code);
        Assert.Equal(StoryColumn.ToDo, second.Column);
    }

    [Fact]
    public async Task AVoidedAdvanceStillBlocks()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        MarkAdvance(project).Void("Se marcó por error", Now);

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => MoveToInProgressAsync(project, project.Stories[0]));

        Assert.Equal("projects.project.advance_unpaid", exception.Code);
    }

    [Fact]
    public async Task ABlankProjectOrAQuotationWithoutTheRequirementMovesFreely()
    {
        SeedPlan(advanceRequired: false);
        var quoted = ProjectFromQuotation();
        var blank = BlankProject();

        await MoveToInProgressAsync(quoted, quoted.Stories[0]);
        await MoveToInProgressAsync(blank, blank.Stories[0]);

        Assert.Equal(StoryColumn.InProgress, quoted.Stories[0].Column);
        Assert.Equal(StoryColumn.InProgress, blank.Stories[0].Column);
        // Sin la exigencia no se preguntó por los pagos ni por las exigencias quitadas.
        Assert.Equal(0, _charges.PaidMilestoneCalls);
        Assert.Equal(0, _waivers.Calls);
    }

    [Fact]
    public async Task OtherColumnsDoNotReadTheAdvanceAtAll()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        await MoveHandler().HandleAsync(
            new MoveProjectStoryCommand(Tenant, project.Id, project.Stories[0].Id, project.Version, new MoveProjectStoryRequest("InReview")),
            CancellationToken.None);

        Assert.Equal(StoryColumn.InReview, project.Stories[0].Column);
        Assert.Equal(0, _charges.PaidMilestoneCalls);
    }

    [Fact]
    public async Task AStaleVersionIsAConflictBeforeTheAdvance()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var exception = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => MoveToInProgressAsync(project, project.Stories[0], version: 99));

        Assert.Equal("concurrency.conflict", exception.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }
}
