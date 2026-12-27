using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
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
    private readonly FakeProjectAddedMilestoneRepository _addedMilestones = new();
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

    private ProjectAdvanceReader Advances() => TestAdvanceReader.Create(_plans, _charges, _waivers, _addedMilestones);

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

    private void SeedPlan(bool advanceRequired = true, ProjectBillingMode mode = ProjectBillingMode.Fixed, Guid? quotationId = null) =>
        _plans.Plans[quotationId ?? QuotationId] = new ProjectsBillingPlan(
            mode,
            "USD",
            advanceRequired,
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m, null)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, null, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null)),
            ],
            null,
            [], null, null, 0);

    private Project ProjectFromQuotation(Guid? quotationId = null)
    {
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(quotationId ?? QuotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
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
        project.AddStory("Primera historia", null, Guid.CreateVersion7(), Lina, Now);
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
        charge.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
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
        charge.RemovePayment(advanceInUse: false, Now.AddMinutes(1));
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
        MarkAdvance(project).Void("Se marcó por error", InvoiceGates.Of(), Now);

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

    private const string Reason = "El cliente paga contra la primera entrega";

    private WaiveProjectAdvanceHandler WaiveHandler(FakeExecutionContext? context = null) =>
        new(
            context ?? Context(permissions: ProjectsPermissions.BillingManage),
            new FakeTenantModules(),
            new FakeClock(Now),
            _projects,
            Advances(),
            _waivers,
            _unitOfWork,
            _audit,
            new WaiveProjectAdvanceValidator());

    private Task<bool> WaiveAsync(Guid projectId, string? reason = Reason, FakeExecutionContext? context = null, Guid? tenant = null) =>
        WaiveHandler(context).HandleAsync(
            new WaiveProjectAdvanceCommand(tenant ?? Tenant, projectId, new WaiveProjectAdvanceRequest(reason)), CancellationToken.None);

    [Fact]
    public async Task WaivingTheRequirementIsAuditedAndUnblocks()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        var version = project.Version;

        await WaiveAsync(project.Id);

        var waiver = Assert.Single(_waivers.Stored);
        Assert.Equal(project.Id, waiver.ProjectId);
        Assert.Equal(Tenant, waiver.TenantId);
        Assert.Equal(Reason, waiver.Reason);
        Assert.Equal(Now, waiver.WaivedAt);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("projects.project.advance_waived", entry.Action);
        Assert.Equal("project", entry.ResourceType);
        Assert.Equal(project.Id.ToString(), entry.ResourceId);
        Assert.Equal(["advanceRequirement", "advanceWaivedReason"], Assert.Single(_audit.ChangedFields));
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Equal(version, project.Version);

        await MoveToInProgressAsync(project, project.Stories[0]);
        Assert.Equal(StoryColumn.InProgress, project.Stories[0].Column);
    }

    [Fact]
    public async Task WaivingWhatIsNotPendingFails()
    {
        SeedPlan();
        var blank = BlankProject();
        var withoutRequirement = ProjectFromQuotation();
        var paid = ProjectFromQuotation();
        PayAdvance(paid);
        var waived = ProjectFromQuotation();
        await WaiveAsync(waived.Id);
        _audit.Entries.Clear();
        _audit.ChangedFields.Clear();
        var savesBefore = _unitOfWork.Saves;

        var failures = new List<ProjectsDomainException>
        {
            await Assert.ThrowsAsync<ProjectsDomainException>(() => WaiveAsync(blank.Id)),
            await Assert.ThrowsAsync<ProjectsDomainException>(() => WaiveAsync(paid.Id)),
            await Assert.ThrowsAsync<ProjectsDomainException>(() => WaiveAsync(waived.Id)),
        };
        // Ahora la cotización deja de exigir el anticipo: lo que no se exige tampoco se puede quitar.
        SeedPlan(advanceRequired: false);
        failures.Add(await Assert.ThrowsAsync<ProjectsDomainException>(() => WaiveAsync(withoutRequirement.Id)));

        Assert.All(failures, failure =>
        {
            Assert.Equal("projects.project.advance_not_pending", failure.Code);
            Assert.Empty(failure.FieldErrors);
        });
        Assert.Empty(_audit.Entries);
        Assert.Equal(savesBefore, _unitOfWork.Saves);
        Assert.Single(_waivers.Stored);
    }

    [Fact]
    public async Task AWaivedRequirementDoesNotComeBackWithThePaymentRemoved()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        await WaiveAsync(project.Id);
        var charge = PayAdvance(project);
        charge.RemovePayment(advanceInUse: false, Now.AddMinutes(1));

        await MoveToInProgressAsync(project, project.Stories[0]);

        Assert.Equal(StoryColumn.InProgress, project.Stories[0].Column);
    }

    [Fact]
    public async Task APausedProjectCanWaiveItsAdvance()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        project.Pause(Lina, Now);

        await WaiveAsync(project.Id);

        Assert.Single(_waivers.Stored);
        Assert.Equal(ProjectStatus.Paused, project.Status);
        // Pausado, mover da «paused» primero; el anticipo ya no cuenta.
        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => MoveToInProgressAsync(project, project.Stories[0]));
        Assert.Equal("projects.project.paused", exception.Code);
    }

    [Fact]
    public async Task WaivingNeedsBillingManageInThatTenant()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var withoutPermission = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => WaiveAsync(project.Id, context: Context(permissions: [ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work])));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => WaiveAsync(project.Id, context: Context(OtherTenant, ProjectsPermissions.BillingManage)));

        Assert.Equal("authorization.denied", withoutPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
        Assert.Empty(_waivers.Stored);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AnUnknownProjectIsNotFound()
    {
        SeedPlan();

        var exception = await Assert.ThrowsAsync<ResourceNotFoundException>(() => WaiveAsync(Guid.CreateVersion7()));

        Assert.Equal("projects.project.not_found", exception.Code);
    }

    private Task<ProjectBoardDto> BoardAsync(Project project, params string[] permissions)
    {
        var context = Context(permissions: permissions);
        var composer = new ProjectBoardComposer(
            context,
            _members,
            new FakeTimeEntryRepository(),
            new FakeStoryTimerRepository(),
            new ProjectsCaller(new FakeMembershipDirectory(), context),
            new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _addedMilestones),
            Advances(),
            _charges,
            new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)));
        return new GetProjectHandler(context, new FakeTenantModules(), _projects, composer)
            .HandleAsync(new GetProjectQuery(Tenant, project.Id), CancellationToken.None);
    }

    private static ProjectsBillingMilestone Approval(Guid id, decimal? percent, decimal amount) =>
        new(id, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, percent, new ProjectsBillingAmounts(amount, amount, 0m, 0m, null));

    private void SeedMilestones(params ProjectsBillingMilestone[] milestones) =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(ProjectBillingMode.Fixed, "USD", true, milestones, null, [], null, null, 0);

    [Fact]
    public async Task TheBoardShowsTheHoldWithItsAmountsToWhoBills()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.BillingManage);

        Assert.Equal("Fixed", board.BillingMode);
        var hold = Assert.IsType<ProjectAdvanceHoldDto>(board.AdvanceHold);
        Assert.Equal(40m, hold.Percent);
        Assert.Equal(4000000m, hold.Amount);
        // La moneda es la congelada en la cotización: el tablero no la trae en ningún otro sitio.
        Assert.Equal("USD", hold.Currency);
        Assert.True(hold.Waivable);
        // Nunca hay pausa automática, y esperar el anticipo no quita acciones del tablero: mover a las demás columnas sigue permitido.
        Assert.Equal("Active", board.Status);
        Assert.Contains("MoveStory", board.AllowedActions);
        Assert.Empty(board.PausedActions);

        PayAdvance(project);
        var paid = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Work, ProjectsPermissions.BillingManage);
        Assert.Null(paid.AdvanceHold);
        Assert.Equal(board.AllowedActions, paid.AllowedActions);
    }

    [Fact]
    public async Task TheBoardShowsTheHoldWithoutAmountsToTheRest()
    {
        SeedPlan();
        var project = ProjectFromQuotation();

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);

        var hold = Assert.IsType<ProjectAdvanceHoldDto>(board.AdvanceHold);
        Assert.Null(hold.Percent);
        Assert.Null(hold.Amount);
        Assert.Null(hold.Currency);
        Assert.False(hold.Waivable);
        Assert.Contains("MoveStory", board.AllowedActions);
    }

    [Fact]
    public async Task AnAdvanceAgreedByAmountHasNoPercent()
    {
        SeedMilestones(Approval(AdvanceId, null, 3000000m));
        var project = ProjectFromQuotation();

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        var hold = Assert.IsType<ProjectAdvanceHoldDto>(board.AdvanceHold);
        Assert.Null(hold.Percent);
        Assert.Equal(3000000m, hold.Amount);
        // Con el permiso la moneda viaja siempre, también si el porcentaje no existe.
        Assert.Equal("USD", hold.Currency);
    }

    [Fact]
    public async Task TwoApprovalMilestonesAddUp()
    {
        var second = Guid.Parse("01900000-0000-7000-8000-000000000b05");
        SeedMilestones(Approval(AdvanceId, 30m, 3000000m), Approval(second, 10m, 1000000m));
        var project = ProjectFromQuotation();

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);
        var hold = Assert.IsType<ProjectAdvanceHoldDto>(board.AdvanceHold);
        Assert.Equal(40m, hold.Percent);
        Assert.Equal(4000000m, hold.Amount);

        // Con uno ya pagado el anticipo sigue pendiente y suma los dos, también el pagado.
        PayAdvance(project);
        var partial = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);
        var partialHold = Assert.IsType<ProjectAdvanceHoldDto>(partial.AdvanceHold);
        Assert.Equal(40m, partialHold.Percent);
        Assert.Equal(4000000m, partialHold.Amount);
    }

    // Spec 670, «Decisión tomada»: el aviso sigue al plan, así que muestra el porcentaje recalculado con el mismo monto.
    [Fact]
    public async Task ARecalculatedAdvanceShowsItsNewPercentAndTheSameAmount()
    {
        SeedMilestones(Approval(AdvanceId, 50m, 3000000m), Approval(Guid.CreateVersion7(), 50m, 1000000m));
        var project = ProjectFromQuotation();
        _addedMilestones.Add(ProjectAddedMilestone.Create(
            Tenant, project.Id, Guid.CreateVersion7(), "Integraciones", OptionalPhasePaymentPlan.RecalculatePercentages,
            new ProjectChargeAmounts(1000000m, 1000000m, 0m, 190000m), Now));

        var board = await BoardAsync(project, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

        var hold = Assert.IsType<ProjectAdvanceHoldDto>(board.AdvanceHold);
        Assert.Equal(80m, hold.Percent);
        Assert.Equal(4000000m, hold.Amount);
    }

    [Fact]
    public async Task TheHoldIsNullWhenNothingBlocks()
    {
        SeedPlan();
        var paid = ProjectFromQuotation();
        PayAdvance(paid);
        var waived = ProjectFromQuotation();
        await WaiveAsync(waived.Id);
        var blank = BlankProject();
        string[] permissions = [ProjectsPermissions.Read, ProjectsPermissions.BillingManage];

        Assert.Null((await BoardAsync(paid, permissions)).AdvanceHold);
        Assert.Null((await BoardAsync(waived, permissions)).AdvanceHold);
        var blankBoard = await BoardAsync(blank, permissions);
        Assert.Null(blankBoard.AdvanceHold);
        Assert.Equal("Executed", blankBoard.BillingMode);
        SeedPlan(advanceRequired: false);
        var withoutRequirement = ProjectFromQuotation();
        Assert.Null((await BoardAsync(withoutRequirement, permissions)).AdvanceHold);
    }

    private Task<ProjectListDto> ListAsync(string? status = null, string? waiting = null, params string[] permissions)
    {
        var context = Context(permissions: permissions.Length == 0 ? [ProjectsPermissions.Read] : permissions);
        var handler = new ListProjectsHandler(
            context,
            new FakeTenantModules(),
            _projects,
            _members,
            new FakeProjectsQuotationSource(),
            Advances(),
            new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _addedMilestones),
            new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)),
            new FakeTimeEntryRepository(),
            new ListProjectsValidator(),
            NullLogger<ListProjectsHandler>.Instance);
        return handler.HandleAsync(new ListProjectsQuery(Tenant, status, null, waiting, null), CancellationToken.None);
    }

    [Fact]
    public async Task TheListMarksTheProjectsWaitingForTheirAdvance()
    {
        var pendingQuotation = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
        var paidQuotation = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
        var withoutQuotation = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
        SeedPlan(true, ProjectBillingMode.Fixed, pendingQuotation);
        SeedPlan(true, ProjectBillingMode.Fixed, paidQuotation);
        SeedPlan(false, ProjectBillingMode.Fixed, withoutQuotation);
        var pending = ProjectFromQuotation(pendingQuotation);
        var paid = ProjectFromQuotation(paidQuotation);
        PayAdvance(paid);
        var withoutRequirement = ProjectFromQuotation(withoutQuotation);
        var blank = BlankProject();

        var list = await ListAsync();

        var waiting = list.Items.ToDictionary(item => item.Id, item => item.WaitingAdvance);
        Assert.Equal(4, waiting.Count);
        Assert.True(waiting[pending.Id]);
        Assert.False(waiting[paid.Id]);
        Assert.False(waiting[withoutRequirement.Id]);
        Assert.False(waiting[blank.Id]);
        // Una sola consulta de planes, una de exigencias quitadas y una de pagos para toda la lista, nunca una por fila.
        Assert.Single(_plans.ManyCalls);
        Assert.Equal(1, _waivers.Calls);
        Assert.Equal(1, _charges.PaidMilestoneCalls);
    }

    [Fact]
    public async Task ProjectsSharingAMilestoneIdAreToldApart()
    {
        SeedPlan();
        var first = ProjectFromQuotation();
        var second = ProjectFromQuotation();
        PayAdvance(first);

        var list = await ListAsync();

        Assert.False(list.Items.Single(item => item.Id == first.Id).WaitingAdvance);
        Assert.True(list.Items.Single(item => item.Id == second.Id).WaitingAdvance);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    public async Task TheListFiltersByWaitingAdvance(string filter, bool expectedWaiting)
    {
        SeedPlan();
        var waiting = ProjectFromQuotation();
        var paid = ProjectFromQuotation();
        PayAdvance(paid);

        var list = await ListAsync(waiting: filter);

        Assert.Equal([expectedWaiting ? waiting.Id : paid.Id], list.Items.Select(item => item.Id));
        Assert.All(list.Items, item => Assert.Equal(expectedWaiting, item.WaitingAdvance));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task AnEmptyWaitingAdvanceFilterMeansNoFilter(string? filter)
    {
        SeedPlan();
        var waiting = ProjectFromQuotation();
        var paid = ProjectFromQuotation();
        PayAdvance(paid);

        var list = await ListAsync(waiting: filter);

        Assert.Equivalent(new[] { waiting.Id, paid.Id }, list.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task TheWaitingAdvanceFilterCombinesWithTheStatus()
    {
        SeedPlan();
        ProjectFromQuotation();
        var paused = ProjectFromQuotation();
        paused.Pause(Lina, Now);

        var pausedAndWaiting = await ListAsync(status: "Paused", waiting: "true");
        var activeAndNotWaiting = await ListAsync(status: "Active", waiting: "false");

        // Pausar no quita la espera del anticipo; terminar sí (tarjeta 835).
        Assert.Equal([paused.Id], pausedAndWaiting.Items.Select(item => item.Id));
        Assert.True(Assert.Single(pausedAndWaiting.Items).WaitingAdvance);
        Assert.Empty(activeAndNotWaiting.Items);
    }

    [Fact]
    public async Task AnotherFilterValueFailsInItsField()
    {
        SeedPlan();
        ProjectFromQuotation();

        var failure = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => ListAsync(waiting: "quizas"));

        Assert.Equal("waitingAdvance", Assert.Single(failure.Errors).PropertyName);
    }

    [Fact]
    public async Task AProjectWhosePlanIsMissingIsNotWaiting()
    {
        SeedPlan();
        var quotationWithoutPlan = Guid.Parse("01900000-0000-7000-8000-0000000000f5");
        var broken = ProjectFromQuotation(quotationWithoutPlan);
        var waiting = ProjectFromQuotation();

        var list = await ListAsync();

        Assert.False(list.Items.Single(item => item.Id == broken.Id).WaitingAdvance);
        Assert.True(list.Items.Single(item => item.Id == waiting.Id).WaitingAdvance);
    }

    // Termina el proyecto con las transiciones reales: cerrar exige todas las historias en «Hecha».
    private static void Finish(Project project, ProjectStatus ending)
    {
        if (ending == ProjectStatus.Cancelled)
        {
            project.Cancel("El cliente no sigue", Lina, Now);
            return;
        }

        foreach (var story in project.Stories)
        {
            project.MoveStory(story.Id, StoryColumn.Done, advancePending: false, Lina, Now);
        }

        project.Close(new DateOnly(2026, 12, 22), null, Lina, hasRunningTimer: false, new DateOnly(2026, 12, 22), Now);
    }

    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public async Task AFinishedProjectShowsNoHoldUntilItIsReopened(ProjectStatus ending)
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        Finish(project, ending);
        string[] permissions = [ProjectsPermissions.Read, ProjectsPermissions.BillingManage];

        Assert.Null((await BoardAsync(project, permissions)).AdvanceHold);
        // Terminado, el tablero tampoco lo consulta.
        Assert.Equal(0, _waivers.Calls);
        Assert.Equal(0, _charges.PaidMilestoneCalls);

        project.Reopen(Lina, Now);
        var hold = Assert.IsType<ProjectAdvanceHoldDto>((await BoardAsync(project, permissions)).AdvanceHold);
        Assert.Equal(4000000m, hold.Amount);
    }

    [Theory]
    [InlineData(ProjectStatus.Closed)]
    [InlineData(ProjectStatus.Cancelled)]
    public async Task AFinishedProjectIsNotWaitingInTheList(ProjectStatus ending)
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        Finish(project, ending);

        var finished = await ListAsync(status: "Finished");
        var waiting = await ListAsync(status: "Finished", waiting: "true");
        var notWaiting = await ListAsync(status: "Finished", waiting: "false");

        Assert.False(Assert.Single(finished.Items).WaitingAdvance);
        Assert.Empty(waiting.Items);
        Assert.Equal([project.Id], notWaiting.Items.Select(item => item.Id));
        // Un terminado no pregunta por el anticipo: ni exigencias quitadas, ni pagos. Los planes sí se leen, una vez por petición: el plazo de
        // soporte de un cerrado sale de ahí (tarjeta 806).
        Assert.Equal(3, _plans.ManyCalls.Count);
        Assert.Equal(0, _waivers.Calls);
        Assert.Equal(0, _charges.PaidMilestoneCalls);
    }

    // Quitar la exigencia es dinero, que sigue con el proyecto terminado (spec 804, §2.4; tarjeta 835).
    [Fact]
    public async Task TheRequirementCanStillBeWaivedOnAFinishedProject()
    {
        SeedPlan();
        var project = ProjectFromQuotation();
        Finish(project, ProjectStatus.Cancelled);

        await WaiveAsync(project.Id);

        Assert.Equal(project.Id, Assert.Single(_waivers.Stored).ProjectId);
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
