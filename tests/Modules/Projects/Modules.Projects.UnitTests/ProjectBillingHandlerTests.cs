using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 631), pasos 4 y 5: el plan de cobro de un proyecto. El puerto hacia Quotations y el reloj son dobles; los
/// esperados son literales de la siembra del spec, no se calculan con el código bajo prueba.</summary>
public sealed class ProjectBillingHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-0000000000ff");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();

    private GetProjectBillingHandler Handler(
        Guid tenant, FakeTenantModules? modules = null, DateTimeOffset? now = null, params string[] permissions) => new(
        new FakeExecutionContext(tenant, permissions),
        modules ?? new FakeTenantModules(),
        _projects,
        _settings,
        new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository()),
        new ProjectBillingComposer(TestChargeComposer.Create(_charges, _members, plans: _plans), new FakeProjectsCompanyLookup()),
        new FakeTenantClock(now ?? new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero)));

    private Project BlankProject()
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    [Fact]
    public async Task TheOutOfScopeChargeIsOfferedOnlyWhenItCanBeMade()
    {
        async Task<IReadOnlyList<string>> ActionsAsync(Project project) =>
            (await Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
                .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None)).AllowedActions;

        Project Quoted(ProjectBillingMode mode, bool outOfScope)
        {
            var quotation = Guid.CreateVersion7();
            var project = Project.CreateFromQuotation(
                Tenant, "Portal", MemberId, new ProjectQuotationOrigin(quotation, "COT-0001", ClientId, "Verde Esencial S.A.S."),
                new QuotedScope([], [], string.Empty, string.Empty), null, DateTimeOffset.UtcNow);
            if (outOfScope)
            {
                project.AddStory("Filtro por sede", null, Guid.CreateVersion7(), MemberId, DateTimeOffset.UtcNow);
            }

            _projects.Add(project);
            _plans.Plans[quotation] = new ProjectsBillingPlan(mode, "COP", false, [], null, [], null, null, 0);
            return project;
        }

        var made = Quoted(ProjectBillingMode.Fixed, outOfScope: true);
        Assert.Contains("CreateOutOfScopeCharge", await ActionsAsync(made));
        Assert.DoesNotContain("CreateOutOfScopeCharge", await ActionsAsync(Quoted(ProjectBillingMode.Fixed, outOfScope: false)));
        Assert.DoesNotContain("CreateOutOfScopeCharge", await ActionsAsync(Quoted(ProjectBillingMode.Executed, outOfScope: true)));
        _charges.Stored.Add(ProjectCharge.StartOutOfScopeDraft(
            Tenant, made.Id, 1, "Fuera del alcance cotizado", "COP", null, DateTimeOffset.UtcNow));
        Assert.DoesNotContain("CreateOutOfScopeCharge", await ActionsAsync(made));
    }

    [Fact]
    public async Task ABlankProjectIsExecutedWithoutMilestonesInTheTenantCurrency()
    {
        var project = BlankProject();

        var billing = await Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal("Executed", billing.BillingMode);
        Assert.Equal("COP", billing.Currency);
        Assert.Empty(billing.Milestones);
        Assert.Empty(billing.Charges);
        Assert.Null(billing.Support);
        Assert.Null(billing.Totals.Agreed);
        Assert.Equal(0m, billing.Totals.Charged);
        Assert.Equal(0m, billing.Totals.Paid);
        Assert.Equal(0m, billing.Totals.Pending);
        Assert.Null(billing.CutDay);
        Assert.Equal(["EditBillingSettings", "ChooseBillingCompany", "CreateChargeDraft"], billing.AllowedActions);
        Assert.Equal(0, billing.Version);
    }

    // Tarjeta 731: la empresa facturaba en USD y ahora en COP. Los totales son los de la moneda del plan y lo demás va aparte, sin convertir.
    private async Task<ProjectBillingTotalsDto> TotalsOfABlankProjectAsync(params (string Currency, decimal Base, bool Paid)[] charges) =>
        (await BillingOfABlankProjectAsync(charges)).Totals;

    private async Task<ProjectBillingDto> BillingOfABlankProjectAsync(params (string Currency, decimal Base, bool Paid)[] charges)
    {
        var project = BlankProject();
        var at = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
        foreach (var (entry, index) in charges.Select((entry, index) => (entry, index)))
        {
            var charge = ProjectCharge.Mark(
                Tenant, project.Id, index + 1, ProjectChargeKind.Executed, "Horas", entry.Currency,
                new ProjectChargeAmounts(entry.Base, 0m, entry.Base, 0m), null, MemberId, at.AddMinutes(index));
            if (entry.Paid)
            {
                charge.SetInvoice("FV-1", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), at);
                charge.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), at);
            }

            _charges.Add(charge);
        }

        var billing = await Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);
        Assert.Equal("COP", billing.Currency);
        return billing;
    }

    // Un plan en COP puede traer cobros de otra moneda: cada uno dice la suya.
    [Fact]
    public async Task EveryChargeSaysItsOwnCurrency()
    {
        var billing = await BillingOfABlankProjectAsync(("COP", 1_000_000m, false), ("USD", 300m, false));

        Assert.Equal("COP", billing.Currency);
        Assert.Equal([(1L, "COP"), (2L, "USD")], billing.Charges.OrderBy(charge => charge.Number).Select(charge => (charge.Number, charge.Currency)));
    }

    [Fact]
    public async Task TheTotalsOfThePlanDoNotMixCurrencies()
    {
        var totals = await TotalsOfABlankProjectAsync(
            ("COP", 1_000_000m, true), ("COP", 500_000m, false), ("USD", 300m, true), ("USD", 200m, false));

        Assert.Equal((1_500_000m, 1_000_000m), (totals.Charged, totals.Paid));
        Assert.Equal([new ProjectBillingCurrencyTotalsDto("USD", 500m, 300m)], totals.OtherCurrencies);
    }

    [Fact]
    public async Task WithOneCurrencyTheListIsEmpty()
    {
        var totals = await TotalsOfABlankProjectAsync(("COP", 1_000_000m, true));

        Assert.Empty(totals.OtherCurrencies);
    }

    [Fact]
    public async Task TheNextCutUsesTheTenantDay()
    {
        var project = BlankProject();

        // 2027-02-01T03:00Z son las 22:00 del 31 de enero en Bogotá (UTC−5): el mes en curso todavía es enero.
        var billing = await Handler(
                Tenant, now: new DateTimeOffset(2027, 2, 1, 3, 0, 0, TimeSpan.Zero), permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);

        Assert.Equal(new DateOnly(2027, 1, 31), billing.NextCutOn);
    }

    [Fact]
    public async Task TheCutDayOfTheFrozenPlanTravelsAndMovesTheNextCut()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(ProjectBillingMode.Executed, "USD", false, [], null, [], 15, null, 0);

        // El 22 de diciembre el corte del día 15 ya pasó: el próximo es el 15 de enero.
        var billing = await BillingOfAsync(ProjectFromQuotation());

        Assert.Equal(15, billing.CutDay);
        Assert.Equal(new DateOnly(2027, 1, 15), billing.NextCutOn);
    }

    [Fact]
    public async Task WithoutBillingManageOrInAnotherTenantItIsDenied()
    {
        var project = BlankProject();
        var query = new GetProjectBillingQuery(Tenant, project.Id);

        var withoutPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(Tenant, permissions: [ProjectsPermissions.Read, ProjectsPermissions.Manage]).HandleAsync(query, CancellationToken.None));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(OtherTenant, permissions: ProjectsPermissions.BillingManage).HandleAsync(query, CancellationToken.None));

        Assert.Equal("authorization.denied", withoutPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
    }

    [Fact]
    public async Task WithTheModuleOffItIsModuleNotEnabled()
    {
        var project = BlankProject();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(Tenant, new FakeTenantModules([]), permissions: ProjectsPermissions.BillingManage)
                .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
    }

    [Fact]
    public async Task AnUnknownProjectIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
                .HandleAsync(new GetProjectBillingQuery(Tenant, Guid.CreateVersion7()), CancellationToken.None));

        Assert.Equal("projects.project.not_found", error.Code);
    }

    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DiscoveryDeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid ClosingId = Guid.Parse("01900000-0000-7000-8000-000000000b03");
    private static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");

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

    private Task<ProjectBillingDto> BillingOfAsync(Project project) =>
        Handler(Tenant, permissions: ProjectsPermissions.BillingManage)
            .HandleAsync(new GetProjectBillingQuery(Tenant, project.Id), CancellationToken.None);

    [Fact]
    public async Task AFixedProjectShowsItsMilestonesSupportAndTotals()
    {
        // Los montos son los de la siembra del spec, en USD (la empresa es COP): lo que se lee es lo congelado, no se recalcula.
        SeedFixedPlan();

        var billing = await BillingOfAsync(ProjectFromQuotation());

        Assert.Equal("Fixed", billing.BillingMode);
        Assert.Equal("USD", billing.Currency);
        Assert.Null(billing.NextCutOn);
        Assert.Null(billing.CutDay);
        Assert.Equal(
            [AdvanceId, DiscoveryDeliveryId, ClosingId, MobilePhase], billing.Milestones.Select(milestone => milestone.Id));
        Assert.Equal(
            ["Anticipo", "Entrega de Descubrimiento", "Cierre", "App móvil"], billing.Milestones.Select(milestone => milestone.Name));
        Assert.Equal(
            ["Approval", "PhaseDelivery", "Date", "PhaseDelivery"], billing.Milestones.Select(milestone => milestone.Trigger));
        Assert.Equal([null, DiscoveryPhase, null, MobilePhase], billing.Milestones.Select(milestone => milestone.PhaseId));
        Assert.Equal([null, null, new DateOnly(2027, 3, 31), null], billing.Milestones.Select(milestone => milestone.Date));
        Assert.Equal([40m, null, 10m, null], billing.Milestones.Select(milestone => milestone.Percent));
        Assert.Equal([4000000m, 5000000m, 1000000m, 2000000m], billing.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([3000000m, 5000000m, 0m, 2000000m], billing.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([1000000m, 0m, 1000000m, 0m], billing.Milestones.Select(milestone => milestone.ExemptBase));
        Assert.Equal([570000m, 950000m, 0m, 380000m], billing.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([4570000m, 5950000m, 1000000m, 2380000m], billing.Milestones.Select(milestone => milestone.Total));
        Assert.All(billing.Milestones, milestone => Assert.Null(milestone.ChargeId));
        var support = Assert.IsType<ProjectBillingSupportDto>(billing.Support);
        Assert.Equal(500000m, support.Base);
        Assert.Equal(500000m, support.TaxableBase);
        Assert.Equal(0m, support.ExemptBase);
        Assert.Equal(95000m, support.TaxAmount);
        Assert.Equal(595000m, support.Total);
        Assert.Null(support.ChargeId);
        Assert.Empty(billing.Charges);
        Assert.Equal(12500000m, billing.Totals.Agreed);
        Assert.Equal(0m, billing.Totals.Charged);
        Assert.Equal(0m, billing.Totals.Paid);
        Assert.Equal(12500000m, billing.Totals.Pending);
        // Con todo pendiente, la raíz ofrece marcar o anular un hito y marcar el soporte (tarjeta 633, D-6).
        Assert.Equal(["ChargeMilestone", "VoidMilestone", "ChargeSupport", "EditBillingSettings"], billing.AllowedActions);
        // Sin fila de ajustes de cobro la versión es 0, la convención IfMatchZero.
        Assert.Equal(0, billing.Version);
    }

    [Fact]
    public async Task TheVersionIsTheOneOfTheBillingSettings()
    {
        var project = BlankProject();
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, DateTimeOffset.UtcNow);
        for (var change = 1; change <= 3; change++)
        {
            // Cada guardado que cambia el equipo sube la versión una vez.
            settings.ReplaceTeam([new ProjectTeamAssignment(MemberId, Guid.CreateVersion7())], DateTimeOffset.UtcNow);
        }

        _settings.Stored.Add(settings);

        var billing = await BillingOfAsync(project);

        Assert.Equal(3, settings.Version);
        Assert.Equal(3L, billing.Version);
    }

    [Fact]
    public async Task TheMilestoneAndSupportJsonKeepTheirShape()
    {
        // Caracterización (tarjeta 681): los montos son planos y en este orden. Los literales son los del contrato aprobado, no se calculan.
        SeedFixedPlan();

        var billing = await BillingOfAsync(ProjectFromQuotation());

        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        Assert.Equal(
            """{"id":"01900000-0000-7000-8000-000000000b01","name":"Anticipo","trigger":"Approval","phaseId":null,"date":null,"percent":40,"base":4000000,"taxableBase":3000000,"exemptBase":1000000,"taxAmount":570000,"total":4570000,"chargeId":null}""",
            System.Text.Json.JsonSerializer.Serialize(billing.Milestones[0], options));
        Assert.Equal(
            """{"base":500000,"taxableBase":500000,"exemptBase":0,"taxAmount":95000,"total":595000,"chargeId":null}""",
            System.Text.Json.JsonSerializer.Serialize(billing.Support, options));
    }

    [Theory]
    [InlineData(ProjectMilestoneTrigger.Approval, "Approval")]
    [InlineData(ProjectMilestoneTrigger.PhaseDelivery, "PhaseDelivery")]
    [InlineData(ProjectMilestoneTrigger.Closing, "Closing")]
    [InlineData(ProjectMilestoneTrigger.Date, "Date")]
    public async Task EveryTriggerTravelsByItsName(ProjectMilestoneTrigger trigger, string expected)
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            false,
            [new ProjectsBillingMilestone(AdvanceId, "Hito", trigger, null, null, null, AdvanceAmounts)],
            null,
            [], null, null, 0);

        var billing = await BillingOfAsync(ProjectFromQuotation());

        Assert.Equal(expected, Assert.Single(billing.Milestones).Trigger);
    }

    [Fact]
    public async Task AnExecutedProjectKeepsItsAdvanceAndHasNoAgreedTotal()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Executed,
            "USD",
            false,
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 20m, new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m, null)),
            ],
            null,
            [], null, null, 0);

        var billing = await BillingOfAsync(ProjectFromQuotation());

        Assert.Equal("Executed", billing.BillingMode);
        var advance = Assert.Single(billing.Milestones);
        Assert.Equal(2000000m, advance.Base);
        Assert.Equal(2380000m, advance.Total);
        Assert.Null(billing.Support);
        Assert.Null(billing.Totals.Agreed);
        Assert.Equal(2000000m, billing.Totals.Pending);
        Assert.Equal(new DateOnly(2026, 12, 31), billing.NextCutOn);
        // Sin soporte, no se ofrece marcarlo.
        Assert.Equal(["ChargeMilestone", "VoidMilestone", "EditBillingSettings", "CreateChargeDraft"], billing.AllowedActions);
    }

    // Spec 2026-12-22 (tarjeta 633), paso 7: el plan con cobros. Los mismos montos congelados de la siembra de la 631.
    private static readonly ProjectsBillingAmounts AdvanceAmounts = new(4000000m, 3000000m, 1000000m, 570000m, null);

    private void SeedFixedPlan() =>
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            false,
            [
                new ProjectsBillingMilestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 40m, AdvanceAmounts),
                new ProjectsBillingMilestone(
                    DiscoveryDeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null)),
                new ProjectsBillingMilestone(
                    ClosingId, "Cierre", ProjectMilestoneTrigger.Date, null, new DateOnly(2027, 3, 31), 10m, new ProjectsBillingAmounts(1000000m, 0m, 1000000m, 0m, null)),
                new ProjectsBillingMilestone(
                    MobilePhase, "App móvil", ProjectMilestoneTrigger.PhaseDelivery, MobilePhase, null, null,
                    new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m, null)),
            ],
            new ProjectsBillingAmounts(500000m, 500000m, 0m, 95000m, null),
            [], null, null, 0);

    private ProjectCharge Marked(Project project, long number, Guid? milestoneId, ProjectsBillingAmounts amounts, string concept = "Anticipo")
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, number, milestoneId is null ? ProjectChargeKind.Support : ProjectChargeKind.Milestone, concept, "USD",
            new ProjectChargeAmounts(amounts.Base, amounts.TaxableBase, amounts.ExemptBase, amounts.TaxAmount), milestoneId, MemberId,
            new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero).AddMinutes(number));
        _charges.Add(charge);
        return charge;
    }

    [Fact]
    public async Task AChargedMilestoneLeavesPendingAndCountsAsCharged()
    {
        SeedFixedPlan();
        _members.Names[MemberId] = "Lina Líder";
        var project = ProjectFromQuotation();
        var charge = Marked(project, 1, AdvanceId, AdvanceAmounts);

        var billing = await BillingOfAsync(project);

        Assert.Equal(charge.Id, billing.Milestones[0].ChargeId);
        Assert.All(billing.Milestones.Skip(1), milestone => Assert.Null(milestone.ChargeId));
        Assert.Equal(12500000m, billing.Totals.Agreed);
        Assert.Equal(4000000m, billing.Totals.Charged);
        Assert.Equal(0m, billing.Totals.Paid);
        Assert.Equal(8500000m, billing.Totals.Pending);
        var listed = Assert.Single(billing.Charges);
        Assert.Equal(charge.Id, listed.Id);
        Assert.Equal(1, listed.Number);
        Assert.Equal("Milestone", listed.Kind);
        Assert.Equal("Confirmed", listed.Status);
        Assert.Equal(4570000m, listed.Total);
        Assert.Equal("Lina Líder", listed.CreatedByName);
    }

    [Fact]
    public async Task AVoidedChargeCountsNowhereAndStaysInTheHistory()
    {
        SeedFixedPlan();
        var project = ProjectFromQuotation();
        var charge = Marked(project, 1, AdvanceId, AdvanceAmounts);
        charge.Void("Se marcó por error", InvoiceGates.Of(), new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

        var billing = await BillingOfAsync(project);

        // Lo anulado no cuenta como cobrado ni vuelve a «por cobrar» al anularse (D-3): el hito apunta a su cobro anulado.
        Assert.Equal(0m, billing.Totals.Charged);
        Assert.Equal(0m, billing.Totals.Paid);
        Assert.Equal(8500000m, billing.Totals.Pending);
        Assert.Equal(charge.Id, billing.Milestones[0].ChargeId);
        var listed = Assert.Single(billing.Charges);
        Assert.Equal("Voided", listed.Status);
        Assert.Equal("Se marcó por error", listed.VoidReason);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero), listed.VoidedAt);
    }

    [Fact]
    public async Task TheMilestonePointsToItsLatestCharge()
    {
        SeedFixedPlan();
        var project = ProjectFromQuotation();
        var first = Marked(project, 1, AdvanceId, AdvanceAmounts);
        first.Void("Se marcó por error", InvoiceGates.Of(), new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        var second = Marked(project, 2, AdvanceId, AdvanceAmounts);

        var billing = await BillingOfAsync(project);

        Assert.Equal(second.Id, billing.Milestones[0].ChargeId);
        Assert.Equal([second.Id, first.Id], billing.Charges.Select(charge => charge.Id));
        Assert.Equal(4000000m, billing.Totals.Charged);
        Assert.Equal(8500000m, billing.Totals.Pending);
    }

    [Fact]
    public async Task TheAllowedActionsFollowEachState()
    {
        SeedFixedPlan();
        var project = ProjectFromQuotation();
        var voidedAt = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        var nothingTouched = await BillingOfAsync(project);

        // Anticipo: cobrado. Entrega: anulada y sin reemplazo. Cierre: anulada y vuelta a marcar. App móvil: anulada al nacer. Soporte: cobrado.
        var advance = Marked(project, 1, AdvanceId, AdvanceAmounts);
        var delivery = Marked(project, 2, DiscoveryDeliveryId, new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null), "Entrega de Descubrimiento");
        delivery.Void("Se marcó por error", InvoiceGates.Of(), voidedAt);
        var closingFirst = Marked(project, 3, ClosingId, new ProjectsBillingAmounts(1000000m, 0m, 1000000m, 0m, null), "Cierre");
        closingFirst.Void("Se marcó por error", InvoiceGates.Of(), voidedAt);
        var closingSecond = Marked(project, 4, ClosingId, new ProjectsBillingAmounts(1000000m, 0m, 1000000m, 0m, null), "Cierre");
        var mobile = ProjectCharge.BornVoided(
            Tenant, project.Id, 5, "App móvil", "USD", new ProjectChargeAmounts(2000000m, 2000000m, 0m, 380000m), MobilePhase, MemberId,
            "Aún no se acuerda", voidedAt);
        _charges.Add(mobile);
        var support = Marked(project, 6, null, new ProjectsBillingAmounts(500000m, 500000m, 0m, 95000m, null), "Soporte");
        var touched = await BillingOfAsync(project);

        Assert.Equal(["ChargeMilestone", "VoidMilestone", "ChargeSupport", "EditBillingSettings"], nothingTouched.AllowedActions);
        Assert.Equal(["EditBillingSettings"], touched.AllowedActions);
        string[] ActionsOf(ProjectCharge charge) => touched.Charges.Single(listed => listed.Id == charge.Id).AllowedActions.ToArray();
        // Spec 2026-12-22 (tarjeta 635): un cobro Confirmed también se factura.
        Assert.Equal(["Void", "Invoice"], ActionsOf(advance));
        Assert.Equal(["Charge"], ActionsOf(delivery));
        Assert.Empty(ActionsOf(closingFirst));
        Assert.Equal(["Void", "Invoice"], ActionsOf(closingSecond));
        Assert.Equal(["Charge"], ActionsOf(mobile));
        Assert.Equal(["Void", "Invoice"], ActionsOf(support));

        // Facturado a mano: corregir o quitar la factura, o marcar el pago. Pagado: corregir o quitar el pago, y la factura no se toca.
        var other = ProjectFromQuotation();
        var invoiced = Marked(other, 7, AdvanceId, AdvanceAmounts);
        invoiced.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), voidedAt);
        var paid = Marked(other, 8, DiscoveryDeliveryId, new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null), "Entrega de Descubrimiento");
        paid.SetInvoice("FV-1025", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), voidedAt);
        paid.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), voidedAt);
        var billing = await BillingOfAsync(other);
        string[] ActionsOfOther(ProjectCharge charge) => billing.Charges.Single(listed => listed.Id == charge.Id).AllowedActions.ToArray();
        Assert.Equal(["EditInvoice", "RemoveInvoice", "MarkPaid"], ActionsOfOther(invoiced));
        Assert.Equal(["EditPayment", "RemovePayment"], ActionsOfOther(paid));
    }

    [Fact]
    public async Task APaidChargeCountsAsPaidAndKeepsPending()
    {
        // Pasa sin tocar el cálculo, que es de la 633: fija la regla con las transiciones reales de facturar y pagar (D-15).
        SeedFixedPlan();
        var project = ProjectFromQuotation();
        var advance = Marked(project, 1, AdvanceId, AdvanceAmounts);
        var delivery = Marked(project, 2, DiscoveryDeliveryId, new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null), "Entrega de Descubrimiento");
        var today = new DateOnly(2026, 12, 22);
        var at = new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero);
        advance.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), at);
        advance.SetPayment(new DateOnly(2026, 12, 21), null, today, at);
        delivery.SetInvoice("FV-1025", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), at);

        var paid = await BillingOfAsync(project);

        Assert.Equal(12500000m, paid.Totals.Agreed);
        Assert.Equal(9000000m, paid.Totals.Charged);
        Assert.Equal(4000000m, paid.Totals.Paid);
        Assert.Equal(3500000m, paid.Totals.Pending);
        Assert.Equal("Paid", paid.Charges.Single(listed => listed.Id == advance.Id).Status);
        Assert.Equal("Invoiced", paid.Charges.Single(listed => listed.Id == delivery.Id).Status);

        advance.RemovePayment(advanceInUse: false, at.AddMinutes(1));
        var unpaid = await BillingOfAsync(project);

        Assert.Equal(0m, unpaid.Totals.Paid);
        Assert.Equal(9000000m, unpaid.Totals.Charged);
        Assert.Equal(3500000m, unpaid.Totals.Pending);
        Assert.Equal(12500000m, unpaid.Totals.Agreed);
    }

    // Tarjeta 655: con hito de anticipo y sin pago es un objeto en ceros (hay anticipo, pero no hay qué descontar); sin anticipo que descontar, null.
    [Fact]
    public async Task TheBillingPlanShowsItsAdvance()
    {
        var advanceAmounts = new ProjectsBillingAmounts(2000000m, 2000000m, 0m, 380000m, null);
        ProjectsBillingPlan PlanOf(ProjectBillingMode mode, bool withAdvance) => new(
            mode,
            "COP",
            false,
            withAdvance
                ? [new ProjectsBillingMilestone(AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, null, advanceAmounts)]
                : [],
            null,
            [],
            null,
            null, 0);
        var at = new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero);
        _plans.Plans[QuotationId] = PlanOf(ProjectBillingMode.Executed, withAdvance: true);
        var project = ProjectFromQuotation();
        var advance = Marked(project, 1, AdvanceId, advanceAmounts);
        advance.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), at);

        var unpaid = (await BillingOfAsync(project)).Advance;
        advance.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), at);
        var paid = (await BillingOfAsync(project)).Advance;
        _plans.Plans[QuotationId] = PlanOf(ProjectBillingMode.Fixed, withAdvance: true);
        var fixedPrice = (await BillingOfAsync(project)).Advance;
        _plans.Plans[QuotationId] = PlanOf(ProjectBillingMode.Executed, withAdvance: false);
        var withoutMilestone = (await BillingOfAsync(project)).Advance;
        var blank = (await BillingOfAsync(BlankProject())).Advance;

        Assert.Equal(new ProjectAdvanceDto(0m, null, 0m, null, null, null, 0m), unpaid);
        Assert.Equal(new ProjectAdvanceDto(2000000m, new DateOnly(2026, 12, 21), 0m, null, null, null, 2000000m), paid);
        Assert.Null(fixedPrice);
        Assert.Null(withoutMilestone);
        Assert.Null(blank);
    }

    [Fact]
    public async Task AQuotationWithoutAFrozenPlanFailsLoudly()
    {
        var project = ProjectFromQuotation();

        await Assert.ThrowsAsync<InvalidOperationException>(() => BillingOfAsync(project));
    }
}
