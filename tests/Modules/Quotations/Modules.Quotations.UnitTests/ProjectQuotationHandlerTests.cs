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
        new(Development, "Desarrollo", 120_000m, false, 1),
        new(Design, "Diseño", 110_000m, false, 2),
    ];

    private static Quotation NewPlan() =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, Lead,
            new ProjectPlanHeader("Portal de pacientes", "Un portal para agendar citas", Estimator.Value, null),
            "COP", false, [], Lead, Now);

    private static StubQuotationCustomerLookup Customer() =>
        new(new QuotationCustomerRef(ClientId, TenantId, "CUC-1", true, "Ferretería El Tornillo", null, null, false, false));

    private static ProjectQuotationComposer NewComposer(IExecutionContext context) =>
        new(
            Customer(),
            new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"),
            new StubProjectRoleDirectory(Roles),
            FixedTenantModules.Simulated,
            new StubMembershipDirectory(Lead.Value),
            context);

    [Fact]
    public async Task AnInactiveLeadOrEstimatorIsMemberInvalid()
    {
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();
        var context = new StubExecutionContext(SubjectId, TenantId);
        var handler = new CreateProjectQuotationHandler(
            new StubQuotationRepository(NewPlan()),
            unitOfWork,
            audit,
            Customer(),
            new FixedTenantDefaultCurrency(),
            new StubQuotationWithholdingLookup(),
            new SequentialQuotationNumberGenerator(),
            new DefaultNumberingFormats(),
            // El líder está activo; el estimador no aparece (suspendido, de otro tenant o inexistente).
            new StubQuotationActiveMembers(Lead.Value),
            new StubMembershipDirectory(Lead.Value),
            context,
            new FixedTenantClock(Now),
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
        var handler = new CreateProjectQuotationHandler(
            new StubQuotationRepository(NewPlan()), unitOfWork, new RecordingQuotationAuditPublisher(), Customer(),
            new FixedTenantDefaultCurrency(), new StubQuotationWithholdingLookup(), new SequentialQuotationNumberGenerator(),
            new DefaultNumberingFormats(), new StubQuotationActiveMembers(Lead.Value, Estimator.Value),
            new StubMembershipDirectory(Lead.Value), context, new FixedTenantClock(Now), FixedTenantModules.Simulated,
            new CreateProjectQuotationValidator(), NewComposer(context));

        var error = await Assert.ThrowsAsync<ValidationException>(() => handler.HandleAsync(
            new CreateProjectQuotationCommand(
                TenantId, new CreateProjectQuotationRequest(ClientId, " ", "Un portal", Lead.Value, Estimator.Value, null)),
            TestContext.Current.CancellationToken));

        Assert.Equal("Name", Assert.Single(error.Errors).PropertyName);
        Assert.Equal(0, unitOfWork.Saves);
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

    private static async Task<ProjectQuotationDto> GetAsync(Quotation quotation, IExecutionContext context) =>
        await new GetProjectQuotationHandler(
            new StubQuotationRepository(quotation), context, FixedTenantModules.Simulated, NewComposer(context))
            .HandleAsync(new GetProjectQuotationQuery(TenantId, quotation.Id.Value), TestContext.Current.CancellationToken);
}
