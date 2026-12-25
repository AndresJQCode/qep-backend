using BuildingBlocks.Domain;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La cotización de proyecto con plan (spec 2026-12-15 §2): nace en borrador y en estimación, cada cambio sube la
/// versión y las transiciones de etapa se rechazan fuera de turno.
/// </summary>
public sealed class ProjectPlanQuotationTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly MemberId OtherLead = new(Guid.CreateVersion7());
    private static readonly MemberId Estimator = new(Guid.CreateVersion7());
    private static readonly Guid Development = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static ProjectPlanHeader Header(Guid? estimator = null) =>
        new("Portal de pacientes", "Un portal para agendar citas", estimator ?? Estimator.Value, new DateOnly(2027, 2, 1));

    private static Quotation NewPlan() =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, Lead, Header(), "COP", false, [], Lead, Now);

    private static ProjectPlanScope CompleteScope(string phaseName = "Descubrimiento") =>
        ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    Guid.CreateVersion7(), phaseName, false,
                    [new ProjectPlanItem(Guid.CreateVersion7(), "Talleres", null, [new ProjectPlanEstimate(Development, 8m)])])
            ],
            [],
            "Supuestos",
            string.Empty);

    // Las opciones con que la base guarda el jsonb del plan (QuotationsDbContext.ProjectPlanJson).
    private static readonly System.Text.Json.JsonSerializerOptions StoredPlanJson =
        new(System.Text.Json.JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

    private static void SeedPlan(Quotation quotation, ProjectPlan plan) =>
        typeof(Quotation).GetProperty(nameof(Quotation.ProjectPlan))!.SetValue(quotation, plan);

    private static QuotationsDomainException Rejected(Action action) =>
        Assert.Throws<QuotationsDomainException>(action);

    [Fact]
    public void CreateProjectPlanIsBornDraftEstimatingWithoutScopeOrLines()
    {
        var quotation = NewPlan();

        Assert.Equal(QuotationKind.Project, quotation.Kind);
        Assert.True(quotation.HasProjectPlan);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Equal(ProjectQuotationStage.Estimating, quotation.ProjectStage);
        Assert.Equal("Portal de pacientes", quotation.ProjectName);
        Assert.Equal(Estimator, quotation.ProjectEstimatorId);
        Assert.Equal(Lead, quotation.AdvisorId);
        Assert.Empty(quotation.Items);
        Assert.Null(quotation.ValidUntil);
        Assert.Equal(1, quotation.Version);
        Assert.False(quotation.RequiresShipping);
        Assert.Equal(ProjectPlanScope.Empty, quotation.ProjectPlan!.Scope);
    }

    [Fact]
    public void AProjectPlanCanBeBornWithItsScopeInVersionOne()
    {
        var scope = ProjectPlanScope.Create(
            [],
            [new ProjectPlanItem(Guid.CreateVersion7(), "Talleres", null, [new ProjectPlanEstimate(Development, 6m)])],
            "Supuestos",
            string.Empty);

        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0002", ClientId, Lead, Header(), "COP", false, [], Lead, Now, scope);

        Assert.Equal(1, quotation.Version);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Equal(ProjectQuotationStage.Estimating, quotation.ProjectStage);
        Assert.Equal(scope, quotation.ProjectPlan!.Scope);
        Assert.Null(quotation.ProjectPricing);
        Assert.Null(quotation.ValidUntil);
        Assert.Null(quotation.ProjectEstimationTaskId);
        Assert.Null(quotation.BillingAccount);
        Assert.Empty(quotation.Items);
    }

    [Fact]
    public void UpdateHeaderChangesTheLeadAndBumpsTheVersion()
    {
        var quotation = NewPlan();
        var otherEstimator = Guid.CreateVersion7();

        quotation.UpdateProjectPlanHeader(
            new ProjectPlanHeader("Portal nuevo", "Otro pedido", otherEstimator, null), OtherLead, OtherLead, Now.AddMinutes(1), tasksAvailable: true);

        Assert.Equal(OtherLead, quotation.AdvisorId);
        Assert.Equal("Portal nuevo", quotation.ProjectName);
        Assert.Equal("Otro pedido", quotation.ProjectPlan!.ClientRequest);
        Assert.Equal(otherEstimator, quotation.ProjectPlan.EstimatorMemberId);
        Assert.Equal(new MemberId(otherEstimator), quotation.ProjectEstimatorId);
        Assert.Null(quotation.ProjectPlan.PromisedOn);
        Assert.Equal(2, quotation.Version);
        Assert.Equal(OtherLead, quotation.UpdatedBy);
        Assert.Equal(Now.AddMinutes(1), quotation.UpdatedAt);
    }

    [Fact]
    public void UpdateHeaderOnAVoidedQuotationIsNotEditable()
    {
        var quotation = NewPlan();
        quotation.Void(Lead, Now);

        var error = Rejected(() => quotation.UpdateProjectPlanHeader(Header(), Lead, Lead, Now, tasksAvailable: true));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
    }

    [Fact]
    public void ReplacingTheScopeKeepsPricingAndBumpsTheVersion()
    {
        var quotation = NewPlan();
        var phaseId = Guid.CreateVersion7();
        var itemId = Guid.CreateVersion7();
        var serviceType = Guid.CreateVersion7();
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(phaseId, "Fase", false, [new ProjectPlanItem(itemId, "Ítem", null, [])])],
                [],
                string.Empty,
                string.Empty),
            Estimator,
            Now);
        Assert.Equal(2, quotation.Version);

        // Nadie escribe precios hasta la rebanada 4: se siembran como los materializa EF, por la propiedad.
        var saved = quotation.ProjectPlan!.Scope;
        var seeded = saved with
        {
            Phases =
            [
                saved.Phases[0] with
                {
                    Price = 900m,
                    Items = [saved.Phases[0].Items[0] with { ServiceTypeId = serviceType, Value = 400m }]
                }
            ]
        };
        SeedPlan(quotation, quotation.ProjectPlan with { Scope = seeded });

        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(phaseId, "Renombrada", false, [new ProjectPlanItem(itemId, "Ítem", "Con detalle", [new ProjectPlanEstimate(Development, 3m)])])],
                [],
                "Supuestos",
                string.Empty),
            Estimator,
            Now.AddMinutes(2));

        var phase = quotation.ProjectPlan.Scope.Phases.Single();
        Assert.Equal("Renombrada", phase.Name);
        Assert.Equal(900m, phase.Price);
        Assert.Equal(serviceType, phase.Items.Single().ServiceTypeId);
        Assert.Equal(400m, phase.Items.Single().Value);
        Assert.Equal(3, quotation.Version);
        Assert.Equal(Estimator, quotation.UpdatedBy);
    }

    [Fact]
    public void ReplacingTheScopeOutsideEstimatingIsStageInvalid()
    {
        var inPricing = NewPlan();
        inPricing.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now);
        inPricing.SubmitProjectScope(Estimator, Now);
        var voided = NewPlan();
        voided.Void(Lead, Now);

        Assert.Equal(
            ProjectErrors.StageInvalid, Rejected(() => inPricing.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now)).Code);
        Assert.Equal(
            ProjectErrors.StageInvalid, Rejected(() => voided.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now)).Code);
    }

    [Fact]
    public void SubmittingAnIncompleteScopeThrowsWithTheGaps()
    {
        var quotation = NewPlan();

        var error = Assert.Throws<ProjectPlanScopeIncompleteException>(() => quotation.SubmitProjectScope(Estimator, Now));

        Assert.Equal("quotation.project.scope_incomplete", error.Code);
        var missing = Assert.IsAssignableFrom<IReadOnlyList<ProjectPlanGapView>>(error.ProblemExtensions["missing"]);
        Assert.Equal([new ProjectPlanGapView("ScopeEmpty", null, 1)], missing);
        Assert.Equal(ProjectQuotationStage.Estimating, quotation.ProjectStage);
        Assert.Equal(1, quotation.Version);
    }

    [Fact]
    public void SubmittingACompleteScopeMovesToPricing()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now);

        quotation.SubmitProjectScope(Estimator, Now.AddMinutes(5));

        Assert.Equal(ProjectQuotationStage.Pricing, quotation.ProjectStage);
        Assert.Equal(ProjectQuotationStage.Pricing, quotation.ProjectPlan!.Stage);
        Assert.Equal(3, quotation.Version);
        Assert.Equal(Estimator, quotation.UpdatedBy);
        // Repetir «pasar a precio» ya no es de esta etapa.
        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => quotation.SubmitProjectScope(Estimator, Now)).Code);
    }

    [Fact]
    public void ReturningFromPricingGoesBackToEstimating()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now);
        quotation.SubmitProjectScope(Estimator, Now);

        quotation.ReturnProjectToEstimation(Lead, Now.AddMinutes(9));

        Assert.Equal(ProjectQuotationStage.Estimating, quotation.ProjectStage);
        Assert.Equal(4, quotation.Version);
        Assert.Equal(Lead, quotation.UpdatedBy);
        Assert.Equal(
            ProjectErrors.StageInvalid, Rejected(() => quotation.ReturnProjectToEstimation(Lead, Now)).Code);
    }

    [Fact]
    public void ReturningAVoidedQuotationIsStageInvalid()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now);
        quotation.SubmitProjectScope(Estimator, Now);
        quotation.Void(Lead, Now);

        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => quotation.ReturnProjectToEstimation(Lead, Now)).Code);
    }

    [Fact]
    public void EnsureNotProjectRejectsAProjectQuotationAndLetsAStandardOneThrough()
    {
        var standard = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0002", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now);

        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => NewPlan().EnsureNotProject()).Code);
        standard.EnsureNotProject();
    }

    // Spec 2026-12-24 (756): la red del agregado detrás de la guarda de las rutas de `/quotations/{id}`.
    [Fact]
    public void APlanQuotationRejectsManualLinesSendingAndConversion()
    {
        var quotation = NewPlan();
        var line = QuotationItemId.New();

        QuotationsDomainException[] errors =
        [
            Rejected(() => quotation.AddItem(
                line, Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 1m, 0m, 19, Lead, Now)),
            Rejected(() => quotation.UpdateItemQuantity(line, 2m, 0m, 19, Lead, Now)),
            Rejected(() => quotation.RemoveItem(line, Lead, Now)),
            Rejected(quotation.EnsureSendable),
            Rejected(quotation.EnsureConvertibleToOrder),
        ];

        Assert.All(errors, error => Assert.Equal(ProjectErrors.PlanRequired, error.Code));
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    [Fact]
    public void ThePlanTransitionsNeedAPlan()
    {
        var standard = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0003", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now);

        Assert.Equal(
            ProjectErrors.PlanRequired, Rejected(() => standard.ReplaceProjectPlanScope(CompleteScope(), Lead, Now)).Code);
        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => standard.SubmitProjectScope(Lead, Now)).Code);
        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => standard.ReturnProjectToEstimation(Lead, Now)).Code);
        Assert.Equal(
            ProjectErrors.PlanRequired, Rejected(() => standard.UpdateProjectPlanHeader(Header(), Lead, Lead, Now, tasksAvailable: true)).Code);
    }

    [Fact]
    public void AssigningTheEstimationTaskSetsTheEstimatorAndBumpsTheVersion()
    {
        var quotation = NewPlan();
        var taskId = Guid.CreateVersion7();
        var otherEstimator = new MemberId(Guid.CreateVersion7());
        var versionBefore = quotation.Version;

        quotation.AssignEstimationTask(taskId, otherEstimator, Lead, Now.AddMinutes(1));

        Assert.Equal(taskId, quotation.ProjectPlan!.EstimationTaskId);
        Assert.Equal(taskId, quotation.ProjectEstimationTaskId);
        Assert.Equal(otherEstimator.Value, quotation.ProjectPlan.EstimatorMemberId);
        Assert.Equal(otherEstimator, quotation.ProjectEstimatorId);
        Assert.Null(quotation.ProjectPlan.EstimationStartedAt);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(Lead, quotation.UpdatedBy);

        // Una segunda tarea de estimación no entra: el handler lo revisa antes, esto es la red del dominio.
        Assert.Throws<InvalidOperationException>(
            () => quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now));
    }

    [Fact]
    public void AssigningTheEstimationTaskOutsideEstimatingOrOnAVoidedQuotationIsStageInvalid()
    {
        var inPricing = NewPlan();
        inPricing.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now);
        inPricing.SubmitProjectScope(Estimator, Now);
        var voided = NewPlan();
        voided.Void(Lead, Now);

        Assert.Equal(
            ProjectErrors.StageInvalid,
            Rejected(() => inPricing.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now)).Code);
        Assert.Equal(
            ProjectErrors.StageInvalid,
            Rejected(() => voided.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now)).Code);
    }

    [Fact]
    public void TheFirstScopeSaveWithHoursStartsTheEstimationOnce()
    {
        var withoutTask = NewPlan();
        Assert.False(withoutTask.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now));
        Assert.Null(withoutTask.ProjectPlan!.EstimationStartedAt);

        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now);

        Assert.False(quotation.ReplaceProjectPlanScope(ProjectPlanScope.Empty, Estimator, Now.AddMinutes(1)));
        Assert.Null(quotation.ProjectPlan!.EstimationStartedAt);

        Assert.True(quotation.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now.AddMinutes(2)));
        Assert.Equal(Now.AddMinutes(2), quotation.ProjectPlan.EstimationStartedAt);

        Assert.False(quotation.ReplaceProjectPlanScope(CompleteScope("Otra"), Estimator, Now.AddMinutes(3)));
        Assert.Equal(Now.AddMinutes(2), quotation.ProjectPlan.EstimationStartedAt);
    }

    [Fact]
    public void ReassigningTheEstimatorChangesItOnlyWhenItDiffers()
    {
        var quotation = NewPlan();
        var versionBefore = quotation.Version;

        Assert.False(quotation.ReassignEstimator(Estimator, Now.AddMinutes(1)));
        Assert.Equal(versionBefore, quotation.Version);

        var other = new MemberId(Guid.CreateVersion7());
        Assert.True(quotation.ReassignEstimator(other, Now.AddMinutes(2)));
        Assert.Equal(other.Value, quotation.ProjectPlan!.EstimatorMemberId);
        Assert.Equal(other, quotation.ProjectEstimatorId);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(other, quotation.UpdatedBy);
        Assert.Equal(Now.AddMinutes(2), quotation.UpdatedAt);

        // Refleja un hecho de Soporte: vale en Pricing y anulada.
        quotation.ReplaceProjectPlanScope(CompleteScope(), other, Now);
        quotation.SubmitProjectScope(other, Now);
        var third = new MemberId(Guid.CreateVersion7());
        Assert.True(quotation.ReassignEstimator(third, Now.AddMinutes(3)));
        quotation.ReturnProjectToEstimation(Lead, Now);
        quotation.Void(Lead, Now);
        Assert.True(quotation.ReassignEstimator(Estimator, Now.AddMinutes(4)));
        Assert.Equal(Estimator, quotation.ProjectEstimatorId);
    }

    [Fact]
    public void WithAnEstimationTaskTheHeaderCannotChangeTheEstimator()
    {
        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now);

        Assert.Throws<InvalidOperationException>(
            () => quotation.UpdateProjectPlanHeader(Header(Guid.CreateVersion7()), Lead, Lead, Now, tasksAvailable: true));

        quotation.UpdateProjectPlanHeader(Header(), OtherLead, OtherLead, Now.AddMinutes(1), tasksAvailable: true);
        Assert.Equal(OtherLead, quotation.AdvisorId);
        Assert.Equal(Estimator, quotation.ProjectEstimatorId);
    }

    [Fact]
    public void WithTasksOffAnotherEstimatorUnlinksTheEstimationTask()
    {
        var quotation = NewPlan();
        quotation.AssignEstimationTask(Guid.CreateVersion7(), Estimator, Lead, Now);
        quotation.ReplaceProjectPlanScope(CompleteScope(), Estimator, Now.AddMinutes(1));
        Assert.NotNull(quotation.ProjectPlan!.EstimationStartedAt);
        var versionBefore = quotation.Version;
        var other = Guid.CreateVersion7();

        quotation.UpdateProjectPlanHeader(Header(other), Lead, Lead, Now.AddMinutes(2), tasksAvailable: false);

        Assert.Null(quotation.ProjectPlan.EstimationTaskId);
        Assert.Null(quotation.ProjectEstimationTaskId);
        Assert.Null(quotation.ProjectPlan.EstimationStartedAt);
        Assert.Equal(new MemberId(other), quotation.ProjectEstimatorId);
        Assert.Equal(versionBefore + 1, quotation.Version);
    }

    [Fact]
    public void WithTasksOffTheSameEstimatorKeepsTheEstimationTask()
    {
        var quotation = NewPlan();
        var taskId = Guid.CreateVersion7();
        quotation.AssignEstimationTask(taskId, Estimator, Lead, Now);

        quotation.UpdateProjectPlanHeader(
            new ProjectPlanHeader("Otro nombre", "Un portal para agendar citas", Estimator.Value, null),
            Lead, Lead, Now.AddMinutes(1), tasksAvailable: false);

        Assert.Equal(taskId, quotation.ProjectPlan!.EstimationTaskId);
        Assert.Equal(taskId, quotation.ProjectEstimationTaskId);
        Assert.Equal("Otro nombre", quotation.ProjectName);
    }

    [Fact]
    public void ThePlanWithoutTheNewFieldsReadsThemAsNull()
    {
        // El jsonb de la rebanada 2, tal como lo escribe la base: camelCase y sin los campos de la tarea de estimación.
        const string old =
            "{\"name\":\"Portal\",\"clientRequest\":\"x\",\"estimatorMemberId\":\"0197a1b2-0000-7000-8000-000000000001\","
            + "\"promisedOn\":null,\"stage\":\"Estimating\","
            + "\"scope\":{\"phases\":[],\"items\":[],\"assumptions\":\"\",\"exclusions\":\"\"}}";
        var plan = System.Text.Json.JsonSerializer.Deserialize<ProjectPlan>(old, StoredPlanJson);

        Assert.NotNull(plan);
        Assert.Null(plan.EstimationTaskId);
        Assert.Null(plan.EstimationStartedAt);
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

    private void Price(
        Quotation quotation,
        ProjectPricingEdit? edit = null,
        QuotationBillingAccount? account = null,
        DateOnly? validUntil = null) =>
        quotation.ApplyProjectPricing(
            edit ?? _prices.Edit(), account, validUntil, MunicipalContext.None, _prices.ServiceTypes, Lead, Now.AddMinutes(10));

    private static QuotationBillingAccount Account(string currency = "COP", bool bank = false, bool chargesVat = true) =>
        new()
        {
            CompanyId = Guid.CreateVersion7(),
            BankName = bank ? "Banco de pruebas" : null,
            AccountNumber = bank ? "000123" : null,
            Currency = currency,
            Country = "CO",
            ChargesVat = chargesVat
        };

    private IReadOnlyList<ProjectMilestone> FortyThirtyThirty() =>
    [
        ProjectPricingFixtures.Percent("Al aprobar", 40m),
        ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _prices.Build),
        ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
    ];

    private static void SeedStatus(Quotation quotation, QuotationStatus status) =>
        typeof(Quotation).GetProperty(nameof(Quotation.Status))!.SetValue(quotation, status);

    [Fact]
    public void SavingThePriceKeepsTheDurationOfEachPhase()
    {
        int[] days = [10, 30, 15, 5, 20];
        var unpriced = _prices.UnpricedScope();
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(
            unpriced with
            {
                Phases = [.. unpriced.Phases.Select((phase, index) => phase with { DurationBusinessDays = days[index] })]
            },
            Estimator,
            Now);
        quotation.SubmitProjectScope(Estimator, Now);

        Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        quotation.MarkProjectReady(Lead, Now.AddMinutes(20));

        Assert.Equal(
            [10, 30, 15, 5, 20],
            quotation.ProjectPlan!.Scope.Phases.Select(phase => phase.DurationBusinessDays!.Value));
    }

    [Fact]
    public void ApplyingThePricingBuildsOneLinePerVariantBeforeTaxes()
    {
        var quotation = InPricing();
        var versionBefore = quotation.Version;

        Price(quotation);

        Assert.Equal(68_000_000m, quotation.Subtotal);
        Assert.Equal(1_330_000m, quotation.TaxAmount);
        Assert.Equal(69_330_000m, quotation.Total);
        Assert.Equal(2, quotation.Items.Count);
        Assert.Equal(new BuildingBlocks.Domain.Pricing.PriceRounding(2, BuildingBlocks.Domain.Pricing.PriceRoundingMode.Nearest), quotation.PriceRounding);
        Assert.Equal(versionBefore + 1, quotation.Version);
        var scope = quotation.ProjectPlan!.Scope;
        Assert.Equal(31_000_000m, scope.Phases.Single(phase => phase.Id == _prices.Build).Items.Single().Value);
        Assert.Equal(16_000_000m, scope.Phases.Single(phase => phase.Id == _prices.Testing).Items.Single().Value);
        Assert.Equal(9_500_000m, scope.Phases.Single(phase => phase.Id == _prices.Mobile).Items.Single().Value);
        Assert.True(scope.Phases.Single(phase => phase.Id == _prices.Mobile).Optional);
        Assert.Equal(12_000_000m, scope.Phases.Single(phase => phase.Id == _prices.Discovery).Price);
        Assert.Equal(ProjectPricingMode.PerPhase, quotation.ProjectPricing!.Mode);
        Assert.Equal(_prices.Rates, quotation.ProjectPricing.Rates);
        Assert.Equal(_prices.ServiceTypes, quotation.ProjectPricing.ServiceTypes);
    }

    [Fact]
    public void ATenantRoundingRuleDoesNotMoveTheBase()
    {
        var quotation = InPricing();
        Price(quotation);

        quotation.UsePriceRounding(new BuildingBlocks.Domain.Pricing.PriceRounding(0, BuildingBlocks.Domain.Pricing.PriceRoundingMode.Up), Now);

        Assert.Equal(new BuildingBlocks.Domain.Pricing.PriceRounding(2, BuildingBlocks.Domain.Pricing.PriceRoundingMode.Nearest), quotation.PriceRounding);
        Assert.Equal(68_000_000m, quotation.Subtotal);
    }

    [Fact]
    public void TheDocumentVatOfThePlanIsTheTaxOfTheQuotation()
    {
        var charged = InPricing();
        Price(charged, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        var exempt = InPricing();
        Price(exempt, _prices.Edit(FortyThirtyThirty()), Account(chargesVat: false), new DateOnly(2027, 1, 15));
        var none = new HashSet<Guid>();

        var withVat = ProjectPlanLines.DocumentTax(
            ProjectPlanLines.Build(charged.ProjectPlan!, charged.ProjectPricing!, none), itemizesVat: true);
        var withoutVat = ProjectPlanLines.DocumentTax(
            ProjectPlanLines.Build(exempt.ProjectPlan!, exempt.ProjectPricing!, none), itemizesVat: false);

        Assert.Equal(1_330_000m, withVat);
        Assert.Equal(charged.TaxAmount, withVat);
        Assert.Equal(0m, withoutVat);
        Assert.Equal(exempt.TaxAmount, withoutVat);
    }

    [Fact]
    public void ChangingTheCurrencyRebuildsTheLinesFromThePlan()
    {
        var quotation = InPricing();
        Price(quotation);

        // Una cuenta en dólares: el IVA ya no se discrimina y la línea vale su base, sin repreciar desde un precio con IVA.
        Price(quotation, account: Account("USD", bank: true));

        Assert.Equal("USD", quotation.Currency);
        Assert.Equal(2, quotation.Items.Count);
        Assert.All(quotation.Items, item => Assert.Equal(0, item.TaxPercentage));
        Assert.Equal(68_000_000m, quotation.Subtotal);
        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(68_000_000m, quotation.Total);
        Assert.Equal(0m, quotation.FreightAmount);
    }

    [Fact]
    public void WithoutVatTheLineIsTheValue()
    {
        var quotation = InPricing();

        Price(quotation, account: Account(chargesVat: false));

        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(68_000_000m, quotation.Total);
        Assert.Equal(7_000_000m, quotation.Items.Single(item => item.VariantId == _prices.ImplantationVariant).Subtotal);
        Assert.Equal(19, quotation.Items.Single(item => item.VariantId == _prices.ImplantationVariant).ProductTaxRate);
    }

    [Fact]
    public void PricingOutsidePricingOrReadyIsStageInvalid()
    {
        var estimating = NewPlan();
        var voided = InPricing();
        voided.Void(Lead, Now);

        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => Price(estimating)).Code);
        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => Price(voided)).Code);
        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => estimating.EnsureProjectPricingStage()).Code);
        Assert.Equal(1, estimating.Version);
        Assert.Null(estimating.ProjectPricing);
    }

    [Fact]
    public void ReadyNamesWhatIsMissing()
    {
        var quotation = InPricing();
        var withoutTestingPrice = _prices.Edit() with
        {
            Phases = [.. _prices.Edit().Phases.Select(phase => phase.Id == _prices.Testing ? phase with { Price = null } : phase)]
        };
        Price(quotation, withoutTestingPrice);

        var error = Assert.Throws<ProjectPricingIncompleteException>(() => quotation.MarkProjectReady(Lead, Now.AddMinutes(20)));

        Assert.Equal("quotation.project.pricing_incomplete", error.Code);
        var missing = Assert.IsAssignableFrom<IReadOnlyList<ProjectPlanGapView>>(error.ProblemExtensions["missing"]);
        Assert.Equal(
            [
                new ProjectPlanGapView("BillingAccountMissing", null, 1),
                new ProjectPlanGapView("ValidUntilMissing", null, 1),
                new ProjectPlanGapView("PriceMissing", _prices.Testing, 1),
                new ProjectPlanGapView("MilestonesMissing", null, 1)
            ],
            missing);
        Assert.Equal(ProjectQuotationStage.Pricing, quotation.ProjectStage);
        var versionBefore = quotation.Version;

        Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        quotation.MarkProjectReady(Lead, Now.AddMinutes(30));

        Assert.Equal(ProjectQuotationStage.Ready, quotation.ProjectStage);
        Assert.Equal(versionBefore + 2, quotation.Version);
        Assert.Empty(quotation.ProjectPricingGaps());
    }

    // Devolver a estimación y quitar del alcance una fase que un hito nombra deja el plan de pagos sin sentido: «Lista» lo dice
    // como un solo hueco y no cambia nada.
    [Fact]
    public void ReadyRejectsAPaymentPlanThatNoLongerFitsTheScope()
    {
        var quotation = InPricing();
        Price(
            quotation,
            _prices.Edit(
            [
                ProjectPricingFixtures.Amount("Entrega de descubrimiento", 12_000_000m, ProjectMilestoneTrigger.PhaseDelivery, _prices.Discovery),
                ProjectPricingFixtures.Amount("Al cierre", 56_000_000m, ProjectMilestoneTrigger.Closing)
            ]),
            Account(),
            new DateOnly(2027, 1, 15));
        quotation.MarkProjectReady(Lead, Now.AddMinutes(20));
        quotation.ReturnProjectToEstimation(Lead, Now.AddMinutes(21));
        quotation.ReplaceProjectPlanScope(WithoutPhase(_prices.Discovery), Estimator, Now.AddMinutes(22));
        quotation.SubmitProjectScope(Estimator, Now.AddMinutes(23));
        var versionBefore = quotation.Version;

        var error = Assert.Throws<ProjectPricingIncompleteException>(() => quotation.MarkProjectReady(Lead, Now.AddMinutes(30)));

        Assert.Equal("quotation.project.pricing_incomplete", error.Code);
        var missing = Assert.IsAssignableFrom<IReadOnlyList<ProjectPlanGapView>>(error.ProblemExtensions["missing"]);
        Assert.Equal([new ProjectPlanGapView("MilestonesInvalid", null, 1)], missing);
        Assert.Equal(ProjectQuotationStage.Pricing, quotation.ProjectStage);
        Assert.Equal(versionBefore, quotation.Version);
        var gap = Assert.Single(quotation.ProjectPricingGaps());
        Assert.Equal(new ProjectPricingGap(ProjectPricingGapCode.MilestonesInvalid, null, 1), gap);
    }

    // Quitar una fase que ningún hito nombra no es un hueco: el 40/30/30 sigue sumando el total.
    [Fact]
    public void ReadyKeepsAPercentPlanAfterAPhaseIsRemoved()
    {
        var quotation = InPricing();
        Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        quotation.MarkProjectReady(Lead, Now.AddMinutes(20));
        quotation.ReturnProjectToEstimation(Lead, Now.AddMinutes(21));
        quotation.ReplaceProjectPlanScope(WithoutPhase(_prices.Discovery), Estimator, Now.AddMinutes(22));
        quotation.SubmitProjectScope(Estimator, Now.AddMinutes(23));

        quotation.MarkProjectReady(Lead, Now.AddMinutes(30));

        Assert.Equal(ProjectQuotationStage.Ready, quotation.ProjectStage);
        Assert.Empty(quotation.ProjectPricingGaps());
    }

    [Fact]
    public void TheMilestoneAmountsFollowTheVatOfTheDocument()
    {
        var unpriced = InPricing();
        var charged = InPricing();
        Price(charged, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        var exempt = InPricing();
        Price(exempt, _prices.Edit(FortyThirtyThirty()), Account(chargesVat: false), new DateOnly(2027, 1, 15));

        Assert.Empty(unpriced.AllocateProjectMilestones().Milestones);
        Assert.Null(unpriced.AllocateProjectMilestones().Support);
        Assert.Equal([532_000m, 399_000m, 399_000m], charged.AllocateProjectMilestones().Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([0m, 0m, 0m], exempt.AllocateProjectMilestones().Milestones.Select(milestone => milestone.TaxAmount));
    }

    // El alcance sin una fase, con las estimaciones y los valores que ya tenía (se conservan por id).
    private ProjectPlanScope WithoutPhase(Guid phaseId)
    {
        var scope = _prices.UnpricedScope();
        return ProjectPlanScope.Create(
            [.. scope.Phases.Where(phase => phase.Id != phaseId)], scope.Items, scope.Assumptions, scope.Exclusions);
    }

    [Fact]
    public void ReadyOnlyFromPricing()
    {
        var estimating = NewPlan();
        var ready = InPricing();
        Price(ready, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        ready.MarkProjectReady(Lead, Now);

        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => estimating.MarkProjectReady(Lead, Now)).Code);
        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => ready.MarkProjectReady(Lead, Now)).Code);
    }

    [Fact]
    public void SavingWithGapsInReadyGoesBackToPricing()
    {
        var quotation = InPricing();
        Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        quotation.MarkProjectReady(Lead, Now);
        Assert.Equal(ProjectQuotationStage.Ready, quotation.ProjectStage);

        Price(quotation, _prices.Edit(), Account(), new DateOnly(2027, 1, 15));

        Assert.Equal(ProjectQuotationStage.Pricing, quotation.ProjectStage);
        var gap = Assert.Single(quotation.ProjectPricingGaps());
        Assert.Equal(ProjectPricingGapCode.MilestonesMissing, gap.Code);
    }

    [Theory]
    [InlineData(QuotationStatus.Draft, ProjectQuotationStage.Pricing, true)]
    [InlineData(QuotationStatus.Draft, ProjectQuotationStage.Ready, true)]
    [InlineData(QuotationStatus.Draft, ProjectQuotationStage.Estimating, false)]
    [InlineData(QuotationStatus.Sent, ProjectQuotationStage.Ready, false)]
    [InlineData(QuotationStatus.Voided, ProjectQuotationStage.Pricing, false)]
    public void TheClientViewIsSetOnlyInPricingOrReady(QuotationStatus status, ProjectQuotationStage stage, bool allowed)
    {
        var quotation = InPricing();
        SeedStatus(quotation, status);
        SeedPlan(quotation, quotation.ProjectPlan! with { Stage = stage });
        var versionBefore = quotation.Version;
        var settings = new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: true);

        if (allowed)
        {
            quotation.SetProjectClientView(settings, Lead, Now.AddMinutes(5));

            Assert.Equal(settings, quotation.ProjectPricing!.ClientView);
            Assert.Equal(versionBefore + 1, quotation.Version);
        }
        else
        {
            Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => quotation.SetProjectClientView(settings, Lead, Now)).Code);
            Assert.Equal(versionBefore, quotation.Version);
        }
    }

    [Theory]
    [InlineData(QuotationStatus.Draft, ProjectQuotationStage.Ready, true)]
    [InlineData(QuotationStatus.Sent, ProjectQuotationStage.Ready, true)]
    [InlineData(QuotationStatus.Approved, ProjectQuotationStage.Ready, true)]
    [InlineData(QuotationStatus.Draft, ProjectQuotationStage.Pricing, false)]
    [InlineData(QuotationStatus.Draft, ProjectQuotationStage.Estimating, false)]
    [InlineData(QuotationStatus.Voided, ProjectQuotationStage.Ready, false)]
    [InlineData(QuotationStatus.Expired, ProjectQuotationStage.Ready, false)]
    public void ThePdfIsAvailableInReadySentOrApproved(QuotationStatus status, ProjectQuotationStage stage, bool available)
    {
        var quotation = InPricing();
        SeedStatus(quotation, status);
        SeedPlan(quotation, quotation.ProjectPlan! with { Stage = stage });

        if (available)
        {
            quotation.EnsureProjectPdfAvailable();
        }
        else
        {
            Assert.Equal(ProjectErrors.StageInvalid, Rejected(quotation.EnsureProjectPdfAvailable).Code);
        }
    }

    [Fact]
    public void AGlobalPlanAdmitsNoOptionalPhase()
    {
        var quotation = InPricing();
        var global = _prices.Edit() with
        {
            Mode = ProjectPricingMode.Global,
            GlobalPrice = 68_000_000m,
            Phases = [.. _prices.Edit().Phases.Select(phase => phase with { Price = null })]
        };

        Assert.Throws<ArgumentException>(() => Price(quotation, global));
    }

    [Fact]
    public void APerPhasePlanAdmitsNoLooseItem()
    {
        var quotation = NewPlan();
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [],
                [new ProjectPlanItem(_prices.Workshops, "Suelto", null, [new ProjectPlanEstimate(Development, 8m)])],
                string.Empty,
                string.Empty),
            Estimator,
            Now);
        quotation.SubmitProjectScope(Estimator, Now);
        var edit = _prices.Edit() with
        {
            Phases = [],
            Items = [new ProjectItemPriceEdit(_prices.Workshops, null, 1_000m)]
        };

        Assert.Throws<ArgumentException>(() => Price(quotation, edit));
    }

    // --- Aprobar a mano (spec 2026-12-15 de aprobación, rebanada 5) ---

    private static readonly DateOnly ApprovedOn = new(2026, 12, 15);

    private static readonly HashSet<Guid> NoPhases = [];

    // El prototipo en «lista»: precio 40/30/30, empresa que cobra IVA en pesos y vigencia.
    private Quotation ReadyQuotation()
    {
        var quotation = InPricing();
        Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        quotation.MarkProjectReady(Lead, Now.AddMinutes(20));
        return quotation;
    }

    [Fact]
    public void ApprovingFreezesEachMilestoneWithItsTaxableExemptAndTax()
    {
        var quotation = ReadyQuotation();
        var versionBefore = quotation.Version;
        var approvedAt = Now.AddHours(1);

        quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, approvedAt);

        Assert.Equal(QuotationStatus.Approved, quotation.Status);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(ProjectQuotationStage.Ready, quotation.ProjectStage);
        var approval = quotation.ProjectApproval!;
        Assert.Equal(ApprovedOn, approval.ApprovedOn);
        Assert.Equal(ProjectApprovalChannel.Phone, approval.Channel);
        Assert.Equal(Lead.Value, approval.RecordedBy);
        Assert.Empty(approval.AcceptedOptionalPhaseIds);
        Assert.Equal(["Al aprobar", "Al entregar construcción", "Al cierre"], approval.Milestones.Select(milestone => milestone.Name));
        Assert.Equal(
            [ProjectMilestoneTrigger.Approval, ProjectMilestoneTrigger.PhaseDelivery, ProjectMilestoneTrigger.Closing],
            approval.Milestones.Select(milestone => milestone.Trigger));
        Assert.Equal(_prices.Build, approval.Milestones[1].PhaseId);
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], approval.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([2_800_000m, 2_100_000m, 2_100_000m], approval.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([24_400_000m, 18_300_000m, 18_300_000m], approval.Milestones.Select(milestone => milestone.ExemptBase));
        Assert.Equal([532_000m, 399_000m, 399_000m], approval.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(1_330_000m, quotation.TaxAmount);
        Assert.Equal(69_330_000m, quotation.Total);
    }

    // La aprobación por enlace no tiene persona detrás: conserva al último editor humano (el líder que la dejó lista) y sube la versión.
    [Fact]
    public void ApprovingWithoutAPersonKeepsTheLastEditor()
    {
        var quotation = ReadyQuotation();
        var versionBefore = quotation.Version;
        var approvedAt = Now.AddHours(1);

        quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Link, NoPhases, null, approvedAt);

        Assert.Equal(QuotationStatus.Approved, quotation.Status);
        Assert.Equal((Lead, approvedAt, versionBefore + 1), (quotation.UpdatedBy, quotation.UpdatedAt, quotation.Version));
        Assert.Null(quotation.ProjectApproval!.RecordedBy);
        Assert.Equal(69_330_000m, quotation.Total);
    }

    [Fact]
    public void AcceptingTheOptionalPhaseAddsItsOwnMilestone()
    {
        var quotation = ReadyQuotation();

        quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Meeting, new HashSet<Guid> { _prices.Mobile }, Lead, Now.AddHours(1));

        var approval = quotation.ProjectApproval!;
        Assert.Equal([_prices.Mobile], approval.AcceptedOptionalPhaseIds);
        Assert.Equal(4, approval.Milestones.Count);
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m, 9_500_000m], approval.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([2_800_000m, 2_100_000m, 2_100_000m, 0m], approval.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([532_000m, 399_000m, 399_000m, 0m], approval.Milestones.Select(milestone => milestone.TaxAmount));
        var phase = approval.Milestones[3];
        Assert.Equal("App móvil", phase.Name);
        Assert.Equal(ProjectMilestoneTrigger.PhaseDelivery, phase.Trigger);
        Assert.Equal(_prices.Mobile, phase.PhaseId);
        Assert.Equal(ProjectMilestoneUnit.Amount, phase.Unit);
        Assert.Equal(9_500_000m, phase.Amount);
        Assert.Equal(9_500_000m, phase.ExemptBase);
        Assert.Equal(77_500_000m, quotation.Subtotal);
        Assert.Equal(1_330_000m, quotation.TaxAmount);
        Assert.Equal(approval.Milestones.Sum(milestone => milestone.TaxAmount), quotation.TaxAmount);
    }

    [Fact]
    public void AnApprovedQuotationPricesOnlyAPendingOptionalPhase()
    {
        var pending = ReadyQuotation();
        Assert.Null(pending.PendingOptionalPhaseAmount(_prices.Mobile));
        pending.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, Now.AddHours(1));
        var approval = pending.ProjectApproval;
        var lines = pending.Items.Count;
        var version = pending.Version;

        var amount = pending.PendingOptionalPhaseAmount(_prices.Mobile);

        Assert.Equal(new ProjectMilestoneAmount(_prices.Mobile, 9_500_000m, 0m, 9_500_000m, 0m, []), amount);
        Assert.Null(pending.PendingOptionalPhaseAmount(_prices.Build));
        Assert.Null(pending.PendingOptionalPhaseAmount(Guid.CreateVersion7()));
        Assert.Same(approval, pending.ProjectApproval);
        Assert.Equal((lines, version), (pending.Items.Count, pending.Version));

        var accepted = ReadyQuotation();
        accepted.ApproveProject(
            ApprovedOn, ProjectApprovalChannel.Phone, new HashSet<Guid> { _prices.Mobile }, Lead, Now.AddHours(1));
        Assert.Null(accepted.PendingOptionalPhaseAmount(_prices.Mobile));
    }

    [Fact]
    public void TheApprovalRoundTripsThroughJsonUnchanged()
    {
        var approval = new ProjectApproval(
            ApprovedOn,
            ProjectApprovalChannel.Link,
            null,
            Now,
            [_prices.Mobile],
            [
                new ProjectApprovedMilestone(
                    Guid.CreateVersion7(), "Al aprobar", ProjectMilestoneTrigger.Date, null, new DateOnly(2027, 1, 5),
                    ProjectMilestoneUnit.Percent, 40m, 27_200_000m, 2_800_000m, 24_400_000m, 532_000m, [new ProjectRateBase(19, 2_800_000m)]),
                new ProjectApprovedMilestone(
                    _prices.Mobile, "App móvil", ProjectMilestoneTrigger.PhaseDelivery, _prices.Mobile, null,
                    ProjectMilestoneUnit.Amount, 9_500_000m, 9_500_000m, 0m, 9_500_000m, 0m, [])
            ],
            new ProjectMilestoneAmount(null, 1_000_000m, 1_000_000m, 0m, 190_000m, null));

        var json = System.Text.Json.JsonSerializer.Serialize(approval, StoredPlanJson);
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<ProjectApproval>(json, StoredPlanJson);

        Assert.Equal(approval, reloaded);
        Assert.Contains("\"channel\":\"Link\"", json, StringComparison.Ordinal);
        Assert.Contains("\"recordedBy\":null", json, StringComparison.Ordinal);
    }

    // Tarjeta 731: la base de cada tasa gravada queda congelada con la aprobación; el 40 % de 7.000.000 gravados son 2.800.000 al 19 %.
    [Fact]
    public void ApprovingFreezesTheBaseOfEveryRate()
    {
        var quotation = ReadyQuotation();

        quotation.ApproveProject(
            ApprovedOn, ProjectApprovalChannel.Phone, new HashSet<Guid> { _prices.Mobile }, Lead, Now.AddHours(1));

        var approval = quotation.ProjectApproval!;
        Assert.Equal([new ProjectRateBase(19, 2_800_000m)], approval.Milestones[0].TaxedBases);
        Assert.Empty(approval.Milestones[^1].TaxedBases!);
        Assert.Equal(approval.Milestones[0].TaxedBases, quotation.AllocateProjectMilestones().Milestones[0].TaxedBases);
    }

    [Fact]
    public void AnApprovalWithoutTheBreakdownIsStillRead()
    {
        // La aprobación tal como la escribe hoy la base, sin el desglose.
        const string old =
            "{\"approvedOn\":\"2026-12-15\",\"channel\":\"Phone\",\"recordedBy\":null,\"approvedAt\":\"2026-12-15T12:00:00+00:00\","
            + "\"acceptedOptionalPhaseIds\":[],\"milestones\":[{\"id\":\"0197a1b2-0000-7000-8000-000000000001\",\"name\":\"Al aprobar\","
            + "\"trigger\":\"Approval\",\"phaseId\":null,\"date\":null,\"unit\":\"Percent\",\"amount\":40,\"base\":27200000,"
            + "\"taxableBase\":2800000,\"exemptBase\":24400000,\"taxAmount\":532000}],"
            + "\"support\":null}";

        var read = System.Text.Json.JsonSerializer.Deserialize<ProjectApproval>(old, StoredPlanJson)!;

        Assert.Null(read.Milestones[0].TaxedBases);
        Assert.Equal(read, System.Text.Json.JsonSerializer.Deserialize<ProjectApproval>(old, StoredPlanJson));
        var withBases = read with { Milestones = [read.Milestones[0] with { TaxedBases = [new ProjectRateBase(19, 2_800_000m)] }] };
        var otherBases = read with { Milestones = [read.Milestones[0] with { TaxedBases = [new ProjectRateBase(5, 2_800_000m)] }] };
        Assert.NotEqual(read, withBases);
        Assert.NotEqual(withBases, otherBases);
    }

    [Fact]
    public void ApprovingFromSentWorksToo()
    {
        var quotation = ReadyQuotation();
        SeedStatus(quotation, QuotationStatus.Sent);

        quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Email, NoPhases, Lead, Now.AddHours(1));

        Assert.Equal(QuotationStatus.Approved, quotation.Status);
        Assert.Equal(3, quotation.ProjectApproval!.Milestones.Count);
    }

    [Fact]
    public void ApprovingOutsideReadyIsStageInvalid()
    {
        var estimating = NewPlan();
        var pricing = InPricing();
        Price(pricing, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));
        var sentWithoutReady = ReadyQuotation();
        SeedStatus(sentWithoutReady, QuotationStatus.Sent);
        SeedPlan(sentWithoutReady, sentWithoutReady.ProjectPlan! with { Stage = ProjectQuotationStage.Pricing });

        foreach (var quotation in new[] { estimating, pricing, sentWithoutReady })
        {
            var versionBefore = quotation.Version;

            Assert.Equal(
                ProjectErrors.StageInvalid,
                Rejected(() => quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, Now)).Code);
            Assert.Equal(versionBefore, quotation.Version);
            Assert.Null(quotation.ProjectApproval);
        }
    }

    [Theory]
    [InlineData(QuotationStatus.Approved)]
    [InlineData(QuotationStatus.Voided)]
    [InlineData(QuotationStatus.Expired)]
    [InlineData(QuotationStatus.Converted)]
    public void ApprovingAnApprovedVoidedExpiredOrConvertedIsNotEditable(QuotationStatus status)
    {
        var quotation = ReadyQuotation();
        SeedStatus(quotation, status);
        var versionBefore = quotation.Version;

        var error = Rejected(() => quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, Now));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(status, quotation.Status);
        Assert.Null(quotation.ProjectApproval);
    }

    [Fact]
    public void ApprovingWithPricingGapsIsPricingIncomplete()
    {
        var quotation = InPricing();
        Price(quotation);
        SeedPlan(quotation, quotation.ProjectPlan! with { Stage = ProjectQuotationStage.Ready });
        var versionBefore = quotation.Version;

        var error = Assert.Throws<ProjectPricingIncompleteException>(
            () => quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, Now));

        Assert.Equal("quotation.project.pricing_incomplete", error.Code);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Null(quotation.ProjectApproval);
    }

    [Fact]
    public void AnApprovedQuotationRejectsEveryChange()
    {
        var quotation = ReadyQuotation();
        quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, Now.AddHours(1));
        var versionBefore = quotation.Version;

        Assert.Equal(
            ProjectErrors.StageInvalid,
            Rejected(() => Price(quotation, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15))).Code);
        Assert.Equal(
            ProjectErrors.StageInvalid,
            Rejected(() => quotation.SetProjectClientView(ProjectClientViewSettings.Default, Lead, Now)).Code);
        Assert.Equal(
            "quotation.quotation.not_editable",
            Rejected(() => quotation.UpdateProjectPlanHeader(Header(), Lead, Lead, Now, tasksAvailable: false)).Code);
        Assert.Equal(
            ProjectErrors.StageInvalid,
            Rejected(() => quotation.ReplaceProjectPlanScope(_prices.UnpricedScope(), Estimator, Now)).Code);
        Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => quotation.ReturnProjectToEstimation(Lead, Now)).Code);
        Assert.Equal("quotation.quotation.not_editable", Rejected(() => quotation.Void(Lead, Now)).Code);
        Assert.Equal("quotation.quotation.not_sent", Rejected(() => quotation.Expire(Now)).Code);
        Assert.Equal("quotation.quotation.status_not_convertible", Rejected(quotation.EnsureConvertibleToOrder).Code);
        Assert.Equal(
            "quotation.quotation.not_editable",
            Rejected(() => quotation.ApproveProject(ApprovedOn, ProjectApprovalChannel.Phone, NoPhases, Lead, Now)).Code);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(QuotationStatus.Approved, quotation.Status);
    }

    [Fact]
    public void AnUnknownOrRequiredPhaseIsRejected()
    {
        var quotation = ReadyQuotation();
        var versionBefore = quotation.Version;

        Assert.Throws<ArgumentException>(
            () => quotation.ApproveProject(
                ApprovedOn, ProjectApprovalChannel.Phone, new HashSet<Guid> { Guid.CreateVersion7() }, Lead, Now));
        Assert.Throws<ArgumentException>(
            () => quotation.ApproveProject(
                ApprovedOn, ProjectApprovalChannel.Phone, new HashSet<Guid> { _prices.Build }, Lead, Now));

        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Null(quotation.ProjectApproval);
    }

    // --- Enviar por correo (spec 2026-12-15 de envío, rebanada 6) ---

    [Fact]
    public void SendingAReadyDraftMarksItSentAndBumpsTheVersionOnce()
    {
        var quotation = ReadyQuotation();
        var versionBefore = quotation.Version;
        var sentAt = Now.AddHours(1);

        var undo = quotation.SendProject(Lead, sentAt);

        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(sentAt, quotation.SentAt);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(new ProjectSendUndo(QuotationStatus.Draft, null), undo);
    }

    [Fact]
    public void ResendingKeepsItSentAndReturnsThePreviousSentAt()
    {
        var quotation = ReadyQuotation();
        var firstSentAt = Now.AddHours(1);
        quotation.SendProject(Lead, firstSentAt);
        var versionBefore = quotation.Version;
        var resentAt = Now.AddHours(2);

        var undo = quotation.SendProject(OtherLead, resentAt);

        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(resentAt, quotation.SentAt);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(new ProjectSendUndo(QuotationStatus.Sent, firstSentAt), undo);
    }

    [Theory]
    [InlineData(QuotationStatus.Approved)]
    [InlineData(QuotationStatus.Voided)]
    [InlineData(QuotationStatus.Expired)]
    public void ASendOutsideDraftOrSentIsNotEditable(QuotationStatus status)
    {
        var quotation = ReadyQuotation();
        SeedStatus(quotation, status);
        var versionBefore = quotation.Version;

        Assert.Equal("quotation.quotation.not_editable", Rejected(() => quotation.SendProject(Lead, Now)).Code);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(status, quotation.Status);
        Assert.Null(quotation.SentAt);
    }

    [Fact]
    public void ASendBeforeReadyIsStageInvalid()
    {
        var estimating = NewPlan();
        var pricing = InPricing();
        Price(pricing, _prices.Edit(FortyThirtyThirty()), Account(), new DateOnly(2027, 1, 15));

        foreach (var quotation in new[] { estimating, pricing })
        {
            var versionBefore = quotation.Version;

            Assert.Equal(ProjectErrors.StageInvalid, Rejected(() => quotation.SendProject(Lead, Now)).Code);
            Assert.Equal(versionBefore, quotation.Version);
            Assert.Null(quotation.SentAt);
        }
    }

    [Fact]
    public void ASendWithPricingGapsIsPricingIncomplete()
    {
        var quotation = InPricing();
        Price(quotation);
        SeedPlan(quotation, quotation.ProjectPlan! with { Stage = ProjectQuotationStage.Ready });
        var versionBefore = quotation.Version;

        var error = Assert.Throws<ProjectPricingIncompleteException>(() => quotation.SendProject(Lead, Now));

        Assert.Equal("quotation.project.pricing_incomplete", error.Code);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
    }

    [Fact]
    public void ASendWithoutAPlanIsPlanRequired()
    {
        var standard = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0004", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now);

        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => standard.SendProject(Lead, Now)).Code);
        Assert.Equal(ProjectErrors.PlanRequired, Rejected(standard.EnsureProjectSendable).Code);
    }

    [Fact]
    public void RevertingASendRestoresStatusAndSentAt()
    {
        var quotation = ReadyQuotation();
        var versionBefore = quotation.Version;
        var updatedByBefore = quotation.UpdatedBy;
        var undo = quotation.SendProject(OtherLead, Now.AddHours(1));

        quotation.RevertProjectSend(undo, Now.AddHours(2));

        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Null(quotation.SentAt);
        Assert.Equal(versionBefore + 2, quotation.Version);
        Assert.Equal(OtherLead, quotation.UpdatedBy);
        Assert.NotEqual(updatedByBefore, quotation.UpdatedBy);
        Assert.Equal(Now.AddHours(2), quotation.UpdatedAt);
    }

    [Fact]
    public void RevertingAResendGoesBackToSentWithThePreviousSentAt()
    {
        var quotation = ReadyQuotation();
        var firstSentAt = Now.AddHours(1);
        quotation.SendProject(Lead, firstSentAt);
        var versionBefore = quotation.Version;
        var undo = quotation.SendProject(OtherLead, Now.AddHours(2));

        quotation.RevertProjectSend(undo, Now.AddHours(3));

        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(firstSentAt, quotation.SentAt);
        Assert.Equal(versionBefore + 2, quotation.Version);
    }

    // --- La fila de la lista (spec 777) ---

    [Fact]
    public void OnlyADraftPastItsPromisedDateIsOverdue()
    {
        var draft = NewPlan();
        var withoutDate = NewPlan();
        SeedPlan(withoutDate, withoutDate.ProjectPlan! with { PromisedOn = null });

        Assert.False(draft.IsProjectOverdue(new DateOnly(2027, 2, 1)));
        Assert.True(draft.IsProjectOverdue(new DateOnly(2027, 2, 2)));
        Assert.False(withoutDate.IsProjectOverdue(new DateOnly(2027, 2, 2)));
        foreach (var status in new[] { QuotationStatus.Sent, QuotationStatus.Approved, QuotationStatus.Voided })
        {
            var quotation = NewPlan();
            SeedStatus(quotation, status);
            Assert.False(quotation.IsProjectOverdue(new DateOnly(2027, 2, 2)));
        }
    }

    [Fact]
    public void ASentQuotationIsPastItsValidityFromTheNextDay()
    {
        // La vigencia del caso del prototipo es el 2027-01-20.
        Quotation In(QuotationStatus status)
        {
            var quotation = _prices.PricedQuotation();
            SeedStatus(quotation, status);
            return quotation;
        }

        Assert.False(In(QuotationStatus.Sent).IsPastValidity(new DateOnly(2027, 1, 20)));
        Assert.True(In(QuotationStatus.Sent).IsPastValidity(new DateOnly(2027, 1, 21)));
        Assert.True(In(QuotationStatus.Expired).IsPastValidity(new DateOnly(2027, 1, 21)));
        Assert.False(In(QuotationStatus.Draft).IsPastValidity(new DateOnly(2027, 1, 21)));
        Assert.False(In(QuotationStatus.Approved).IsPastValidity(new DateOnly(2027, 1, 21)));
        Assert.False(In(QuotationStatus.Voided).IsPastValidity(new DateOnly(2027, 1, 21)));
    }

    [Fact]
    public void OnlyAWrittenPriceCountsAsAProjectPrice()
    {
        var onlyClientView = _prices.UnpricedQuotation();
        onlyClientView.SetProjectClientView(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: true), Lead, Now);
        var blank = _prices.PricedQuotation(
            edit: _prices.Edit() with
            {
                Phases = [.. _prices.Edit().Phases.Select(phase => phase with { Price = null })],
                Items = [.. _prices.Edit().Items.Select(item => item with { Value = null })]
            });

        Assert.False(_prices.UnpricedQuotation().HasProjectPrice());
        Assert.False(onlyClientView.HasProjectPrice());
        Assert.True(_prices.PricedQuotation().HasProjectPrice());
        Assert.True(_prices.PricedQuotation(edit: _prices.GlobalEdit()).HasProjectPrice());
        Assert.False(blank.HasProjectPrice());
    }

    // El soporte y el valor de un ítem suman al total sin que haya precio de fase ni global.
    [Theory]
    [InlineData(ProjectPricingMode.PerPhase)]
    [InlineData(ProjectPricingMode.Global)]
    public void ASupportPriceOrAnItemValueAloneCountsAsAProjectPrice(ProjectPricingMode mode)
    {
        var blank = _prices.BlankEdit(mode);
        var supportOnly = blank with { Support = new ProjectSupport(30, 5_000_000m, _prices.ImplantationType) };
        var itemOnly = blank with
        {
            Items = [.. blank.Items.Select(item => item.Id == _prices.Workshops ? item with { Value = 4_000_000m } : item)]
        };

        Assert.False(_prices.PricedQuotation(edit: blank).HasProjectPrice());
        Assert.True(_prices.PricedQuotation(edit: supportOnly).HasProjectPrice());
        Assert.True(_prices.PricedQuotation(edit: itemOnly).HasProjectPrice());
    }
}
