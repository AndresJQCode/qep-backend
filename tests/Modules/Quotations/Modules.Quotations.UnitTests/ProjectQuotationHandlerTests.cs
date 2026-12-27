using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using FluentValidation;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Los casos de uso de la cotización de proyecto con plan (spec 2026-12-15 §2): quién puede ser líder y estimador, y quién ve
/// precios. Sólo se doblan los puertos del módulo, como en las pruebas vecinas.
/// </summary>
public sealed class ProjectQuotationHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly MemberId Estimator = new(Guid.CreateVersion7());
    private static readonly Guid Development = Guid.CreateVersion7();
    private static readonly Guid Design = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static ProjectRoleFacts[] Roles =>
    [
        RoleFacts.Of(Development, "Desarrollo", 120_000m, false, 1),
        RoleFacts.Of(Design, "Diseño", 110_000m, false, 2),
    ];

    private static Quotation NewPlan(string currency = "COP") =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, Lead,
            new ProjectPlanHeader("Portal de pacientes", "Un portal para agendar citas", Estimator.Value, null),
            currency, false, [], Lead, Now);

    private static StubQuotationCustomerLookup Customer() =>
        new(new QuotationCustomerRef(ClientId, TenantId, "CUC-1", true, "Ferretería El Tornillo", null, null, false, false));

    private static ProjectQuotationComposer NewComposer(
        IExecutionContext context,
        ITenantModules? modules = null,
        IQuotationAdvisorLookup? advisors = null,
        IQuotationProjectLookup? projects = null,
        ProjectRoleFacts[]? roles = null,
        IProjectApprovalLinkRepository? links = null,
        ITenantClock? clock = null) =>
        new(
            Customer(),
            advisors ?? new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"),
            new StubProjectRoleDirectory(roles ?? Roles),
            modules ?? FixedTenantModules.Simulated,
            new StubMembershipDirectory(Lead.Value),
            context,
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            projects ?? new StubQuotationProjectLookup(),
            links ?? new StubProjectApprovalLinks(),
            clock ?? new FixedTenantClock(Now));

    [Fact]
    public async Task TheDetailCarriesTheProjectIdOfItsProjectOrNull()
    {
        var quotation = NewPlan();
        var projectId = Guid.CreateVersion7();
        var context = new StubExecutionContext(SubjectId, TenantId);

        async Task<ProjectQuotationDto> DetailAsync(IQuotationProjectLookup projects) =>
            await new GetProjectQuotationHandler(
                new StubQuotationRepository(quotation), context, FixedTenantModules.Simulated,
                NewComposer(context, projects: projects))
                .HandleAsync(new GetProjectQuotationQuery(TenantId, quotation.Id.Value), TestContext.Current.CancellationToken);

        var without = await DetailAsync(new StubQuotationProjectLookup());
        var with = await DetailAsync(new StubQuotationProjectLookup((quotation.Id.Value, projectId)));

        Assert.Null(without.ProjectId);
        Assert.Equal(projectId, with.ProjectId);
    }

    [Fact]
    public async Task AnInactiveLeadOrEstimatorIsMemberInvalid()
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new CreateProjectQuotationHandler(
            NewOpening(context, new StubQuotationRepository(NewPlan()), unitOfWork, audit, Customer()),
            // El líder está activo; el estimador no aparece (suspendido, de otro tenant o inexistente).
            new StubQuotationProjectMembers(Lead.Value),
            new StubMembershipDirectory(Lead.Value),
            context,
            FixedTenantModules.Simulated,
            new CreateProjectQuotationValidator(),
            NewComposer(context));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => handler.HandleAsync(
            new CreateProjectQuotationCommand(
                TenantId,
                new CreateProjectQuotationRequest(
                    ClientId, "Portal de pacientes", "Un portal", Lead.Value, Estimator.Value, null)),
            TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.member_invalid", error.Code);
        Assert.Equal(["EstimatorMemberId"], error.FieldErrors.Keys);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(audit.Actions);
    }

    [Fact]
    public async Task AValidationFailureStopsBeforeAnythingIsSaved()
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = NewCreateHandler(
            context, new StubQuotationRepository(NewPlan()), unitOfWork, new RecordingQuotationAuditPublisher(), Customer());

        var error = await Assert.ThrowsAsync<ValidationException>(() => handler.HandleAsync(
            new CreateProjectQuotationCommand(
                TenantId, new CreateProjectQuotationRequest(ClientId, " ", "Un portal", Lead.Value, Estimator.Value, null)),
            TestContext.Current.CancellationToken));

        Assert.Equal("Name", Assert.Single(error.Errors).PropertyName);
        Assert.Equal(0, unitOfWork.Saves);
    }

    private static CreateProjectQuotationHandler NewCreateHandler(
        IExecutionContext context,
        StubQuotationRepository repository,
        IQuotationsUnitOfWork unitOfWork,
        IQuotationAuditPublisher audit,
        IQuotationCustomerLookup customers) =>
        new(
            NewOpening(context, repository, unitOfWork, audit, customers),
            new StubQuotationProjectMembers(Lead.Value, Estimator.Value), new StubMembershipDirectory(Lead.Value), context,
            FixedTenantModules.Simulated, new CreateProjectQuotationValidator(), NewComposer(context));

    private static CreateProjectQuotationCommand CreateCommand() =>
        new(
            TenantId,
            new CreateProjectQuotationRequest(ClientId, "Portal de pacientes", "Un portal", Lead.Value, Estimator.Value, null));

    [Fact]
    public async Task CreatingLeavesOneQuotationWithItsHistoryAndAudit()
    {
        var repository = new StubQuotationRepository(NewPlan());
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();
        var handler = NewCreateHandler(
            new StubExecutionContext(SubjectId, TenantId), repository, unitOfWork, audit, Customer());

        var created = await handler.HandleAsync(CreateCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(1, unitOfWork.Saves);
        var quotation = Assert.Single(repository.Added);
        Assert.Equal(created.Id, quotation.Id.Value);
        Assert.Equal(1, quotation.Version);
        Assert.Null(quotation.ExternalKey);
        var entry = Assert.Single(repository.HistoryEntries);
        Assert.Equal(
            (QuotationHistoryEventType.Created, "Cotización creada para Ferretería El Tornillo, en COP."),
            (entry.EventType, entry.Details));
        Assert.Equal(["quotation.project.created"], audit.Actions);
    }

    [Fact]
    public async Task CreatingPastTheHourlyLimitIsRejectedWithoutSaving()
    {
        var repository = new StubQuotationRepository(NewPlan());
        repository.StoreProjectPlans(TenantId, Lead, Now.AddMinutes(-45), 30);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var handler = NewCreateHandler(
            new StubExecutionContext(SubjectId, TenantId), repository, unitOfWork,
            new RecordingQuotationAuditPublisher(), Customer());

        await Assert.ThrowsAsync<ProjectQuotationCreationLimitException>(
            () => handler.HandleAsync(CreateCommand(), TestContext.Current.CancellationToken));

        Assert.Empty(repository.Added);
        Assert.Equal(0, unitOfWork.Saves);
    }

    [Fact]
    public async Task TheLimitOnlyCountsWhatTheMemberCreatedInTheLastHour()
    {
        var repository = new StubQuotationRepository(NewPlan());
        repository.StoreProjectPlans(TenantId, Estimator, Now.AddMinutes(-5), 30);
        repository.StoreProjectPlans(TenantId, Lead, Now.AddMinutes(-61), 30);
        var handler = NewCreateHandler(
            new StubExecutionContext(SubjectId, TenantId), repository, new TokenAwareQuotationsUnitOfWork(),
            new RecordingQuotationAuditPublisher(), Customer());

        await handler.HandleAsync(CreateCommand(), TestContext.Current.CancellationToken);

        Assert.Single(repository.Added);
    }

    [Fact]
    public async Task AnInactiveClientOnCreateHasNoFieldErrors()
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var inactive = new StubQuotationCustomerLookup(new QuotationCustomerRef(
            ClientId, TenantId, "CUC-1", false, "Ferretería El Tornillo", null, null, false, false));
        var handler = NewCreateHandler(
            new StubExecutionContext(SubjectId, TenantId), new StubQuotationRepository(NewPlan()), unitOfWork,
            new RecordingQuotationAuditPublisher(), inactive);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => handler.HandleAsync(CreateCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.client_inactive", error.Code);
        Assert.Empty(error.FieldErrors);
        Assert.Equal(0, unitOfWork.Saves);
    }

    [Fact]
    public async Task AClientThatDisappearsWhileSavingACreateHasNoFieldErrors()
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork(new QuotationsDomainException(
            "quotation.quotation.client_not_found", "Client 'x' was not found in this tenant."));
        var handler = NewCreateHandler(
            new StubExecutionContext(SubjectId, TenantId), new StubQuotationRepository(NewPlan()), unitOfWork,
            new RecordingQuotationAuditPublisher(), Customer());

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => handler.HandleAsync(CreateCommand(), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.quotation.client_not_found", error.Code);
        Assert.Empty(error.FieldErrors);
    }

    private static ProjectQuotationOpening NewOpening(
        IExecutionContext context,
        StubQuotationRepository repository,
        IQuotationsUnitOfWork unitOfWork,
        IQuotationAuditPublisher audit,
        IQuotationCustomerLookup customers) =>
        new(
            repository, unitOfWork, audit, customers, new FixedTenantDefaultCurrency(), new StubQuotationWithholdingLookup(),
            new SequentialQuotationNumberGenerator(), new DefaultNumberingFormats(), new FixedTenantClock(Now), context);

    private static readonly ProjectQuotationSource Source = new("QUO-2026-0001", "project-duplicate:clave");

    private static ProjectQuotationOpeningInput FromASource() =>
        new(
            TenantId, ClientId, Lead,
            new ProjectPlanHeader("Portal de pacientes", "Un portal", Estimator.Value, null),
            ProjectPlanScope.Create(
                [],
                [new ProjectPlanItem(Guid.CreateVersion7(), "Talleres", null, [new ProjectPlanEstimate(Development, 6m)])],
                "Supuestos",
                string.Empty),
            Lead);

    [Fact]
    public async Task OpeningFromASourceKeepsItsKeyAndScopeAndSaysDuplicated()
    {
        var repository = new StubQuotationRepository(NewPlan());
        var audit = new RecordingQuotationAuditPublisher();
        var opening = NewOpening(
            new StubExecutionContext(SubjectId, TenantId), repository, new TokenAwareQuotationsUnitOfWork(), audit,
            Customer());
        var input = FromASource();

        var quotation = await opening.OpenCopyAsync(input, Source, TestContext.Current.CancellationToken);

        Assert.NotNull(quotation);
        Assert.Same(quotation, Assert.Single(repository.Added));
        Assert.Equal("project-duplicate:clave", quotation.ExternalKey);
        Assert.Equal(input.Scope, quotation.ProjectPlan!.Scope);
        Assert.Equal(
            "Cotización creada duplicando QUO-2026-0001, para Ferretería El Tornillo, en COP.",
            Assert.Single(repository.HistoryEntries).Details);
        Assert.Equal(["quotation.project.duplicated"], audit.Actions);
    }

    [Fact]
    public async Task OpeningFromASourceThatLosesTheKeyRaceReturnsNull()
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork(
            new QuotationsDomainException(ExternalQuotationErrors.ExternalKeyTaken, "Otra petición guardó primero."));
        var opening = NewOpening(
            new StubExecutionContext(SubjectId, TenantId), new StubQuotationRepository(NewPlan()), unitOfWork,
            new RecordingQuotationAuditPublisher(), Customer());

        Assert.Null(await opening.OpenCopyAsync(FromASource(), Source, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WithoutManageThePricingIsNull()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [
                    new ProjectPlanPhase(
                        Guid.CreateVersion7(), "Fase", false,
                        [
                            new ProjectPlanItem(
                                Guid.CreateVersion7(), "Uno", null,
                                [new ProjectPlanEstimate(Development, 10m), new ProjectPlanEstimate(Design, 4m)]),
                            new ProjectPlanItem(
                                Guid.CreateVersion7(), "Dos", null, [new ProjectPlanEstimate(Development, 6m)]),
                        ])
                ],
                [],
                string.Empty,
                string.Empty),
            Estimator,
            Now);

        var reader = await GetAsync(quotation, new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage));
        var manager = await GetAsync(quotation, new StubExecutionContext(SubjectId, TenantId));

        Assert.Null(reader.Pricing);
        var pricing = Assert.IsType<ProjectPlanPricingDto>(manager.Pricing);
        Assert.Equal(
            [
                (Development, "Desarrollo", 120_000m, 16m, 1_920_000m),
                (Design, "Diseño", 110_000m, 4m, 440_000m),
            ],
            pricing.Rates.Select(rate => (rate.RoleId, rate.RoleName, rate.HourlyRate, rate.Hours, rate.Suggested)));
        Assert.Equal(2_360_000m, pricing.SuggestedTotal);
        var phase = Assert.Single(pricing.Phases);
        Assert.Equal((20m, 2_360_000m, (decimal?)null), (phase.Hours, phase.Suggested, phase.Price));
        // Lo que el lector sí ve: el avance en horas por rol, sin dinero.
        Assert.Equal(
            [(Development, "Desarrollo", 16m), (Design, "Diseño", 4m)],
            reader.Progress.HoursByRole.Select(role => (role.RoleId, role.RoleName, role.Hours)));
        Assert.Equal(20m, reader.Progress.Hours);
    }

    [Fact]
    public async Task TheDetailCarriesTheNamesTheScreenDraws()
    {
        var detail = await GetAsync(NewPlan(), new StubExecutionContext(SubjectId, TenantId));

        Assert.Equal("Ferretería El Tornillo", detail.ClientName);
        Assert.Equal("Líder Uno", detail.LeadName);
        Assert.Equal("Líder Uno", detail.EstimatorName);
        Assert.Equal(("Estimating", "Draft", 1L), (detail.Stage, detail.Status, detail.Version));
        Assert.Equal([new ProjectPlanGapDto("ScopeEmpty", null, 1)], detail.Missing);
        Assert.True(detail.TasksAvailable);
    }

    private static readonly Guid OtherMember = Guid.CreateVersion7();

    private static SaveProjectScopeRequest ScopeWith(Guid roleId) =>
        new(
            [
                new ProjectPlanPhaseRequest(
                    Guid.CreateVersion7(), "Diseño", false,
                    [new ProjectPlanItemRequest(Guid.CreateVersion7(), "Prototipo", null, [new(roleId, 4m)])])
            ],
            [],
            string.Empty,
            string.Empty);

    private static SaveProjectScopeHandler NewSaveScopeHandler(
        Quotation quotation,
        IExecutionContext context,
        Guid callerMembershipId,
        TokenAwareQuotationsUnitOfWork unitOfWork,
        RecordingQuotationAuditPublisher audit,
        params ProjectRoleFacts[] roles) =>
        new(
            new StubQuotationRepository(quotation),
            unitOfWork,
            audit,
            new RecordingQuotationLifecycleEventPublisher(),
            new StubProjectRoleDirectory(roles),
            new StubMembershipDirectory(callerMembershipId),
            context,
            new FixedClock(Now),
            FixedTenantModules.Simulated,
            new ProjectPlanScopeValidator(),
            new ProjectQuotationComposer(
                Customer(),
                new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"),
                new StubProjectRoleDirectory(roles),
                FixedTenantModules.Simulated,
                new StubMembershipDirectory(callerMembershipId),
                context,
                new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
                new StubQuotationProjectLookup(),
                new StubProjectApprovalLinks(),
                new FixedTenantClock(Now)));

    [Fact]
    public async Task AnotherReaderCannotEditTheScope()
    {
        var quotation = NewPlan();
        var onlyRead = new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        // Un lector que no es el estimador de la cotización.
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            NewSaveScopeHandler(quotation, onlyRead, OtherMember, unitOfWork, audit, Roles).HandleAsync(
                new SaveProjectScopeCommand(TenantId, quotation.Id.Value, 1, ScopeWith(Development)),
                TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", denied.Code);
        Assert.Equal((0, 1L), (unitOfWork.Saves, quotation.Version));
        Assert.Empty(audit.Actions);
        Assert.Empty(quotation.ProjectPlan!.Scope.Phases);

        // El estimador, con el mismo permiso y nada más, guarda.
        var saved = await NewSaveScopeHandler(quotation, onlyRead, Estimator.Value, unitOfWork, audit, Roles).HandleAsync(
            new SaveProjectScopeCommand(TenantId, quotation.Id.Value, 1, ScopeWith(Development)),
            TestContext.Current.CancellationToken);

        Assert.Equal((1, 2L), (unitOfWork.Saves, saved.Version));
        Assert.Equal(["quotation.project.scope_saved"], audit.Actions);
        Assert.Null(saved.Pricing);
        Assert.Equal("Diseño", Assert.Single(saved.Scope.Phases).Name);
    }

    [Fact]
    public async Task AnUnknownOrNewlyArchivedRoleIsRoleInvalid()
    {
        var archived = RoleFacts.Of(Guid.CreateVersion7(), "Soporte", 90_000m, true, 3);
        ProjectRoleFacts[] catalog = [.. Roles, archived];
        var manager = new StubExecutionContext(SubjectId, TenantId);

        async Task<QuotationsDomainException> SaveAsync(Quotation quotation, Guid roleId) =>
            await Assert.ThrowsAsync<QuotationsDomainException>(() =>
                NewSaveScopeHandler(
                    quotation, manager, Lead.Value, new TokenAwareQuotationsUnitOfWork(),
                    new RecordingQuotationAuditPublisher(), catalog).HandleAsync(
                    new SaveProjectScopeCommand(TenantId, quotation.Id.Value, quotation.Version, ScopeWith(roleId)),
                    TestContext.Current.CancellationToken));

        var unknown = await SaveAsync(NewPlan(), Guid.CreateVersion7());
        var newlyArchived = await SaveAsync(NewPlan(), archived.Id);

        foreach (var error in new[] { unknown, newlyArchived })
        {
            Assert.Equal("quotation.project.role_invalid", error.Code);
            Assert.Equal(["Phases[0].Items[0].Estimates[0].RoleId"], error.FieldErrors.Keys);
        }

        // Un rol archivado que el alcance guardado ya traía sigue valiendo.
        var saved = NewPlan();
        saved.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(Guid.CreateVersion7(), "Fase", false,
                    [new ProjectPlanItem(Guid.CreateVersion7(), "Uno", null, [new ProjectPlanEstimate(archived.Id, 2m)])])],
                [], string.Empty, string.Empty),
            Estimator,
            Now);

        var kept = await NewSaveScopeHandler(
            saved, manager, Lead.Value, new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(), catalog)
            .HandleAsync(
                new SaveProjectScopeCommand(TenantId, saved.Id.Value, saved.Version, ScopeWith(archived.Id)),
                TestContext.Current.CancellationToken);

        Assert.Equal(3L, kept.Version);
    }

    // --- Duración de las fases (tarjeta 798) ---

    private static readonly Guid TimedPhase = Guid.CreateVersion7();

    private static SaveProjectScopeRequest ScopeOfPhases(params (Guid Id, string Name, string? Duration)[] phases) =>
        new(
            [
                .. phases.Select(phase =>
                {
                    var request = new ProjectPlanPhaseRequest(phase.Id, phase.Name, false, []);
                    return phase.Duration is null ? request : request with { DurationBusinessDays = Json(phase.Duration) };
                })
            ],
            [],
            string.Empty,
            string.Empty);

    private static async Task<ProjectQuotationDto> SaveScopeOfAsync(
        Quotation quotation, SaveProjectScopeRequest request) =>
        await NewSaveScopeHandler(
            quotation, new StubExecutionContext(SubjectId, TenantId), Lead.Value, new TokenAwareQuotationsUnitOfWork(),
            new RecordingQuotationAuditPublisher(), Roles).HandleAsync(
            new SaveProjectScopeCommand(TenantId, quotation.Id.Value, quotation.Version, request),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task AnAbsentDurationKeepsTheSavedOneOfThatPhase()
    {
        var quotation = NewPlan();
        var added = Guid.CreateVersion7();
        await SaveScopeOfAsync(quotation, ScopeOfPhases((TimedPhase, "Diseño", "10")));

        // La fase nueva va primero: la duración sigue al id, no a la posición.
        var saved = await SaveScopeOfAsync(
            quotation, ScopeOfPhases((added, "Nueva", null), (TimedPhase, "Diseño final", null)));

        Assert.Null(saved.Scope.Phases[0].DurationBusinessDays);
        Assert.Equal(10, saved.Scope.Phases[1].DurationBusinessDays);
    }

    [Fact]
    public async Task ANullDurationClearsIt()
    {
        var quotation = NewPlan();
        await SaveScopeOfAsync(quotation, ScopeOfPhases((TimedPhase, "Diseño", "10")));

        var saved = await SaveScopeOfAsync(quotation, ScopeOfPhases((TimedPhase, "Diseño", "null")));

        Assert.Null(Assert.Single(saved.Scope.Phases).DurationBusinessDays);
    }

    [Fact]
    public async Task ANewDurationReplacesTheSavedOne()
    {
        var quotation = NewPlan();
        await SaveScopeOfAsync(quotation, ScopeOfPhases((TimedPhase, "Diseño", "10")));

        var saved = await SaveScopeOfAsync(quotation, ScopeOfPhases((TimedPhase, "Diseño", "12")));

        Assert.Equal(12, Assert.Single(saved.Scope.Phases).DurationBusinessDays);
    }

    private static readonly Guid TaskAssignee = Guid.CreateVersion7();

    private static CreateProjectTaskRequest TaskRequest(Guid? assignee = null) =>
        new(Guid.CreateVersion7(), "Estimar alcance y horas", null, assignee ?? TaskAssignee, null, false);

    private static CreateProjectQuotationTaskHandler NewCreateTaskHandler(
        Quotation quotation,
        StubProjectQuotationTasks tasks,
        TokenAwareQuotationsUnitOfWork unitOfWork,
        RecordingQuotationAuditPublisher audit,
        FixedTenantModules modules) =>
        new(
            new StubQuotationRepository(quotation),
            tasks,
            unitOfWork,
            audit,
            new StubMembershipDirectory(Lead.Value),
            new StubExecutionContext(SubjectId, TenantId),
            new FixedTenantClock(Now),
            modules,
            new CreateProjectTaskValidator());

    // CA-4: sólo se acepta a quien el puerto ofrece (puede recibir tareas y tiene projects.read), con el campo en el 422.
    [Fact]
    public async Task AnAssigneeOutsideTheOfferedListIsMemberInvalid()
    {
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"));
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            NewCreateTaskHandler(quotation, tasks, unitOfWork, audit, FixedTenantModules.Simulated).HandleAsync(
                new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest(Guid.CreateVersion7())),
                TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.member_invalid", error.Code);
        Assert.Equal(["AssigneeMemberId"], error.FieldErrors.Keys);
        Assert.Empty(tasks.Created);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(audit.Actions);
    }

    // CA-5: con el módulo de tareas apagado la cotización funciona y las rutas de tareas lo dicen, sin tocar Soporte.
    [Fact]
    public async Task WithSupportOffTasksAreUnavailable()
    {
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"));
        var context = new StubExecutionContext(SubjectId, TenantId);

        var created = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            NewCreateTaskHandler(
                quotation, tasks, new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
                FixedTenantModules.WithoutSupport).HandleAsync(
                new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest()),
                TestContext.Current.CancellationToken));
        var listed = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            new ListProjectQuotationTasksHandler(
                new StubQuotationRepository(quotation), tasks, context, FixedTenantModules.WithoutSupport).HandleAsync(
                new ListProjectQuotationTasksQuery(TenantId, quotation.Id.Value), TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.tasks_unavailable", created.Code);
        // Glosario: lo que el usuario lee del tenant dice «espacio de trabajo», no «empresa».
        Assert.Contains("espacio de trabajo", created.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("empresa", created.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("quotation.project.tasks_unavailable", listed.Code);
        Assert.Equal(0, tasks.Calls);
    }

    [Fact]
    public async Task AKeyTakenByAnotherQuotationIsAValidationError()
    {
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"))
        {
            Outcome = ProjectTaskCreationOutcome.KeyTaken,
        };
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            NewCreateTaskHandler(quotation, tasks, unitOfWork, audit, FixedTenantModules.Simulated).HandleAsync(
                new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest()),
                TestContext.Current.CancellationToken));

        Assert.Equal("ClientRequestId", Assert.Single(error.Errors).PropertyName);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(audit.Actions);
    }

    // D-5: una sola tarea de estimación por cotización; la segunda se rechaza antes de pedirle nada a Soporte.
    [Fact]
    public async Task ASecondEstimationTaskIsRejectedBeforeSupportIsAsked()
    {
        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), new MemberId(TaskAssignee), Lead, Now);
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"));
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            NewCreateTaskHandler(quotation, tasks, unitOfWork, new RecordingQuotationAuditPublisher(), FixedTenantModules.Simulated)
                .HandleAsync(
                    new CreateProjectQuotationTaskCommand(
                        TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
                    TestContext.Current.CancellationToken));

        Assert.Equal("IsEstimation", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(tasks.Created);
        Assert.Equal(0, unitOfWork.Saves);
    }

    // D-2: si la tarea quedó creada en Soporte y el enlace no se guardó, el reintento con la misma clave la encuentra (Repeated) y la
    // vuelve a enlazar: el estimador es su responsable y la cotización sube de versión.
    [Fact]
    public async Task RepeatingAnEstimationTaskThatWasNeverLinkedLinksIt()
    {
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"))
        {
            Outcome = ProjectTaskCreationOutcome.Repeated,
        };
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        var task = await NewCreateTaskHandler(quotation, tasks, unitOfWork, audit, FixedTenantModules.Simulated).HandleAsync(
            new CreateProjectQuotationTaskCommand(
                TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
            TestContext.Current.CancellationToken);

        Assert.True(task.IsEstimation);
        Assert.Equal(tasks.TaskId, quotation.ProjectPlan!.EstimationTaskId);
        Assert.Equal(new MemberId(TaskAssignee), quotation.ProjectEstimatorId);
        Assert.Equal(2L, quotation.Version);
        Assert.Equal(["quotation.project.estimation_task_assigned"], audit.Actions);
        Assert.Equal(1, unitOfWork.Saves);
    }

    private static async Task<ValidationException> RepeatedEstimationFailsAsync(StubProjectQuotationTasks tasks, Quotation quotation)
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();
        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            NewCreateTaskHandler(quotation, tasks, unitOfWork, audit, FixedTenantModules.Simulated).HandleAsync(
                new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
                TestContext.Current.CancellationToken));
        Assert.Null(quotation.ProjectPlan!.EstimationTaskId);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(audit.Actions);
        return error;
    }

    // D-2: al volver a enlazar la tarea que quedó sin enlazar, el estimador es su responsable de ahora (lo que devuelve el puerto) y no el
    // que traiga el cuerpo del reintento.
    [Fact]
    public async Task RepeatingAnUnlinkedEstimationTaskLinksItsCurrentAssignee()
    {
        var current = Guid.CreateVersion7();
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(
            new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"), new ProjectTaskAssignee(current, "Camila Ortiz"))
        {
            Outcome = ProjectTaskCreationOutcome.Repeated,
            TaskAssignee = current,
        };

        await NewCreateTaskHandler(quotation, tasks, new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
                FixedTenantModules.Simulated)
            .HandleAsync(
                new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
                TestContext.Current.CancellationToken);

        Assert.Equal(new MemberId(current), quotation.ProjectEstimatorId);
        Assert.Equal(tasks.TaskId, quotation.ProjectPlan!.EstimationTaskId);
    }

    // D-2: una tarea que ya terminó no se enlaza como la de estimación.
    [Fact]
    public async Task RepeatingAnEstimationTaskThatIsDoneIsAValidationError()
    {
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"))
        {
            Outcome = ProjectTaskCreationOutcome.Repeated,
            TaskState = ProjectTaskState.Done,
        };

        var error = await RepeatedEstimationFailsAsync(tasks, NewPlan());

        Assert.Equal("IsEstimation", Assert.Single(error.Errors).PropertyName);
    }

    // D-2: la clave de una tarea que no se pidió de estimación no la convierte en la de estimación.
    [Fact]
    public async Task RepeatingAKeyOfATaskNotAskedAsEstimationIsAValidationError()
    {
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"))
        {
            Outcome = ProjectTaskCreationOutcome.Repeated,
            RequestedAsEstimation = false,
        };

        var error = await RepeatedEstimationFailsAsync(tasks, NewPlan());

        Assert.Equal("IsEstimation", Assert.Single(error.Errors).PropertyName);
    }

    // D-3: reenviar el mismo POST de la tarea de estimación ya enlazada responde la misma tarea, sin radicar otra, sin guardar ni auditar:
    // la guarda de D-5 sólo aplica a una clave distinta.
    [Fact]
    public async Task RepeatingTheRequestOfTheLinkedEstimationTaskAnswersTheSameTask()
    {
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"));
        quotation.AssignEstimationTask(tasks.TaskId, new MemberId(TaskAssignee), Lead, Now);
        tasks.ByKey = new ProjectTaskView(
            tasks.TaskId, "TAR-0001", "Estimar alcance y horas", TaskAssignee, "Tomás Rueda", null, ProjectTaskState.Pending, null);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        var task = await NewCreateTaskHandler(quotation, tasks, unitOfWork, audit, FixedTenantModules.Simulated).HandleAsync(
            new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
            TestContext.Current.CancellationToken);

        Assert.Equal(tasks.TaskId, task.Id);
        Assert.True(task.IsEstimation);
        Assert.Empty(tasks.Created);
        Assert.Equal(2L, quotation.Version);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(audit.Actions);
    }

    // D-3: tampoco importa que la cotización ya haya pasado a precio: el reintento no es una tarea de estimación nueva.
    [Fact]
    public async Task RepeatingTheLinkedEstimationTaskAfterPricingAnswersTheSameTask()
    {
        var quotation = NewPlan();
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"));
        quotation.AssignEstimationTask(tasks.TaskId, new MemberId(TaskAssignee), Lead, Now);
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(Guid.CreateVersion7(), "Fase", false,
                    [new ProjectPlanItem(Guid.CreateVersion7(), "Uno", null, [new ProjectPlanEstimate(Development, 4m)])])],
                [], string.Empty, string.Empty),
            new MemberId(TaskAssignee),
            Now);
        quotation.SubmitProjectScope(new MemberId(TaskAssignee), Now);
        tasks.ByKey = new ProjectTaskView(
            tasks.TaskId, "TAR-0001", "Estimar alcance y horas", TaskAssignee, "Tomás Rueda", null, ProjectTaskState.Done, Now);

        var task = await NewCreateTaskHandler(
                quotation, tasks, new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
                FixedTenantModules.Simulated)
            .HandleAsync(
                new CreateProjectQuotationTaskCommand(TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
                TestContext.Current.CancellationToken);

        Assert.Equal(tasks.TaskId, task.Id);
        Assert.True(task.IsEstimation);
        Assert.Empty(tasks.Created);
    }

    // CA-4 y D-5: la estimación se pide en «Estimating»; en precio la cotización ya no la acepta, y Soporte no se entera.
    [Fact]
    public async Task AnEstimationTaskOutsideEstimatingIsStageInvalid()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(Guid.CreateVersion7(), "Fase", false,
                    [new ProjectPlanItem(Guid.CreateVersion7(), "Uno", null, [new ProjectPlanEstimate(Development, 4m)])])],
                [], string.Empty, string.Empty),
            Estimator,
            Now);
        quotation.SubmitProjectScope(Estimator, Now);
        var tasks = new StubProjectQuotationTasks(new ProjectTaskAssignee(TaskAssignee, "Tomás Rueda"));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            NewCreateTaskHandler(
                quotation, tasks, new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
                FixedTenantModules.Simulated).HandleAsync(
                new CreateProjectQuotationTaskCommand(
                    TenantId, quotation.Id.Value, TaskRequest() with { IsEstimation = true }),
                TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.stage_invalid", error.Code);
        Assert.Empty(tasks.Created);
    }

    [Fact]
    public async Task WithAnEstimationTaskAnotherEstimatorInTheHeaderIsAValidationError()
    {
        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var other = Guid.CreateVersion7();
        var handler = new UpdateProjectQuotationHandler(
            new StubQuotationRepository(quotation), unitOfWork, new RecordingQuotationAuditPublisher(),
            new StubQuotationProjectMembers(Lead.Value, Estimator.Value, other), new StubMembershipDirectory(Lead.Value), context,
            new FixedClock(Now), FixedTenantModules.Simulated, new UpdateProjectQuotationValidator(), NewComposer(context));

        var error = await Assert.ThrowsAsync<ValidationException>(() => handler.HandleAsync(
            new UpdateProjectQuotationCommand(
                TenantId, quotation.Id.Value, quotation.Version,
                new UpdateProjectQuotationRequest("Portal", "Un portal", Lead.Value, other, null)),
            TestContext.Current.CancellationToken));

        Assert.Equal("EstimatorMemberId", Assert.Single(error.Errors).PropertyName);
        Assert.Equal((0, Estimator), (unitOfWork.Saves, quotation.ProjectEstimatorId!.Value));
    }

    [Fact]
    public async Task WithSupportOffAnotherEstimatorInTheHeaderUnlinksTheEstimationTask()
    {
        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var other = Guid.CreateVersion7();
        var handler = new UpdateProjectQuotationHandler(
            new StubQuotationRepository(quotation), unitOfWork, new RecordingQuotationAuditPublisher(),
            new StubQuotationProjectMembers(Lead.Value, Estimator.Value, other), new StubMembershipDirectory(Lead.Value), context,
            new FixedClock(Now), FixedTenantModules.WithoutSupport, new UpdateProjectQuotationValidator(),
            NewComposer(context, FixedTenantModules.WithoutSupport));

        var dto = await handler.HandleAsync(
            new UpdateProjectQuotationCommand(
                TenantId, quotation.Id.Value, quotation.Version,
                new UpdateProjectQuotationRequest("Portal", "Un portal", Lead.Value, other, null)),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, unitOfWork.Saves);
        Assert.Null(quotation.ProjectEstimationTaskId);
        Assert.Equal(other, dto.EstimatorMemberId);
        Assert.Null(dto.EstimationTaskId);
    }

    [Fact]
    public async Task WithSupportOffTheDetailHidesTheEstimationTask()
    {
        var quotation = NewPlan();
        var taskId = Guid.CreateVersion7();
        quotation.AssignEstimationTask(taskId, Estimator, Lead, Now);
        var context = new StubExecutionContext(SubjectId, TenantId);

        var off = await new GetProjectQuotationHandler(
            new StubQuotationRepository(quotation), context, FixedTenantModules.WithoutSupport,
            NewComposer(context, FixedTenantModules.WithoutSupport))
            .HandleAsync(new GetProjectQuotationQuery(TenantId, quotation.Id.Value), TestContext.Current.CancellationToken);
        var on = await GetAsync(quotation, context);

        Assert.Null(off.EstimationTaskId);
        Assert.False(off.TasksAvailable);
        Assert.Equal(taskId, quotation.ProjectEstimationTaskId);
        Assert.Equal(taskId, on.EstimationTaskId);
    }

    // CA-2: el aviso sale una sola vez, con el primer guardado con horas de una cotización que tiene tarea de estimación.
    [Fact]
    public async Task OnlyTheFirstSaveWithHoursOfAnEstimationTaskPublishesTheStart()
    {
        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now);
        var events = new RecordingQuotationLifecycleEventPublisher();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new SaveProjectScopeHandler(
            new StubQuotationRepository(quotation), new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
            events, new StubProjectRoleDirectory(Roles), new StubMembershipDirectory(Estimator.Value), context, new FixedClock(Now),
            FixedTenantModules.Simulated, new ProjectPlanScopeValidator(), NewComposer(context));

        async Task SaveAsync(SaveProjectScopeRequest request) =>
            await handler.HandleAsync(
                new SaveProjectScopeCommand(TenantId, quotation.Id.Value, quotation.Version, request),
                TestContext.Current.CancellationToken);

        await SaveAsync(new SaveProjectScopeRequest([], [], string.Empty, string.Empty));
        Assert.Empty(events.ProjectEstimationTaskEvents);

        await SaveAsync(ScopeWith(Development));
        await SaveAsync(ScopeWith(Design));

        Assert.Equal(
            [("estimation-started", quotation.Id.Value, quotation.ProjectEstimationTaskId)],
            events.ProjectEstimationTaskEvents);
    }

    // --- Precio del líder (spec 2026-12-15 de precio) ---

    private readonly ProjectPricingFixtures _prices = new();

    private Quotation InPricing()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(_prices.UnpricedScope(), Estimator, Now);
        quotation.SubmitProjectScope(Estimator, Now);
        return quotation;
    }

    // Los dos tipos del prototipo en la configuración, sobre variantes de servicio activas del catálogo (sin tipo de otro tenant).
    private ProjectServiceTypeFacts[] ConfiguredTypes(bool archivedImplantation = false) =>
    [
        new(_prices.DevelopmentType, "Desarrollo", _prices.DevelopmentVariant, true, false),
        new(_prices.ImplantationType, "Implantación", _prices.ImplantationVariant, false, archivedImplantation),
    ];

    private QuotationVariantPricingRef[] CatalogVariants(
        bool implantationActive = true, ProductKind implantationKind = ProductKind.Service) =>
    [
        new(_prices.DevelopmentVariant, _prices.DevelopmentVariant, TenantId, "Desarrollo", "DEV", true,
            new Dictionary<string, decimal>(), [], 0, ProductKind.Service, SalesUnit.Hour),
        new(_prices.ImplantationVariant, _prices.ImplantationVariant, TenantId, "Implantación", "IMP", implantationActive,
            new Dictionary<string, decimal>(), [], 19, implantationKind, SalesUnit.Service),
    ];

    private static StubQuotationCompanyLookup CompanyWithAccount(Guid companyId, string currency) =>
        new(new Dictionary<Guid, QuotationCompanyRef>
        {
            [companyId] = new(
                companyId, "QEP Comercial S.A.S.", "901.555.444-2", "NIT", "CO", true, null, null,
                [new QuotationCompanyAccountRef("Bancolombia", "000123", currency)]),
        });

    private SaveProjectPricingRequest PricingRequest(
        string currency = "COP", QuotationBillingAccountRequest? account = null, Guid? itemType = null) =>
        new(
            "PerPhase",
            null,
            _prices.DevelopmentType,
            "Fixed",
            [.. _prices.Rates.Select(rate => new ProjectRoleRateRequest(rate.RoleId, rate.HourlyRate))],
            [.. _prices.Edit().Phases.Select(phase => new ProjectPhasePriceRequest(phase.Id, phase.Optional, phase.Price))],
            [
                // Todos con el tipo por defecto salvo «Levantamiento», el segundo del cuerpo, que toma el que la prueba pida.
                .. _prices.Edit().Items.Select(item => new ProjectItemPriceRequest(
                    item.Id, item.Id == _prices.Survey ? itemType : null, item.Value))
            ],
            new ProjectSupportRequest(0, null, null),
            [new ProjectMilestoneRequest(Guid.CreateVersion7(), "Al aprobar", "Approval", null, null, "Percent", 100m)],
            account,
            null,
            currency);

    private static SaveProjectPricingHandler NewPricingHandler(
        ProjectPricingFixtures prices,
        Quotation quotation,
        IProjectServiceTypeDirectory types,
        IQuotationProductPricingLookup products,
        IQuotationCompanyLookup companies,
        IExecutionContext context,
        IQuotationsUnitOfWork? unitOfWork = null,
        IQuotationAuditPublisher? audit = null,
        ProjectRoleFacts[]? roles = null) =>
        new(
            new StubQuotationRepository(quotation),
            unitOfWork ?? new TokenAwareQuotationsUnitOfWork(),
            audit ?? new RecordingQuotationAuditPublisher(),
            companies,
            products,
            types,
            new StubProjectRoleDirectory(roles ??
            [
                RoleFacts.Of(prices.DevelopmentRole, "Desarrollo", 120_000m, false, 1),
                RoleFacts.Of(prices.DesignRole, "Diseño", 110_000m, false, 2),
            ]),
            new StubQuotationWithholdingLookup(),
            new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            new FixedTenantClock(Now),
            new StubMembershipDirectory(Lead.Value),
            context,
            new FixedClock(Now),
            FixedTenantModules.Simulated,
            new ProjectPricingValidator(),
            NewComposer(context));

    // CA-5: precios escritos en otra moneda no se aceptan en silencio ni se convierten: 68 millones de pesos serían 68 millones de dólares.
    [Fact]
    public async Task PricesInAnotherCurrencyArePricesCurrency()
    {
        var quotation = InPricing();
        var company = Guid.CreateVersion7();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(ConfiguredTypes()),
            new StubQuotationProductPricingLookup(CatalogVariants()), CompanyWithAccount(company, "USD"), context, unitOfWork);
        var versionBefore = quotation.Version;

        var error = await Assert.ThrowsAsync<ValidationException>(() => handler.HandleAsync(
            new SaveProjectPricingCommand(
                TenantId, quotation.Id.Value, versionBefore,
                PricingRequest("COP", new QuotationBillingAccountRequest(company, "Bancolombia", "000123", "USD"))),
            TestContext.Current.CancellationToken));

        Assert.Equal("PricesCurrency", Assert.Single(error.Errors).PropertyName);
        Assert.Equal((versionBefore, "COP", 0), (quotation.Version, quotation.Currency, unitOfWork.Saves));
        Assert.Null(quotation.ProjectPricing);
    }

    [Fact]
    public async Task PricesInTheCurrencyOfTheAccountAreAccepted()
    {
        var quotation = InPricing();
        var company = Guid.CreateVersion7();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(ConfiguredTypes()),
            new StubQuotationProductPricingLookup(CatalogVariants()), CompanyWithAccount(company, "USD"), context);

        var saved = await handler.HandleAsync(
            new SaveProjectPricingCommand(
                TenantId, quotation.Id.Value, quotation.Version,
                PricingRequest("USD", new QuotationBillingAccountRequest(company, "Bancolombia", "000123", "USD"))),
            TestContext.Current.CancellationToken);

        Assert.Equal("USD", quotation.Currency);
        Assert.Equal(68_000_000m, saved.Pricing!.Totals.Base);
        Assert.Equal("USD", saved.Pricing.PricesCurrency);
    }

    public static TheoryData<string> UnavailableServiceTypes => new()
    {
        { "archived" },
        { "foreign" },
        { "inactiveVariant" },
        { "notAService" },
    };

    [Theory]
    [MemberData(nameof(UnavailableServiceTypes))]
    public async Task AnArchivedOrForeignServiceTypeIsInvalid(string shape)
    {
        var quotation = InPricing();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var types = shape switch
        {
            "archived" => ConfiguredTypes(archivedImplantation: true),
            "foreign" => [.. ConfiguredTypes().Where(type => type.Id != _prices.ImplantationType)],
            _ => ConfiguredTypes(),
        };
        var products = shape switch
        {
            "inactiveVariant" => CatalogVariants(implantationActive: false),
            "notAService" => CatalogVariants(implantationKind: ProductKind.Physical),
            _ => CatalogVariants(),
        };
        var handler = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(types), new StubQuotationProductPricingLookup(products),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()), context, unitOfWork);

        // El ítem «Levantamiento» (el segundo del cuerpo) se factura con «Implantación».
        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => handler.HandleAsync(
            new SaveProjectPricingCommand(
                TenantId, quotation.Id.Value, quotation.Version, PricingRequest(itemType: _prices.ImplantationType)),
            TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.service_type_invalid", error.Code);
        Assert.Equal(["Items[1].ServiceTypeId"], error.FieldErrors.Keys);
        Assert.Equal((0, null), (unitOfWork.Saves, quotation.ProjectPricing));
    }

    // Como el servicio de noviembre: uno archivado después de guardar no bloquea el documento.
    [Fact]
    public async Task AServiceTypeAlreadyPhotographedIsNotRevalidated()
    {
        var quotation = InPricing();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var first = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(ConfiguredTypes()),
            new StubQuotationProductPricingLookup(CatalogVariants()),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()), context);
        await first.HandleAsync(
            new SaveProjectPricingCommand(
                TenantId, quotation.Id.Value, quotation.Version, PricingRequest(itemType: _prices.ImplantationType)),
            TestContext.Current.CancellationToken);
        Assert.Contains(quotation.ProjectPricing!.ServiceTypes, type => type.Id == _prices.ImplantationType);
        var photographed = quotation.ProjectPricing.ServiceTypes;

        // La variante de «Implantación» se desactiva y el tipo se archiva en Configuración: guardar otra vez lo sigue aceptando.
        var second = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(ConfiguredTypes(archivedImplantation: true)),
            new StubQuotationProductPricingLookup(CatalogVariants(implantationActive: false)),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()), context);
        await second.HandleAsync(
            new SaveProjectPricingCommand(
                TenantId, quotation.Id.Value, quotation.Version, PricingRequest(itemType: _prices.ImplantationType)),
            TestContext.Current.CancellationToken);

        Assert.Equal(photographed, quotation.ProjectPricing!.ServiceTypes);
        Assert.Equal(68_000_000m, quotation.Subtotal);
    }

    // --- El día de corte y el anticipo (tarjeta 637) ---

    private static System.Text.Json.JsonElement Json(string literal) =>
        System.Text.Json.JsonDocument.Parse(literal).RootElement.Clone();

    private static ProjectMilestoneRequest MilestoneAt(string trigger, decimal percent) =>
        new(Guid.CreateVersion7(), "Hito", trigger, null, null, "Percent", percent);

    // «Por lo ejecutado» con su anticipo del 20 %, sin tocar el día ni el anticipo exigido.
    private SaveProjectPricingRequest ExecutedRequest() =>
        PricingRequest() with { BillingMode = "Executed", Milestones = [MilestoneAt("Approval", 20m)] };

    private async Task<ProjectPlanPricingDto> SavePricingAsync(Quotation quotation, SaveProjectPricingRequest request)
    {
        var handler = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(ConfiguredTypes()),
            new StubQuotationProductPricingLookup(CatalogVariants()),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            new StubExecutionContext(SubjectId, TenantId));
        var saved = await handler.HandleAsync(
            new SaveProjectPricingCommand(TenantId, quotation.Id.Value, quotation.Version, request),
            TestContext.Current.CancellationToken);
        return saved.Pricing!;
    }

    // CA-5: el frontend anterior no manda los campos y no por eso los borra.
    [Fact]
    public async Task AnAbsentTermKeepsWhatWasSaved()
    {
        var quotation = InPricing();
        await SavePricingAsync(quotation, ExecutedRequest() with { CutDay = Json("15"), AdvanceRequired = true });

        var saved = await SavePricingAsync(quotation, ExecutedRequest());

        Assert.Equal((15, true), (saved.CutDay, saved.AdvanceRequired));
    }

    [Fact]
    public async Task ANullCutDayGoesBackToTheLastDayOfTheMonth()
    {
        var quotation = InPricing();
        await SavePricingAsync(quotation, ExecutedRequest() with { CutDay = Json("15"), AdvanceRequired = true });

        var saved = await SavePricingAsync(quotation, ExecutedRequest() with { CutDay = Json("null") });

        Assert.Equal(((int?)null, true), (saved.CutDay, saved.AdvanceRequired));
    }

    // D-2: un valor conservado que ya no aplica se limpia sin error; el explícito sí es 422.
    [Fact]
    public async Task AKeptCutDayIsClearedWhenTheBillingBecomesFixed()
    {
        var quotation = InPricing();
        await SavePricingAsync(quotation, ExecutedRequest() with { CutDay = Json("15") });

        var saved = await SavePricingAsync(quotation, PricingRequest());

        Assert.Null(saved.CutDay);
    }

    [Fact]
    public async Task AKeptAdvanceIsClearedWithItsMilestone()
    {
        var quotation = InPricing();
        await SavePricingAsync(quotation, ExecutedRequest() with { AdvanceRequired = true });

        var saved = await SavePricingAsync(
            quotation, PricingRequest() with { Milestones = [MilestoneAt("Closing", 100m)] });

        Assert.False(saved.AdvanceRequired);
    }

    // CA-3: sin nada que conservar, el corte es el último día del mes y no se exige el anticipo.
    [Fact]
    public async Task AFirstPricingWithoutTermsRequiresNoAdvance()
    {
        var saved = await SavePricingAsync(InPricing(), PricingRequest());

        Assert.Equal(((int?)null, false), (saved.CutDay, saved.AdvanceRequired));
    }

    // --- Aprobar a mano (spec 2026-12-15 de aprobación) ---

    // El prototipo en «lista»: precio 40/30/30, empresa que cobra IVA en pesos y vigencia.
    private Quotation ReadyQuotation()
    {
        var quotation = InPricing();
        quotation.ApplyProjectPricing(
            _prices.Edit(
                [
                    ProjectPricingFixtures.Percent("Al aprobar", 40m),
                    ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _prices.Build),
                    ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
                ]),
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(), BankName = null, AccountNumber = null, Currency = "COP", Country = "CO", ChargesVat = true
            },
            new DateOnly(2027, 1, 15),
            MunicipalContext.None,
            _prices.ServiceTypes,
            Lead,
            Now);
        quotation.MarkProjectReady(Lead, Now);
        return quotation;
    }

    private static ApproveProjectQuotationRequest ApprovalOn(string day, params Guid[] phases) =>
        new(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), "Phone", phases);

    private static ApproveProjectQuotationHandler NewApproveHandler(
        StubQuotationRepository repository,
        TokenAwareQuotationsUnitOfWork unitOfWork,
        RecordingQuotationAuditPublisher audit,
        RecordingQuotationLifecycleEventPublisher events,
        DateTimeOffset utcNow,
        IQuotationAdvisorLookup? advisors = null)
    {
        var context = new StubExecutionContext(SubjectId, TenantId);
        return new ApproveProjectQuotationHandler(
            repository,
            unitOfWork,
            audit,
            events,
            new StubMembershipDirectory(Lead.Value),
            context,
            new FixedTenantClock(utcNow),
            FixedTenantModules.Simulated,
            new ApproveProjectQuotationValidator(),
            NewComposer(context, advisors: advisors));
    }

    // Tarjeta 526, CA-5: el detalle dice quién registró la aprobación con la regla del líder (nombre o correo), o null si la membresía
    // ya no está en la empresa.
    [Fact]
    public async Task TheApprovalNamesWhoRecordedItOrNullWhenTheMemberIsGone()
    {
        (StubQuotationAdvisorLookup Advisors, string? Expected)[] cases =
        [
            (new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"), "Líder Uno"),
            (new StubQuotationAdvisorLookup("lider@example.com", null), "lider@example.com"),
            (new StubQuotationAdvisorLookup(resolves: false), null),
        ];

        foreach (var (advisors, expected) in cases)
        {
            var quotation = ReadyQuotation();
            var handler = NewApproveHandler(
                new StubQuotationRepository(quotation),
                new TokenAwareQuotationsUnitOfWork(),
                new RecordingQuotationAuditPublisher(),
                new RecordingQuotationLifecycleEventPublisher(),
                Now,
                advisors);

            var approved = await handler.HandleAsync(
                new ApproveProjectQuotationCommand(TenantId, quotation.Id.Value, quotation.Version, ApprovalOn("2026-12-15")),
                TestContext.Current.CancellationToken);

            var approval = Assert.IsType<ProjectQuotationApprovalDto>(approved.Approval);
            Assert.Equal(((Guid?)Lead.Value, expected), (approval.RecordedBy, approval.RecordedByName));
        }
    }

    // Tarjeta 528: aprobar y previsualizar recorren un solo paso, así que la vista previa devuelve el total que aprobar congela
    // (69.330.000, el que publica el evento de arriba) y no escribe nada.
    [Fact]
    public async Task ThePreviewReturnsTheTotalThatApprovingFreezesAndSavesNothing()
    {
        var quotation = ReadyQuotation();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new PreviewProjectApprovalHandler(
            new StubQuotationRepository(quotation),
            new FixedTenantClock(Now),
            new StubMembershipDirectory(Lead.Value),
            context,
            FixedTenantModules.Simulated,
            new PreviewProjectApprovalValidator(),
            NewComposer(context));

        var preview = await handler.HandleAsync(
            new PreviewProjectApprovalQuery(TenantId, quotation.Id.Value, new PreviewProjectApprovalRequest([])),
            TestContext.Current.CancellationToken);

        Assert.Equal(69_330_000m, preview.Totals.Total);
    }

    // CA-5: «hoy» es el de la empresa. A las 03:00 UTC del 16 todavía es 15 en Bogotá: el 16 es futuro y el 15 vale.
    [Fact]
    public async Task AFutureDateInTheCompanyZoneMarksApprovedOn()
    {
        var quotation = ReadyQuotation();
        var repository = new StubQuotationRepository(quotation);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();
        var events = new RecordingQuotationLifecycleEventPublisher();
        var handler = NewApproveHandler(repository, unitOfWork, audit, events, new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero));
        var versionBefore = quotation.Version;

        var error = await Assert.ThrowsAsync<ValidationException>(() => handler.HandleAsync(
            new ApproveProjectQuotationCommand(TenantId, quotation.Id.Value, versionBefore, ApprovalOn("2026-12-16")),
            TestContext.Current.CancellationToken));

        Assert.Equal("ApprovedOn", Assert.Single(error.Errors).PropertyName);
        Assert.Equal((0, versionBefore, QuotationStatus.Draft), (unitOfWork.Saves, quotation.Version, quotation.Status));
        Assert.Empty(audit.Actions);
        Assert.Empty(repository.HistoryEntries);
        Assert.Empty(events.ProjectApprovals);

        var approved = await handler.HandleAsync(
            new ApproveProjectQuotationCommand(TenantId, quotation.Id.Value, versionBefore, ApprovalOn("2026-12-15")),
            TestContext.Current.CancellationToken);

        Assert.Equal("Approved", approved.Status);
        Assert.Equal(versionBefore + 1, approved.Version);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal(["quotation.project.approved"], audit.Actions);
        Assert.Equal(QuotationHistoryEventType.Approved, Assert.Single(repository.HistoryEntries).EventType);
        var published = Assert.Single(events.ProjectApprovals);
        Assert.Equal((quotation.Id.Value, 69_330_000m, "COP"), published);
        var approval = Assert.IsType<ProjectQuotationApprovalDto>(approved.Approval);
        Assert.Equal((new DateOnly(2026, 12, 15), "Phone", (Guid?)Lead.Value), (approval.ApprovedOn, approval.Channel, approval.RecordedBy));
    }

    [Fact]
    public async Task AnOptionalPhaseOfAnotherQuotationOrARequiredOneMarksThePhases()
    {
        foreach (var phase in new[] { Guid.CreateVersion7(), _prices.Build })
        {
            var quotation = ReadyQuotation();
            var repository = new StubQuotationRepository(quotation);
            var unitOfWork = new TokenAwareQuotationsUnitOfWork();
            var audit = new RecordingQuotationAuditPublisher();
            var handler = NewApproveHandler(repository, unitOfWork, audit, new RecordingQuotationLifecycleEventPublisher(), Now);

            var error = await Assert.ThrowsAsync<ValidationException>(() => handler.HandleAsync(
                new ApproveProjectQuotationCommand(TenantId, quotation.Id.Value, quotation.Version, ApprovalOn("2026-12-15", phase)),
                TestContext.Current.CancellationToken));

            Assert.Equal("AcceptedOptionalPhaseIds", Assert.Single(error.Errors).PropertyName);
            Assert.Equal((0, QuotationStatus.Draft), (unitOfWork.Saves, quotation.Status));
            Assert.Empty(audit.Actions);
            Assert.Empty(repository.HistoryEntries);
        }
    }

    // El estado se rechaza antes que los campos: no tiene sentido marcar la fecha de una cotización que no se puede aprobar.
    [Fact]
    public async Task AQuotationThatCannotBeApprovedIsRejectedBeforeItsFields()
    {
        var quotation = InPricing();
        var handler = NewApproveHandler(
            new StubQuotationRepository(quotation), new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
            new RecordingQuotationLifecycleEventPublisher(), Now);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => handler.HandleAsync(
            new ApproveProjectQuotationCommand(TenantId, quotation.Id.Value, quotation.Version, ApprovalOn("2027-01-01")),
            TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.stage_invalid", error.Code);
    }

    [Fact]
    public async Task AStaleVersionIsAConcurrencyConflictAndSavesNothing()
    {
        var quotation = ReadyQuotation();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();
        var handler = NewApproveHandler(
            new StubQuotationRepository(quotation), unitOfWork, audit, new RecordingQuotationLifecycleEventPublisher(), Now);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => handler.HandleAsync(
            new ApproveProjectQuotationCommand(TenantId, quotation.Id.Value, quotation.Version - 1, ApprovalOn("2026-12-15")),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal((0, QuotationStatus.Draft), (unitOfWork.Saves, quotation.Status));
        Assert.Empty(audit.Actions);
    }

    // --- La fila de la lista (spec 777) ---

    private static async Task<IReadOnlyList<ProjectQuotationListItemDto>> ListRowsAsync(
        IExecutionContext context, ITenantClock clock, params Quotation[] quotations) =>
        (await new ListProjectQuotationsHandler(
                new StubQuotationListRepository(quotations), Customer(), context, FixedTenantModules.Simulated, clock,
                NewComposer(context))
            .HandleAsync(
                new ListProjectQuotationsQuery(TenantId, null, null, null, null, null, 1, 20),
                TestContext.Current.CancellationToken))
        .Items;

    [Fact]
    public async Task TheRowCarriesTheTotalOnlyForWhoManagesAndWithAPrice()
    {
        var prices = new ProjectPricingFixtures();
        var manager = new StubExecutionContext(SubjectId, TenantId);
        var reader = new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage);
        var clock = new FixedTenantClock(Now);

        var priced = Assert.Single(await ListRowsAsync(manager, clock, prices.PricedQuotation()));
        var withoutManage = Assert.Single(await ListRowsAsync(reader, clock, prices.PricedQuotation()));
        var unpriced = Assert.Single(await ListRowsAsync(manager, clock, prices.UnpricedQuotation()));

        Assert.Equal(new ProjectQuotationAmountDto(69_330_000m, "COP"), priced.Total);
        Assert.Null(withoutManage.Total);
        Assert.Null(unpriced.Total);
    }

    // Spec 792: la respuesta vigente viaja en el detalle y en la fila, a todo lector, sin cambiar las acciones.
    [Fact]
    public async Task TheDetailAndTheRowCarryTheActiveClientResponse()
    {
        var manager = new StubExecutionContext(SubjectId, TenantId);
        var reader = new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage);
        var clock = new FixedTenantClock(Now);
        var answeredAt = new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero);
        var sent = ProjectClientResponseTests.Sent();
        var rejected = ProjectClientResponseTests.Sent();
        rejected.RecordProjectClientResponse(ProjectClientAnswer.Rejected, "Muy costosa", Guid.CreateVersion7(), answeredAt);
        var approved = ProjectClientResponseTests.Sent();
        approved.RecordProjectClientResponse(ProjectClientAnswer.ChangesRequested, "Quitar la app móvil", Guid.CreateVersion7(), answeredAt);
        approved.ApproveProject(
            new DateOnly(2026, 12, 15), ProjectApprovalChannel.Phone, new HashSet<Guid>(), Lead, answeredAt.AddMinutes(1));
        var expected = new ProjectClientResponseDto("Rejected", "Muy costosa", answeredAt);

        foreach (var context in new IExecutionContext[] { manager, reader })
        {
            Assert.Equal(expected, (await GetAsync(rejected, context)).ClientResponse);
            Assert.Equal(expected, Assert.Single(await ListRowsAsync(context, clock, rejected)).ClientResponse);
            foreach (var without in new[] { sent, approved })
            {
                Assert.Null((await GetAsync(without, context)).ClientResponse);
                Assert.Null(Assert.Single(await ListRowsAsync(context, clock, without)).ClientResponse);
            }
        }

        var actionsOfSent = (await GetAsync(sent, manager)).AllowedActions;
        Assert.NotEmpty(actionsOfSent);
        Assert.Equal(actionsOfSent, (await GetAsync(rejected, manager)).AllowedActions);
    }

    // Spec 796 (R1): las aperturas del último envío viajan en el detalle y en la fila, a todo lector.
    [Fact]
    public async Task TheDetailAndTheRowSayWhenTheClientOpenedIt()
    {
        var quotation = NewPlan();
        var views = new ProjectQuotationViews(Now.AddHours(1), Now.AddHours(2));
        var links = new StubProjectApprovalLinks((quotation.Id.Value, views));
        var manager = new StubExecutionContext(SubjectId, TenantId);
        var reader = new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage);

        foreach (var context in new IExecutionContext[] { manager, reader })
        {
            var detail = await new GetProjectQuotationHandler(
                    new StubQuotationRepository(quotation), context, FixedTenantModules.Simulated,
                    NewComposer(context, links: links))
                .HandleAsync(new GetProjectQuotationQuery(TenantId, quotation.Id.Value), TestContext.Current.CancellationToken);
            var row = Assert.Single((await ListViewsPageAsync(context, links, quotation)).Items);

            Assert.Equal((views.FirstViewedAt, views.LastViewedAt), (detail.FirstViewedAt, detail.LastViewedAt));
            Assert.Equal((views.FirstViewedAt, views.LastViewedAt), (row.FirstViewedAt, row.LastViewedAt));
        }
    }

    [Fact]
    public async Task WithoutViewsBothFieldsAreNull()
    {
        var first = NewPlan();
        var second = NewPlan();
        var links = new StubProjectApprovalLinks();

        var page = await ListViewsPageAsync(new StubExecutionContext(SubjectId, TenantId), links, first, second);

        Assert.Equal(2, page.Items.Count);
        Assert.All(page.Items, row => Assert.Equal((null, null), (row.FirstViewedAt, row.LastViewedAt)));
        // Una sola consulta a la base para toda la página, con los dos ids.
        Assert.Equal(
            new[] { first.Id.Value, second.Id.Value }.Order(), Assert.Single(links.ViewQueries).Order());
        var detail = await GetAsync(first, new StubExecutionContext(SubjectId, TenantId));
        Assert.Equal((null, null), (detail.FirstViewedAt, detail.LastViewedAt));
    }

    private static Task<ProjectQuotationPage> ListViewsPageAsync(
        IExecutionContext context, StubProjectApprovalLinks links, params Quotation[] quotations) =>
        new ListProjectQuotationsHandler(
                new StubQuotationListRepository(quotations), Customer(), context, FixedTenantModules.Simulated,
                new FixedTenantClock(Now), NewComposer(context, links: links))
            .HandleAsync(
                new ListProjectQuotationsQuery(TenantId, null, null, null, null, null, 1, 20),
                TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("norte", 1)]
    [InlineData("   ", 0)]
    [InlineData(null, 0)]
    public async Task TheClientsFoundByNameReachTheRepository(string? search, int searches)
    {
        var found = Guid.CreateVersion7();
        var customers = Customer();
        customers.IdsByName.Add(found);
        var repository = new StubQuotationListRepository();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new ListProjectQuotationsHandler(
            repository, customers, context, FixedTenantModules.Simulated, new FixedTenantClock(Now), NewComposer(context));

        await handler.HandleAsync(
            new ListProjectQuotationsQuery(TenantId, search, null, null, null, null, 1, 20), TestContext.Current.CancellationToken);

        Assert.Equal(searches, customers.SearchByNameCalls);
        Assert.Equal(searches == 0 ? null : new[] { found }, repository.LastSearchClientIds);
    }

    // Sin precio de fase ni global: 5.000.000 de soporte gravado al 19 %, y 4.000.000 gravados más 8.000.000 exentos en dos ítems.
    [Theory]
    [InlineData(true, 5_950_000)]
    [InlineData(false, 12_760_000)]
    public async Task TheRowCarriesTheTotalOfASupportPriceOrItemValuesAlone(bool support, int total)
    {
        var prices = new ProjectPricingFixtures();
        var blank = prices.BlankEdit();
        var edit = support
            ? blank with { Support = new ProjectSupport(30, 5_000_000m, prices.ImplantationType) }
            : blank with
            {
                Items =
                [
                    .. blank.Items.Select(item =>
                        item.Id == prices.Workshops ? item with { Value = 4_000_000m }
                        : item.Id == prices.Survey ? item with { Value = 8_000_000m }
                        : item)
                ]
            };

        var row = Assert.Single(await ListRowsAsync(
            new StubExecutionContext(SubjectId, TenantId), new FixedTenantClock(Now), prices.PricedQuotation(edit: edit)));

        Assert.Equal(new ProjectQuotationAmountDto(total, "COP"), row.Total);
    }

    // El mismo instante es el 1 de febrero en Bogotá y el 2 en Tokio: la fecha prometida y la vigencia son el 1.
    [Theory]
    [InlineData("America/Bogota", false)]
    [InlineData("Asia/Tokyo", true)]
    public async Task OverdueAndExpiredFollowTheCalendarOfTheTenant(string timeZone, bool past)
    {
        var due = new DateOnly(2027, 2, 1);
        var clock = new FixedTenantClock(new DateTimeOffset(2027, 2, 2, 3, 0, 0, TimeSpan.Zero), timeZone);
        var prices = new ProjectPricingFixtures();
        var draft = Promised(prices.PricedQuotation(), due);
        var sent = Promised(prices.PricedQuotation(), new DateOnly(2027, 1, 1));
        var sentAt = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        Seed(sent, nameof(Quotation.Status), QuotationStatus.Sent);
        Seed(sent, nameof(Quotation.SentAt), sentAt);
        Seed(sent, nameof(Quotation.ValidUntil), due);

        var rows = await ListRowsAsync(new StubExecutionContext(SubjectId, TenantId), clock, draft, sent);

        Assert.Equal((past, false), (rows[0].Overdue, rows[0].Expired));
        Assert.Null(rows[0].SentAt);
        // La enviada nunca está atrasada, aunque su fecha prometida ya pasó (CA-1).
        Assert.Equal((false, past), (rows[1].Overdue, rows[1].Expired));
        Assert.Equal((sentAt, due), (rows[1].SentAt, rows[1].ValidUntil));
    }

    // Spec 847: el detalle dice lo mismo que la fila, con el día de la empresa. A las 03:00 UTC del 2, en Bogotá todavía es el 1
    // (el día de la vigencia, que aún vale) y en Tokio ya es el 2 (enviada y vencida antes de que corra el barrido).
    [Theory]
    [InlineData("America/Bogota", false)]
    [InlineData("Asia/Tokyo", true)]
    public async Task TheDetailExpiresWithTheCalendarOfTheTenant(string timeZone, bool expired)
    {
        var clock = new FixedTenantClock(new DateTimeOffset(2027, 2, 2, 3, 0, 0, TimeSpan.Zero), timeZone);
        var sent = new ProjectPricingFixtures().PricedQuotation();
        Seed(sent, nameof(Quotation.Status), QuotationStatus.Sent);
        Seed(sent, nameof(Quotation.ValidUntil), new DateOnly(2027, 2, 1));
        var context = new StubExecutionContext(SubjectId, TenantId);

        var detail = await GetAsync(sent, context, clock: clock);
        var row = Assert.Single(await ListRowsAsync(context, clock, sent));

        Assert.Equal(("Sent", expired), (detail.Status, detail.Expired));
        Assert.Equal(expired, row.Expired);
    }

    [Theory]
    [InlineData(QuotationStatus.Expired, true)]
    [InlineData(QuotationStatus.Draft, false)]
    public async Task TheDetailOfASweptQuotationIsExpiredAndADraftIsNot(QuotationStatus status, bool expired)
    {
        var quotation = new ProjectPricingFixtures().PricedQuotation();
        Seed(quotation, nameof(Quotation.Status), status);
        Seed(quotation, nameof(Quotation.ValidUntil), new DateOnly(2020, 1, 1));

        var detail = await GetAsync(quotation, new StubExecutionContext(SubjectId, TenantId));

        Assert.Equal(expired, detail.Expired);
    }

    private static void Seed(Quotation quotation, string property, object value) =>
        typeof(Quotation).GetProperty(property)!.SetValue(quotation, value);

    private static Quotation Promised(Quotation quotation, DateOnly promisedOn)
    {
        Seed(quotation, nameof(Quotation.ProjectPlan), quotation.ProjectPlan! with { PromisedOn = promisedOn });
        return quotation;
    }

    [Theory]
    [InlineData("Other", false)]
    [InlineData("1", false)]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("created", true)]
    [InlineData("VALIDUNTIL", true)]
    public async Task AnUnknownSortIsRejectedInItsField(string? sort, bool accepted)
    {
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new ListProjectQuotationsHandler(
            new StubQuotationListRepository(), Customer(), context, FixedTenantModules.Simulated, new FixedTenantClock(Now),
            NewComposer(context));

        Task<ProjectQuotationPage> ListAsync() => handler.HandleAsync(
            new ListProjectQuotationsQuery(TenantId, null, null, null, null, sort, 1, 20), TestContext.Current.CancellationToken);

        if (accepted)
        {
            Assert.Empty((await ListAsync()).Items);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ValidationException>(ListAsync);
            Assert.Equal("sort", Assert.Single(error.Errors).PropertyName);
        }
    }

    private static async Task<ProjectQuotationDto> GetAsync(
        Quotation quotation, IExecutionContext context, ProjectRoleFacts[]? roles = null, ITenantClock? clock = null) =>
        await new GetProjectQuotationHandler(
            new StubQuotationRepository(quotation), context, FixedTenantModules.Simulated,
            NewComposer(context, roles: roles, clock: clock))
            .HandleAsync(new GetProjectQuotationQuery(TenantId, quotation.Id.Value), TestContext.Current.CancellationToken);

    // --- Tarifa por moneda (spec 2026-12-22, tarjeta 713) ---

    private static Quotation WithHours(Quotation quotation)
    {
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [
                    new ProjectPlanPhase(
                        Guid.CreateVersion7(), "Fase", false,
                        [
                            new ProjectPlanItem(
                                Guid.CreateVersion7(), "Uno", null,
                                [new ProjectPlanEstimate(Development, 16m), new ProjectPlanEstimate(Design, 4m)])
                        ])
                ],
                [],
                string.Empty,
                string.Empty),
            Estimator,
            Now);
        return quotation;
    }

    // Una cotización en dólares sugiere con la tarifa en dólares del rol (35 y 28), no con la de pesos (120000 y 110000).
    [Fact]
    public async Task ADollarQuotationSuggestsTheDollarRateOfEachRole()
    {
        ProjectRoleFacts[] catalog =
        [
            RoleFacts.Of(Development, "Desarrollo", 120_000m, false, 1, dollars: 35m),
            RoleFacts.Of(Design, "Diseño", 110_000m, false, 2, dollars: 28m),
        ];

        var detail = await GetAsync(WithHours(NewPlan("USD")), new StubExecutionContext(SubjectId, TenantId), catalog);

        var pricing = Assert.IsType<ProjectPlanPricingDto>(detail.Pricing);
        Assert.Equal(
            [
                (Development, "Desarrollo", 35m, 16m, 560m, false),
                (Design, "Diseño", 28m, 4m, 112m, false),
            ],
            pricing.Rates.Select(rate => (rate.RoleId, rate.RoleName, rate.HourlyRate, rate.Hours, rate.Suggested, rate.RateMissing)));
        Assert.Equal(672m, pricing.SuggestedTotal);
    }

    // Un rol sin tarifa en la moneda de la cotización sale en 0 y marcado, y no aporta al sugerido: la de pesos no se usa de reemplazo.
    [Fact]
    public async Task ARoleWithoutADollarRateShowsZeroAndIsMarkedMissing()
    {
        ProjectRoleFacts[] catalog =
        [
            RoleFacts.Of(Development, "Desarrollo", 120_000m, false, 1, dollars: 35m),
            RoleFacts.Of(Design, "Diseño", 110_000m, false, 2),
        ];
        var detail = await GetAsync(WithHours(NewPlan("USD")), new StubExecutionContext(SubjectId, TenantId), catalog);

        var pricing = Assert.IsType<ProjectPlanPricingDto>(detail.Pricing);
        Assert.Equal(
            [
                (Development, 35m, 560m, false),
                (Design, 0m, 0m, true),
            ],
            pricing.Rates.Select(rate => (rate.RoleId, rate.HourlyRate, rate.Suggested, rate.RateMissing)));
        Assert.Equal(560m, pricing.SuggestedTotal);
    }

    // La misma cotización en pesos sigue con la tarifa de pesos aunque el rol también tenga una en dólares.
    [Fact]
    public async Task APesoQuotationKeepsTheRateInPesosEvenWhenTheRoleHasADollarOne()
    {
        ProjectRoleFacts[] catalog =
        [
            RoleFacts.Of(Development, "Desarrollo", 120_000m, false, 1, dollars: 35m),
            RoleFacts.Of(Design, "Diseño", 110_000m, false, 2, dollars: 28m),
        ];

        var detail = await GetAsync(WithHours(NewPlan()), new StubExecutionContext(SubjectId, TenantId), catalog);

        var pricing = Assert.IsType<ProjectPlanPricingDto>(detail.Pricing);
        Assert.Equal([120_000m, 110_000m], pricing.Rates.Select(rate => rate.HourlyRate));
        Assert.All(pricing.Rates, rate => Assert.False(rate.RateMissing));
        Assert.Equal(2_360_000m, pricing.SuggestedTotal);
    }

    // A-5: una tarifa ya congelada no cambia porque la configuración tenga ahora otra en la moneda de la cotización, ni se marca como faltante.
    [Fact]
    public async Task AFrozenRateDoesNotChangeNorIsMissingWhenTheSettingsLackOrChangeTheDollarRate()
    {
        var quotation = NewPlan("USD");
        quotation.ReplaceProjectPlanScope(_prices.UnpricedScope(), Estimator, Now);
        quotation.SubmitProjectScope(Estimator, Now);
        quotation.ApplyProjectPricing(
            _prices.Edit(), null, null, MunicipalContext.None, _prices.ServiceTypes, Lead, Now);
        ProjectRoleFacts[] catalog =
        [
            RoleFacts.Of(_prices.DevelopmentRole, "Desarrollo", 999_000m, false, 1, dollars: 35m),
            RoleFacts.Of(_prices.DesignRole, "Diseño", 998_000m, false, 2),
        ];

        var detail = await GetAsync(quotation, new StubExecutionContext(SubjectId, TenantId), catalog);

        var pricing = Assert.IsType<ProjectPlanPricingDto>(detail.Pricing);
        // El alcance de la fixture sólo estima horas de Desarrollo: su tarifa congelada (120000) no es la de la configuración (999000 ni 35).
        var rate = Assert.Single(pricing.Rates);
        Assert.Equal((_prices.DevelopmentRole, 120_000m, false), (rate.RoleId, rate.HourlyRate, rate.RateMissing));
    }

    // --- Una tarifa faltante no se congela como 0 (tarjeta 713) ---

    private ProjectRoleFacts[] CatalogWith(decimal developmentPesos, decimal? developmentDollars) =>
    [
        RoleFacts.Of(_prices.DevelopmentRole, "Desarrollo", developmentPesos, false, 1, developmentDollars),
        RoleFacts.Of(_prices.DesignRole, "Diseño", 110_000m, false, 2, 28m),
    ];

    private SaveProjectPricingRequest PricingWithDevelopmentRate(
        decimal rate, string currency, QuotationBillingAccountRequest? account = null)
    {
        var request = PricingRequest(currency, account);
        return request with
        {
            Rates = [new ProjectRoleRateRequest(_prices.DevelopmentRole, rate), new ProjectRoleRateRequest(_prices.DesignRole, 28m)],
        };
    }

    private async Task<ProjectPlanPricingDto> SaveWithCatalogAsync(
        Quotation quotation, ProjectRoleFacts[] catalog, SaveProjectPricingRequest request,
        StubQuotationCompanyLookup companies, TokenAwareQuotationsUnitOfWork? unitOfWork = null)
    {
        var handler = NewPricingHandler(
            _prices, quotation, new StubProjectServiceTypeDirectory(ConfiguredTypes()),
            new StubQuotationProductPricingLookup(CatalogVariants()), companies,
            new StubExecutionContext(SubjectId, TenantId), unitOfWork, roles: catalog);
        var saved = await handler.HandleAsync(
            new SaveProjectPricingCommand(TenantId, quotation.Id.Value, quotation.Version, request),
            TestContext.Current.CancellationToken);
        return saved.Pricing!;
    }

    private async Task PreviewWithCatalogAsync(
        Quotation quotation, ProjectRoleFacts[] catalog, SaveProjectPricingRequest request, StubQuotationCompanyLookup companies)
    {
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new PreviewProjectPricingHandler(
            new StubQuotationRepository(quotation), companies, new StubQuotationProductPricingLookup(CatalogVariants()),
            new StubProjectServiceTypeDirectory(ConfiguredTypes()), new StubProjectRoleDirectory(catalog),
            new StubQuotationWithholdingLookup(), new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            new FixedTenantClock(Now), new StubMembershipDirectory(Lead.Value), context, new FixedClock(Now),
            FixedTenantModules.Simulated, new ProjectPricingValidator(), NewComposer(context, roles: catalog));
        await handler.HandleAsync(
            new PreviewProjectPricingQuery(TenantId, quotation.Id.Value, request), TestContext.Current.CancellationToken);
    }

    private static StubQuotationCompanyLookup NoCompanies() => new(new Dictionary<Guid, QuotationCompanyRef>());

    [Fact]
    public async Task ADollarDocumentRejectsAZeroRateForARoleWithoutADollarRateInSaveAndPreview()
    {
        var company = Guid.CreateVersion7();
        var account = new QuotationBillingAccountRequest(company, "Bancolombia", "000123", "USD");
        var request = PricingWithDevelopmentRate(0m, "USD", account);
        var catalog = CatalogWith(120_000m, null);
        var quotation = InPricing();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        var saving = await Assert.ThrowsAsync<ValidationException>(() =>
            SaveWithCatalogAsync(quotation, catalog, request, CompanyWithAccount(company, "USD"), unitOfWork));
        var previewing = await Assert.ThrowsAsync<ValidationException>(() =>
            PreviewWithCatalogAsync(InPricing(), catalog, request, CompanyWithAccount(company, "USD")));

        foreach (var error in new[] { saving, previewing })
        {
            var failure = Assert.Single(error.Errors);
            Assert.Equal(
                ("Rates[0].HourlyRate", "Escribe la tarifa de este rol en USD: la configuración no tiene una en esa moneda."),
                (failure.PropertyName, failure.ErrorMessage));
        }

        Assert.Equal(0, unitOfWork.Saves);
        Assert.Null(quotation.ProjectPricing);
    }

    [Fact]
    public async Task AWrittenRateForARoleWithoutADollarRateIsSaved()
    {
        var company = Guid.CreateVersion7();
        var account = new QuotationBillingAccountRequest(company, "Bancolombia", "000123", "USD");

        var pricing = await SaveWithCatalogAsync(
            InPricing(), CatalogWith(120_000m, null), PricingWithDevelopmentRate(35m, "USD", account), CompanyWithAccount(company, "USD"));

        var rate = Assert.Single(pricing.Rates);
        Assert.Equal((35m, false), (rate.HourlyRate, rate.RateMissing));
    }

    [Fact]
    public async Task AZeroRateThatTheSettingsSayInThatCurrencyIsSaved()
    {
        var pricing = await SaveWithCatalogAsync(
            InPricing(), CatalogWith(0m, null), PricingWithDevelopmentRate(0m, "COP"), NoCompanies());

        Assert.Equal(0m, Assert.Single(pricing.Rates).HourlyRate);
    }

    [Fact]
    public async Task AZeroRateAlreadyFrozenInThatCurrencyIsSavedEvenWithoutOneInTheSettings()
    {
        var quotation = InPricing();
        await SaveWithCatalogAsync(quotation, CatalogWith(0m, null), PricingWithDevelopmentRate(0m, "COP"), NoCompanies());
        ProjectRoleFacts[] withoutPesos =
        [
            new(_prices.DevelopmentRole, "Desarrollo", new Dictionary<string, decimal> { ["USD"] = 35m }, false, 1),
            RoleFacts.Of(_prices.DesignRole, "Diseño", 110_000m, false, 2),
        ];

        var pricing = await SaveWithCatalogAsync(quotation, withoutPesos, PricingWithDevelopmentRate(0m, "COP"), NoCompanies());

        var rate = Assert.Single(pricing.Rates);
        Assert.Equal((0m, false), (rate.HourlyRate, rate.RateMissing));
    }

    [Fact]
    public async Task AZeroFrozenInTheOldCurrencyDoesNotPassWhenTheAccountChangesTheCurrency()
    {
        var company = Guid.CreateVersion7();
        var account = new QuotationBillingAccountRequest(company, "Bancolombia", "000123", "USD");
        var quotation = InPricing();
        await SaveWithCatalogAsync(quotation, CatalogWith(0m, null), PricingWithDevelopmentRate(0m, "COP"), NoCompanies());

        var error = await Assert.ThrowsAsync<ValidationException>(() => SaveWithCatalogAsync(
            quotation, CatalogWith(0m, null), PricingWithDevelopmentRate(0m, "USD", account), CompanyWithAccount(company, "USD")));

        Assert.Equal("Rates[0].HourlyRate", Assert.Single(error.Errors).PropertyName);
        Assert.Equal("COP", quotation.Currency);
    }
}
