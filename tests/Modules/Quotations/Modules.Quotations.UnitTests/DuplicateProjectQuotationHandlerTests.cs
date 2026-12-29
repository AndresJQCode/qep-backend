using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Duplicar una cotización de proyecto (spec 794). Sólo se doblan los puertos del módulo, como en las pruebas vecinas.
/// </summary>
public sealed class DuplicateProjectQuotationHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid Duplicator = Guid.CreateVersion7();
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly MemberId Estimator = new(Guid.CreateVersion7());
    private static readonly Guid Development = Guid.CreateVersion7();
    private static readonly Guid Design = Guid.CreateVersion7();
    private static readonly Guid EstimationTask = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private static ProjectRoleFacts[] Roles =>
    [
        RoleFacts.Of(Development, "Desarrollo", 120_000m, false, 1),
        RoleFacts.Of(Design, "Diseño", 110_000m, false, 2),
    ];

    private static ProjectPlanScope PricedScope(Guid? role = null) =>
        ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    Guid.CreateVersion7(), "Fase uno", false,
                    [
                        new ProjectPlanItem(
                            Guid.CreateVersion7(), "Prototipo", "Con tres pantallas",
                            [new ProjectPlanEstimate(role ?? Development, 12.5m), new ProjectPlanEstimate(Design, 4m)],
                            Guid.CreateVersion7(), 800_000m),
                    ],
                    5_000_000m,
                    10),
            ],
            [new ProjectPlanItem(Guid.CreateVersion7(), "Talleres", null, [new ProjectPlanEstimate(Development, 6m)], null, 90_000m)],
            "Supuestos",
            "Exclusiones");

    /// <summary>Un original con precio, fecha prometida, vigencia, envío y tarea de estimación.</summary>
    private static Quotation Original(
        string currency = "COP", Guid? role = null, string number = "QUO-2026-0009", MemberId? createdBy = null)
    {
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, number, ClientId, Lead,
            new ProjectPlanHeader("Portal de pacientes", "Un portal para agendar citas", Estimator.Value, new DateOnly(2027, 3, 1)),
            currency, false, [], createdBy ?? Lead, Now, PricedScope(role));
        quotation.AssignEstimationTask(EstimationTask, Estimator, Lead, Now);
        // Lo que aquí no se alcanza por el dominio se siembra como lo materializa EF, por la propiedad.
        typeof(Quotation).GetProperty(nameof(Quotation.ValidUntil))!.SetValue(quotation, new DateOnly(2027, 1, 31));
        typeof(Quotation).GetProperty(nameof(Quotation.SentAt))!.SetValue(quotation, Now);
        return quotation;
    }

    private sealed class Harness
    {
        public Harness(Quotation original)
        {
            Original = original;
            Repository = new StubQuotationRepository(original);
        }

        public Quotation Original { get; }

        public StubQuotationRepository Repository { get; }

        public TokenAwareQuotationsUnitOfWork UnitOfWork { get; } = new();

        public RecordingQuotationAuditPublisher Audit { get; } = new();

        public SequentialQuotationNumberGenerator Numbers { get; } = new();

        public StubQuotationCustomerLookup Customers { get; set; } = Customer();

        public IQuotationsUnitOfWork? OtherUnitOfWork { get; set; }

        public IExecutionContext Context { get; set; } = new StubExecutionContext(SubjectId, TenantId);

        public FixedTenantModules Modules { get; set; } = FixedTenantModules.Simulated;

        public Guid[] Eligible { get; set; } = [Lead.Value, Estimator.Value, Duplicator];

        public ProjectRoleFacts[] Catalog { get; set; } = Roles;

        public Task<ProjectQuotationDto> DuplicateAsync(
            DuplicateProjectQuotationRequest request, Guid? tenantId = null, Guid? quotationId = null)
        {
            var unitOfWork = OtherUnitOfWork ?? UnitOfWork;
            var opening = new ProjectQuotationOpening(
                Repository, unitOfWork, Audit, Customers, new FixedTenantDefaultCurrency(),
                new StubQuotationWithholdingLookup(), Numbers, new DefaultNumberingFormats(), new FixedTenantClock(Now), Context);
            var composer = new ProjectQuotationComposer(
                Customers, new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"),
                new StubProjectRoleDirectory(Catalog), Modules, new StubMembershipDirectory(Duplicator), Context,
                new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()), new StubQuotationProjectLookup(),
                new StubProjectApprovalLinks(), new FixedTenantClock(Now));
            var handler = new DuplicateProjectQuotationHandler(
                Repository, opening, new StubQuotationProjectMembers(Eligible), new StubMembershipDirectory(Duplicator), Context,
                Modules, new DuplicateProjectQuotationValidator(), composer);
            return handler.HandleAsync(
                new DuplicateProjectQuotationCommand(tenantId ?? TenantId, quotationId ?? Original.Id.Value, request),
                TestContext.Current.CancellationToken);
        }
    }

    private static StubQuotationCustomerLookup Customer(bool active = true, bool unresolvable = false) =>
        new(new QuotationCustomerRef(ClientId, TenantId, "CUC-1", active, "Ferretería El Tornillo", null, null, false, false))
        {
            Unresolvable = unresolvable,
        };

    private static DuplicateProjectQuotationRequest Request(string? name = null, Guid? customerId = null) =>
        new(Guid.CreateVersion7(), name, customerId);

    private static (string, string?, decimal)[] HoursByItem(Quotation quotation) =>
    [
        .. quotation.ProjectPlan!.Scope.Phases.SelectMany(phase => phase.Items).Concat(quotation.ProjectPlan.Scope.Items)
            .SelectMany(item => item.Estimates.Select(estimate => (item.Text, (string?)estimate.RoleId.ToString(), estimate.Hours)))
    ];

    private static Guid[] Ids(Quotation quotation) =>
    [
        .. quotation.ProjectPlan!.Scope.Phases.Select(phase => phase.Id),
        .. quotation.ProjectPlan.Scope.Phases.SelectMany(phase => phase.Items).Concat(quotation.ProjectPlan.Scope.Items)
            .Select(item => item.Id),
    ];

    [Fact]
    public async Task TheCopyIsBornEstimatingWithTheHeaderAndTheScope()
    {
        var harness = new Harness(Original());

        var dto = await harness.DuplicateAsync(Request());

        var copy = Assert.Single(harness.Repository.Added);
        Assert.Equal(dto.Id, copy.Id.Value);
        Assert.NotEqual(harness.Original.Id, copy.Id);
        Assert.NotEqual("QUO-2026-0009", copy.QuotationNumber);
        Assert.Equal((ProjectQuotationStage.Estimating, QuotationStatus.Draft, 1L), (copy.ProjectStage, copy.Status, copy.Version));
        Assert.Equal(
            ("Portal de pacientes", "Un portal para agendar citas", ClientId, Lead.Value, Estimator.Value),
            (dto.Name, dto.ClientRequest, dto.ClientId, dto.LeadMemberId, dto.EstimatorMemberId));
        Assert.Equal(HoursByItem(harness.Original), HoursByItem(copy));
        Assert.Equal(("Supuestos", "Exclusiones"), (copy.ProjectPlan!.Scope.Assumptions, copy.ProjectPlan.Scope.Exclusions));
        Assert.Empty(Ids(copy).Intersect(Ids(harness.Original)));
        Assert.Equal(
            ((DateOnly?)null, (DateOnly?)null, (DateTimeOffset?)null, (Guid?)null),
            (dto.PromisedOn, copy.ValidUntil, copy.SentAt, copy.ProjectEstimationTaskId));
        Assert.Null(copy.ProjectApproval);
        Assert.Null(copy.ProjectPricing);
        Assert.All(copy.ProjectPlan.Scope.Phases, phase => Assert.Null(phase.Price));
        Assert.All(
            copy.ProjectPlan.Scope.Phases.SelectMany(phase => phase.Items).Concat(copy.ProjectPlan.Scope.Items),
            item => Assert.Equal(((Guid?)null, (decimal?)null), (item.ServiceTypeId, item.Value)));
    }

    [Fact]
    public async Task TheCopyKeepsTheDurationOfEachPhase()
    {
        var harness = new Harness(Original());

        var dto = await harness.DuplicateAsync(Request());

        var copy = Assert.Single(harness.Repository.Added);
        Assert.Equal(dto.Id, copy.Id.Value);
        Assert.Equal(10, Assert.Single(copy.ProjectPlan!.Scope.Phases).DurationBusinessDays);
    }

    /// <summary>Un original con precio guardado, plan de pagos, vista del cliente y aprobación, todo por el dominio.</summary>
    private static Quotation ApprovedOriginal(ProjectPricingFixtures prices)
    {
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0009", ClientId, Lead,
            new ProjectPlanHeader("Portal de pacientes", "Un portal para agendar citas", Estimator.Value, null),
            "COP", false, [], Lead, Now);
        quotation.ReplaceProjectPlanScope(prices.UnpricedScope(), Estimator, Now);
        quotation.SubmitProjectScope(Estimator, Now);
        quotation.ApplyProjectPricing(
            prices.Edit(
            [
                ProjectPricingFixtures.Percent("Al aprobar", 40m),
                ProjectPricingFixtures.Percent("Al cierre", 60m, ProjectMilestoneTrigger.Closing),
            ]),
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(),
                BankName = "Banco de pruebas",
                AccountNumber = "000123",
                Currency = "COP",
                Country = "CO",
                ChargesVat = true,
            },
            new DateOnly(2027, 1, 20), MunicipalContext.None, prices.ServiceTypes, Lead, Now);
        quotation.SetProjectClientView(
            new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: true, ShowSchedule: true), Lead, Now);
        quotation.MarkProjectReady(Lead, Now);
        quotation.ApproveProject(
            new DateOnly(2026, 12, 25), ProjectApprovalChannel.Meeting, new HashSet<Guid>(), Lead, Now);
        return quotation;
    }

    [Fact]
    public async Task NeitherThePriceNorTheApprovalOfTheOriginalReachTheCopy()
    {
        var prices = new ProjectPricingFixtures();
        var original = ApprovedOriginal(prices);
        Assert.NotEmpty(original.ProjectPricing!.Milestones);
        Assert.NotNull(original.ProjectApproval);
        Assert.NotEmpty(original.Items);
        Assert.True(original.ProjectPricing.ClientView.ShowSchedule);
        var harness = new Harness(original)
        {
            Catalog =
            [
                RoleFacts.Of(prices.DevelopmentRole, "Desarrollo", 120_000m, false, 1),
                RoleFacts.Of(prices.DesignRole, "Diseño", 110_000m, false, 2),
            ],
        };

        await harness.DuplicateAsync(Request());

        var copy = Assert.Single(harness.Repository.Added);
        Assert.Null(copy.ProjectPricing);
        // Spec 798: «mostrar la duración» es del cliente del original; la copia nace con él apagado.
        Assert.False(ProjectPricingFixtures.ClientViewOf(copy).Settings.ShowSchedule);
        Assert.Null(copy.ProjectApproval);
        Assert.Null(copy.ValidUntil);
        Assert.Empty(copy.Items);
        Assert.Equal((0m, QuotationStatus.Draft), (copy.Total, copy.Status));
        Assert.All(copy.ProjectPlan!.Scope.Phases, phase => Assert.Null(phase.Price));
        Assert.All(
            copy.ProjectPlan.Scope.Phases.SelectMany(phase => phase.Items),
            item => Assert.Equal(((Guid?)null, (decimal?)null), (item.ServiceTypeId, item.Value)));
    }

    [Fact]
    public async Task EditingTheCopyLeavesTheOriginalAlone()
    {
        var harness = new Harness(Original());
        var before = (harness.Original.ProjectPlan!.Scope, harness.Original.ProjectPlan.Name, harness.Original.Version);
        await harness.DuplicateAsync(Request());
        var copy = Assert.Single(harness.Repository.Added);

        copy.ReplaceProjectPlanScope(ProjectPlanScope.Empty, Estimator, Now);
        copy.UpdateProjectPlanHeader(
            new ProjectPlanHeader("Otro nombre", "Otro pedido", Estimator.Value, null), Lead, Lead, Now, tasksAvailable: true);

        Assert.Equal(before, (harness.Original.ProjectPlan.Scope, harness.Original.ProjectPlan.Name, harness.Original.Version));
    }

    [Fact]
    public async Task ANameAndACustomerReplaceThoseOfTheOriginal()
    {
        var otherClient = Guid.CreateVersion7();

        var replaced = await new Harness(Original()).DuplicateAsync(Request("  Portal de médicos  ", otherClient));
        var kept = await new Harness(Original()).DuplicateAsync(Request());

        Assert.Equal(("Portal de médicos", otherClient), (replaced.Name, replaced.ClientId));
        Assert.Equal(("Portal de pacientes", ClientId), (kept.Name, kept.ClientId));
    }

    [Fact]
    public async Task TheHistoryNamesTheOriginalAndTheAuditSaysDuplicated()
    {
        var harness = new Harness(Original());

        await harness.DuplicateAsync(Request());

        var entry = Assert.Single(harness.Repository.HistoryEntries);
        Assert.Equal(
            (QuotationHistoryEventType.Created,
                "Cotización creada duplicando QUO-2026-0009, para Ferretería El Tornillo, en COP."),
            (entry.EventType, entry.Details));
        Assert.Equal(["quotation.project.duplicated"], harness.Audit.Actions);
    }

    [Fact]
    public async Task TheCopyUsesTheDefaultCurrencyOfTheTenant()
    {
        var harness = new Harness(Original("USD"));

        await harness.DuplicateAsync(Request());

        Assert.Equal("COP", Assert.Single(harness.Repository.Added).Currency);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ALeadOrEstimatorWhoIsNoLongerEligibleBecomesWhoDuplicates(bool leadStays, bool estimatorStays)
    {
        var harness = new Harness(Original());
        harness.Eligible =
        [
            Duplicator,
            .. leadStays ? [Lead.Value] : Array.Empty<Guid>(),
            .. estimatorStays ? [Estimator.Value] : Array.Empty<Guid>(),
        ];

        var dto = await harness.DuplicateAsync(Request());

        Assert.Equal(
            (leadStays ? Lead.Value : Duplicator, estimatorStays ? Estimator.Value : Duplicator),
            (dto.LeadMemberId, dto.EstimatorMemberId));
    }

    [Fact]
    public async Task TheSameRequestReturnsTheSameCopyWithoutSaving()
    {
        var harness = new Harness(Original());
        var request = Request();
        var first = await harness.DuplicateAsync(request);
        harness.Repository.Stored.Add(Assert.Single(harness.Repository.Added));
        harness.Customers = Customer(active: false);

        var second = await harness.DuplicateAsync(request with { Name = "Otro nombre" });

        Assert.Equal((first.Id, first.QuotationNumber, first.Name), (second.Id, second.QuotationNumber, second.Name));
        Assert.Equal((1, 1), (harness.UnitOfWork.Saves, harness.Numbers.Calls));
    }

    [Fact]
    public async Task LosingTheRaceReturnsTheWinner()
    {
        var harness = new Harness(Original());
        var request = Request();
        var winner = Original(number: "QUO-2026-0010");
        winner.AssignExternalKey($"project-duplicate:{harness.Original.Id.Value}:{request.ClientRequestId}");
        var unitOfWork = new LosingUnitOfWork(harness.Repository, winner);
        harness.OtherUnitOfWork = unitOfWork;

        var dto = await harness.DuplicateAsync(request);

        Assert.Equal((winner.Id.Value, "QUO-2026-0010"), (dto.Id, dto.QuotationNumber));
        Assert.True(unitOfWork.Discards > 0, "Lo que quedó pendiente del intento perdido se descarta.");
    }

    [Fact]
    public async Task DuplicatingPastTheHourlyLimitIsRejectedWithoutSaving()
    {
        var harness = new Harness(Original());
        harness.Repository.StoreProjectPlans(TenantId, new MemberId(Duplicator), Now.AddMinutes(-45), 30);

        await Assert.ThrowsAsync<ProjectQuotationCreationLimitException>(() => harness.DuplicateAsync(Request()));

        Assert.Empty(harness.Repository.Added);
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    [Fact]
    public async Task ARetryPastTheLimitStillReturnsItsCopy()
    {
        var harness = new Harness(Original());
        var request = Request();
        harness.Repository.StoreProjectPlans(TenantId, new MemberId(Duplicator), Now.AddMinutes(-45), 29);
        // La copia es la trigésima alta de quien reintenta: el cupo está lleno.
        var copy = Original(number: "QUO-2026-0010", createdBy: new MemberId(Duplicator));
        copy.AssignExternalKey($"project-duplicate:{harness.Original.Id.Value}:{request.ClientRequestId}");
        harness.Repository.Stored.Add(copy);

        var dto = await harness.DuplicateAsync(request);

        Assert.Equal((copy.Id.Value, "QUO-2026-0010"), (dto.Id, dto.QuotationNumber));
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    [Fact]
    public async Task LosingTheRaceOnTheLastSlotReturnsTheWinner()
    {
        var harness = new Harness(Original());
        var request = Request();
        harness.Repository.StoreProjectPlans(TenantId, new MemberId(Duplicator), Now.AddMinutes(-45), 30);
        var winner = Original(number: "QUO-2026-0010");
        winner.AssignExternalKey($"project-duplicate:{harness.Original.Id.Value}:{request.ClientRequestId}");
        harness.Repository.AppearsAfterFirstKeyLookup = winner;
        harness.OtherUnitOfWork = new LosingUnitOfWork(harness.Repository, winner);

        var dto = await harness.DuplicateAsync(request);

        Assert.Equal((winner.Id.Value, "QUO-2026-0010"), (dto.Id, dto.QuotationNumber));
    }

    [Fact]
    public async Task TheSameKeyOnAnotherOriginalMakesItsOwnCopy()
    {
        var harness = new Harness(Original());
        var other = Original(number: "QUO-2026-0010");
        harness.Repository.Stored.Add(other);
        var request = Request();
        var first = await harness.DuplicateAsync(request);
        harness.Repository.Stored.Add(Assert.Single(harness.Repository.Added));

        var second = await harness.DuplicateAsync(request, quotationId: other.Id.Value);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, harness.Repository.Added.Count);
    }

    [Fact]
    public async Task WithoutManageOrInAnotherTenantIsForbiddenBeforeAnything()
    {
        // Un original sin plan sería 404: el 403 tiene que ganar.
        var withoutPlan = WithoutPlan();
        var withoutManage = new Harness(withoutPlan)
        {
            Context = new StubExecutionContext(SubjectId, TenantId, QuotationsPermissions.ProjectManage),
        };
        var otherTenant = new Harness(withoutPlan);

        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() => withoutManage.DuplicateAsync(Request()));
        var foreign = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => otherTenant.DuplicateAsync(Request(), tenantId: Guid.CreateVersion7()));

        Assert.Equal(("authorization.denied", "authorization.denied"), (denied.Code, foreign.Code));
        Assert.Equal((0, 0), (withoutManage.UnitOfWork.Saves, otherTenant.UnitOfWork.Saves));
    }

    [Fact]
    public async Task WithTheModuleOffIsModuleNotEnabled()
    {
        var harness = new Harness(Original())
        {
            Modules = new FixedTenantModules(
                TenantModuleSet.FromStored(TenantModuleKeys.All.Except([TenantModuleKeys.Projects]))),
        };

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => harness.DuplicateAsync(Request()));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AQuotationWithoutAPlanIsNotFound()
    {
        var harness = new Harness(WithoutPlan());

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => harness.DuplicateAsync(Request()));

        Assert.Equal("quotation.quotation.not_found", error.Code);
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    [Theory]
    [InlineData(true, true, "quotation.quotation.client_not_found")]
    [InlineData(true, false, "quotation.quotation.client_not_found")]
    [InlineData(false, true, "quotation.quotation.client_inactive")]
    [InlineData(false, false, "quotation.quotation.client_inactive")]
    public async Task AnUnusableClientMarksCustomerId(bool unknown, bool fromTheBody, string code)
    {
        var harness = new Harness(Original())
        {
            Customers = unknown ? Customer(unresolvable: true) : Customer(active: false),
        };

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => harness.DuplicateAsync(Request(customerId: fromTheBody ? Guid.CreateVersion7() : null)));

        Assert.Equal(code, error.Code);
        Assert.Equal(["CustomerId"], error.FieldErrors.Keys);
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    // El cliente se borra o se fusiona entre la comprobación y el guardado: el candado de la unidad de trabajo responde sin
    // campo, y la pantalla tiene que seguir marcando el selector.
    [Fact]
    public async Task AClientThatDisappearsWhileSavingStillMarksCustomerId()
    {
        var harness = new Harness(Original()) { OtherUnitOfWork = new TokenAwareQuotationsUnitOfWork(ClientGoneOnSave()) };

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => harness.DuplicateAsync(Request()));

        Assert.Equal("quotation.quotation.client_not_found", error.Code);
        var marked = Assert.Single(error.FieldErrors);
        Assert.Equal(("CustomerId", "El cliente no existe en tu empresa."), (marked.Key, Assert.Single(marked.Value)));
        Assert.Equal("El cliente no existe en tu empresa.", error.Message);
    }

    /// <summary>Lo que lanza <c>QuotationsUnitOfWork</c> bajo el candado de referencias del cliente.</summary>
    private static QuotationsDomainException ClientGoneOnSave() =>
        new("quotation.quotation.client_not_found", "Client 'x' was not found in this tenant.");

    [Fact]
    public async Task AnArchivedRoleIsCopiedAndCanStillBeSaved()
    {
        var archived = RoleFacts.Of(Guid.CreateVersion7(), "Soporte", 90_000m, true, 3);
        var other = RoleFacts.Of(Guid.CreateVersion7(), "Datos", 95_000m, true, 4);
        var harness = new Harness(Original(role: archived.Id)) { Catalog = [.. Roles, archived, other] };

        var dto = await harness.DuplicateAsync(Request());

        var hours = Assert.Single(dto.Progress.HoursByRole, role => role.RoleId == archived.Id);
        Assert.Equal(("Soporte", 12.5m), (hours.RoleName, hours.Hours));
        var copy = Assert.Single(harness.Repository.Added);

        var kept = await SaveScopeAsync(copy, archived.Id, harness.Catalog);
        var rejected = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => SaveScopeAsync(copy, other.Id, harness.Catalog));

        Assert.Equal(2L, kept.Version);
        Assert.Equal("quotation.project.role_invalid", rejected.Code);
    }

    private static Quotation WithoutPlan() =>
        Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0002", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now);

    private static Task<ProjectQuotationDto> SaveScopeAsync(Quotation quotation, Guid roleId, ProjectRoleFacts[] roles)
    {
        var context = new StubExecutionContext(SubjectId, TenantId);
        var composer = new ProjectQuotationComposer(
            Customer(), new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"), new StubProjectRoleDirectory(roles),
            FixedTenantModules.Simulated, new StubMembershipDirectory(Duplicator), context,
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()), new StubQuotationProjectLookup(),
            new StubProjectApprovalLinks(), new FixedTenantClock(Now));
        var handler = new SaveProjectScopeHandler(
            new StubQuotationRepository(quotation), new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher(),
            new RecordingQuotationLifecycleEventPublisher(), new StubProjectRoleDirectory(roles),
            new StubMembershipDirectory(Duplicator), context, new FixedClock(Now), FixedTenantModules.Simulated,
            new ProjectPlanScopeValidator(), composer);
        var scope = new SaveProjectScopeRequest(
            [], [new ProjectPlanItemRequest(Guid.CreateVersion7(), "Ítem", null, [new(roleId, 4m)])], string.Empty, string.Empty);
        return handler.HandleAsync(
            new SaveProjectScopeCommand(TenantId, quotation.Id.Value, quotation.Version, scope),
            TestContext.Current.CancellationToken);
    }

    /// <summary>Otra petición con la misma clave guarda primero: la ganadora queda confirmada y este guardado choca.</summary>
    private sealed class LosingUnitOfWork(StubQuotationRepository repository, Quotation winner) : IQuotationsUnitOfWork
    {
        public int Discards { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            repository.Stored.Add(winner);
            throw new QuotationsDomainException(ExternalQuotationErrors.ExternalKeyTaken, "Otra petición guardó primero.");
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IQuotationsTransaction>(new NoOpQuotationsTransaction());

        public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void DiscardPendingChanges() => Discards++;
    }
}
