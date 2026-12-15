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
        Assert.Null(quotation.ProjectScope);
        Assert.Null(quotation.ProjectPricingMode);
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
    public void EnsureNoProjectPlanRejectsOnlyPlanQuotations()
    {
        var standard = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0002", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now);
        var november = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0003", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now, QuotationKind.Project);

        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => NewPlan().EnsureNoProjectPlan()).Code);
        standard.EnsureNoProjectPlan();
        november.EnsureNoProjectPlan();
    }

    [Fact]
    public void ThePlanTransitionsNeedAPlan()
    {
        var november = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0003", ClientId, Lead, null, null, null, QuotationParties.Empty, null,
            "COP", false, [], MunicipalContext.None, Lead, Now, QuotationKind.Project);

        Assert.Equal(
            ProjectErrors.PlanRequired, Rejected(() => november.ReplaceProjectPlanScope(CompleteScope(), Lead, Now)).Code);
        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => november.SubmitProjectScope(Lead, Now)).Code);
        Assert.Equal(ProjectErrors.PlanRequired, Rejected(() => november.ReturnProjectToEstimation(Lead, Now)).Code);
        Assert.Equal(
            ProjectErrors.PlanRequired, Rejected(() => november.UpdateProjectPlanHeader(Header(), Lead, Lead, Now, tasksAvailable: true)).Code);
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
}
