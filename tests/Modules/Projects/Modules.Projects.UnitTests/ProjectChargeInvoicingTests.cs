using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>El cobro visto por un facturador (spec 2026-12-23, tarjeta 676). Las cifras son literales hechos a mano.</summary>
public sealed class ProjectChargeInvoicingTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c11");
    private static readonly Guid Development = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Design = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Training = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid Build = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Launch = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid Added = Guid.Parse("00000000-0000-0000-0000-0000000000a3");
    private static readonly Guid AdvanceMilestone = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid BuildMilestone = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly Guid LaunchMilestone = Guid.Parse("00000000-0000-0000-0000-0000000000b3");
    // 23-dic a las 15:00 UTC: el mismo día en Bogotá.
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeClientPurchaseOrderRepository _orders = new();
    private readonly FakeServiceTypeRepository _serviceTypes = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectAddedMilestoneRepository _added = new();
    private readonly FakeProjectsBillingPlanSource _plans = new()
    {
        DefaultPlan = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "COP",
            false,
            [
                new(AdvanceMilestone, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, null, Amounts(1m, 0m, 0m)),
                new(BuildMilestone, "Entrega de construcción", ProjectMilestoneTrigger.PhaseDelivery, Build, null, null, Amounts(1m, 0m, 0m)),
                new(LaunchMilestone, "Entrega de salida", ProjectMilestoneTrigger.PhaseDelivery, Launch, null, null, Amounts(1m, 0m, 0m)),
            ],
            null,
            [],
            null,
            new ProjectsBillingIssuer(Company, "Bancolombia", "100-COP", "COP", "CO", true), 0),
    };

    private static ProjectsBillingAmounts Amounts(decimal taxable, decimal exempt, decimal tax) =>
        new(taxable + exempt, taxable, exempt, tax, null);

    // Construcción: Desarrollo (19 %). Salida: sólo Capacitación (exenta). Agregada después: Diseño (19 %). Y un suelto de Desarrollo.
    public ProjectChargeInvoicingTests()
    {
        _plans.ServiceValues =
        [
            Value(Build, Development, 19, 6_000_000m),
            Value(Launch, Training, 0, 2_000_000m),
            Value(Added, Design, 19, 5_000_000m, optional: true),
            Value(null, Development, 19, 1_000_000m),
            new ProjectsQuotedServiceValue(null, false, true, Design, "Diseño", Design, true, 19, 500_000m),
        ];
        _members.Names[Walter] = "Walter Trabajador";
    }

    private static ProjectsQuotedServiceValue Value(Guid? phase, Guid type, int tax, decimal value, bool optional = false) =>
        new(phase, optional, false, type, type == Development ? "Desarrollo" : type == Design ? "Diseño" : "Capacitación", type, true, tax, value);

    private ProjectChargeInvoicing Invoicing(IExecutionContext context)
    {
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), _added);
        return new ProjectChargeInvoicing(
            context, new FakeTenantModules(), _projects, _charges, TestChargeComposer.Gates(_settings, _orders), planReader, _settings,
            _serviceTypes, _catalog, _members, new FakeTenantClock(Now));
    }

    private Task<ProjectChargeInvoicingFacts> ReadAsync(Project project, ProjectCharge charge) =>
        Invoicing(new FakeExecutionContext(Tenant, ProjectsPermissions.BillingManage))
            .GetAsync(new ProjectChargeKey(Tenant, project.Id, charge.Id), CancellationToken.None);

    private Project Quoted()
    {
        var project = Project.CreateFromQuotation(
            Tenant, "Portal de clientes", Walter,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty), null, Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private Project Blank()
    {
        var project = Project.CreateBlank(Tenant, "Portal de clientes", Walter, ClientId, "Verde Esencial S.A.S.", Now);
        project.PullActivity();
        _projects.Add(project);
        return project;
    }

    private ProjectCharge Milestone(
        Project project, Guid milestoneId, decimal taxable, decimal exempt, decimal tax, string concept = "Anticipo",
        IReadOnlyList<ProjectTaxedBase>? taxedBases = null)
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 12, ProjectChargeKind.Milestone, concept, "COP",
            new ProjectChargeAmounts(taxable + exempt, taxable, exempt, tax), milestoneId, null, Now, taxedBases);
        _charges.Stored.Add(charge);
        return charge;
    }

    private static (Guid, decimal, decimal)[] LinesOf(ProjectChargeInvoicingFacts facts) =>
        facts.Lines.Select(line => (line.Service.ServiceTypeId, line.Base, line.TaxAmount)).ToArray();

    [Fact]
    public async Task WithoutTheBillingPermissionOrFromAnotherCompanyItIsDenied()
    {
        var project = Quoted();
        var charge = Milestone(project, AdvanceMilestone, 100m, 0m, 19m);

        foreach (var context in new[]
        {
            new FakeExecutionContext(Tenant, ProjectsPermissions.Manage),
            new FakeExecutionContext(Guid.CreateVersion7(), ProjectsPermissions.BillingManage),
        })
        {
            // Con un cobro que no existe: se niega antes de leerlo.
            var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
                Invoicing(context).GetAsync(new ProjectChargeKey(Tenant, project.Id, Guid.CreateVersion7()), CancellationToken.None));
            Assert.Equal("authorization.denied", denied.Code);
        }

        var allowed = Invoicing(new FakeExecutionContext(Tenant, ProjectsPermissions.BillingManage));
        var noProject = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            allowed.GetAsync(new ProjectChargeKey(Tenant, Guid.CreateVersion7(), charge.Id), CancellationToken.None));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            allowed.GetAsync(new ProjectChargeKey(Tenant, project.Id, Guid.CreateVersion7()), CancellationToken.None));
        Assert.Equal(("projects.project.not_found", "projects.charge.not_found"), (noProject.Code, noCharge.Code));
    }

    [Fact]
    public async Task TheObservationsCarryTheOrderInForce()
    {
        var project = Quoted();
        var charge = Milestone(project, AdvanceMilestone, 100m, 0m, 19m);

        var without = await ReadAsync(project, charge);
        var order = ClientPurchaseOrder.Create(
            Tenant, project.Id,
            new ClientPurchaseOrderData("OC-2026-311", new DateOnly(2026, 12, 1), null, "COP", null, Guid.CreateVersion7(), "oc.pdf", []),
            Now);
        _orders.Add(order);
        charge.SetPurchaseOrder(order.Id, currentInForce: false, Now);
        var with = await ReadAsync(project, charge);
        order.Void("Se reemplaza", [], Now);
        var voided = await ReadAsync(project, charge);

        Assert.Equal("Cobro 12. Anticipo. Proyecto Portal de clientes.", without.Observations);
        Assert.Equal("Cobro 12. Orden de compra OC-2026-311. Anticipo. Proyecto Portal de clientes.", with.Observations);
        Assert.Equal("Cobro 12. Anticipo. Proyecto Portal de clientes.", voided.Observations);
    }

    [Fact]
    public async Task AMilestoneThatIsNotOfAPhaseUsesTheWholeQuotedScope()
    {
        var project = Quoted();
        // 6.000.000 de fase y 1.000.000 sueltos de Desarrollo, sin la opcional ni el soporte; 2.000.000 exentos.
        var charge = Milestone(project, AdvanceMilestone, 700_000m, 200_000m, 133_000m);

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Development, 700_000m, 133_000m), (Training, 200_000m, 0m)], LinesOf(facts));
    }

    [Fact]
    public async Task APhaseMilestoneUsesTheServicesOfItsPhase()
    {
        var project = Quoted();
        var charge = Milestone(project, BuildMilestone, 1_000_000m, 0m, 190_000m, "Entrega de construcción");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Development, 1_000_000m, 190_000m)], LinesOf(facts));
        Assert.Equal("Entrega de construcción", facts.Concept);
    }

    [Fact]
    public async Task AnAddedOptionalPhaseUsesItsOwnServices()
    {
        var project = Quoted();
        var added = ProjectAddedMilestone.Create(
            Tenant, project.Id, Added, "App móvil", OptionalPhasePaymentPlan.FixedAmount,
            new ProjectChargeAmounts(500_000m, 500_000m, 0m, 95_000m), Now);
        _added.Add(added);
        var charge = Milestone(project, added.Id, 500_000m, 0m, 95_000m, "App móvil");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Design, 500_000m, 95_000m)], LinesOf(facts));
    }

    // Un hito del líder puede traer el id de una fase opcional aceptada, que también nombra el suyo: vale el primero, como al marcar.
    [Fact]
    public async Task TwoMilestonesWithTheSameIdUseTheFirstOne()
    {
        var project = Quoted();
        _plans.Plans[project.QuotationId!.Value] = _plans.DefaultPlan! with
        {
            Milestones =
            [
                new(BuildMilestone, "Entrega de construcción", ProjectMilestoneTrigger.PhaseDelivery, Build, null, null, Amounts(1m, 0m, 0m)),
                new(BuildMilestone, "App móvil", ProjectMilestoneTrigger.PhaseDelivery, Added, null, null, Amounts(1m, 0m, 0m)),
            ],
        };
        var charge = Milestone(project, BuildMilestone, 1_000_000m, 0m, 190_000m, "Entrega de construcción");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Development, 1_000_000m, 190_000m)], LinesOf(facts));
    }

    [Fact]
    public async Task AMilestoneWithABaseItsPhaseLacksUsesTheWholeScope()
    {
        var project = Quoted();
        // La fase de salida sólo tiene exentos, y el hito trae base gravada: ese lado sale de todo el alcance.
        var charge = Milestone(project, LaunchMilestone, 300_000m, 100_000m, 57_000m, "Entrega de salida");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Development, 300_000m, 57_000m), (Training, 100_000m, 0m)], LinesOf(facts));
    }

    // Fase A al 19 % y fase B al 5 %, 10.000.000 cada una.
    private Project TwoPhasesOfTwoRates(decimal? percent)
    {
        var project = Quoted();
        _plans.ServiceValues = [Value(Build, Development, 19, 10_000_000m), Value(Launch, Training, 5, 10_000_000m)];
        _plans.Plans[project.QuotationId!.Value] = _plans.DefaultPlan! with
        {
            Milestones =
            [
                new(BuildMilestone, "Entrega de construcción", ProjectMilestoneTrigger.PhaseDelivery, Build, null, percent,
                    Amounts(1m, 0m, 0m)),
            ],
        };
        return project;
    }

    // Acordado por porcentaje, el hito no salió de su fase sino de la mezcla general.
    [Fact]
    public async Task APhaseMilestoneAgreedByPercentUsesTheWholeScope()
    {
        var project = TwoPhasesOfTwoRates(50m);
        var charge = Milestone(project, BuildMilestone, 10_000_000m, 0m, 1_200_000m, "Entrega de construcción");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Development, 5_000_000m, 950_000m), (Training, 5_000_000m, 250_000m)], LinesOf(facts));
    }

    // Por monto y mayor que su fase: el resto salió de la mezcla de lo demás, y el IVA del cobro lo dice.
    [Fact]
    public async Task APhaseMilestoneByAmountOverItsPhaseTakesTheRestFromTheScope()
    {
        var project = TwoPhasesOfTwoRates(null);
        var charge = Milestone(project, BuildMilestone, 15_000_000m, 0m, 2_150_000m, "Entrega de construcción");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Development, 10_000_000m, 1_900_000m), (Training, 5_000_000m, 250_000m)], LinesOf(facts));
    }

    // Tarjeta 731: la fase al 19 % y, sueltos, el 5 % y el 8 %. El hito por monto pasa su fase y junta las tres tasas.
    private (Project Project, ProjectCharge Charge) OverAPhaseWithThreeRates(IReadOnlyList<ProjectTaxedBase>? taxedBases)
    {
        var project = Quoted();
        _plans.ServiceValues =
        [
            Value(Build, Development, 19, 1_000_000m), Value(null, Design, 5, 600_000m), Value(null, Training, 8, 200_000m),
        ];
        return (project, Milestone(
            project, BuildMilestone, 1_400_000m, 0m, 213_000m, "Entrega de construcción", taxedBases));
    }

    [Fact]
    public async Task APhaseMilestoneOverItsPhaseWithThreeRatesAddsUp()
    {
        var (project, charge) = OverAPhaseWithThreeRates([new(19, 1_000_000m), new(8, 100_000m), new(5, 300_000m)]);

        var facts = await ReadAsync(project, charge);

        Assert.Equal(
            [(Development, 1_000_000m, 190_000m), (Training, 100_000m, 8_000m), (Design, 300_000m, 15_000m)], LinesOf(facts));
        Assert.Equal(1_613_000m, facts.Lines.Sum(line => line.Base + line.TaxAmount));
    }

    // El límite, escrito: un cobro sin desglose (una aprobación anterior) con tres tasas no cuadra, y se ve.
    [Fact]
    public async Task WithoutTheBreakdownThreeRatesAreStillAVisibleMismatch()
    {
        var (project, charge) = OverAPhaseWithThreeRates(null);

        var facts = await ReadAsync(project, charge);

        Assert.NotEqual(1_613_000m, facts.Lines.Sum(line => line.Base + line.TaxAmount));
    }

    // El recálculo de la 670 le pone porcentaje al hito agregado: sigue siendo de su fase.
    [Fact]
    public async Task ARecalculatedAddedMilestoneStillUsesItsOwnPhase()
    {
        var project = Quoted();
        var added = ProjectAddedMilestone.Create(
            Tenant, project.Id, Added, "App móvil", OptionalPhasePaymentPlan.RecalculatePercentages,
            new ProjectChargeAmounts(500_000m, 500_000m, 0m, 95_000m), Now);
        _added.Add(added);
        var charge = Milestone(project, added.Id, 500_000m, 0m, 95_000m, "App móvil");

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Design, 500_000m, 95_000m)], LinesOf(facts));
    }

    // Lleva la cuenta bancaria: no se imprime.
    [Fact]
    public async Task TheFactsOfAChargeAreNotPrinted()
    {
        var project = Quoted();

        var facts = await ReadAsync(project, Milestone(project, AdvanceMilestone, 100m, 0m, 19m));

        Assert.Equal("ProjectChargeInvoicingFacts { }", facts.ToString());
    }

    [Fact]
    public async Task ASupportChargeUsesTheTypeOfTheSupport()
    {
        var project = Quoted();
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 3, ProjectChargeKind.Support, "Soporte", "COP",
            new ProjectChargeAmounts(100_000m, 100_000m, 0m, 19_000m), null, null, Now);
        _charges.Stored.Add(charge);

        var facts = await ReadAsync(project, charge);

        Assert.Equal([(Design, 100_000m, 19_000m)], LinesOf(facts));
    }

    [Fact]
    public async Task TheHoursOfAChargeAreDiscountedByItsAdvance()
    {
        var project = Blank();
        var variant = _catalog.Add(isService: false);
        var type = ServiceType.Create(
            Tenant, "Consultoría", new ServiceVariantSnapshot(variant.VariantId, variant.ProductId, variant.Name, variant.Code), Now);
        type.Archive(Now);
        _serviceTypes.Add(type);
        var charge = ProjectCharge.StartDraft(
            Tenant, project.Id, 4, "Horas trabajadas", "COP", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), null, Now);
        var line = new ChargeDraftLine(
            new ClaimedHour(Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Talleres", null, Walter, new DateOnly(2026, 12, 10), 60, type.Id),
            Guid.CreateVersion7(), "Desarrollo", 300_000m, ProjectRateSource.Settings,
            new ChargeServiceType(type.Id, "Consultoría", 19), 19, 300_000m, Late: false, Included: true);
        _charges.AddLines(charge.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(200_000m, 200_000m, 0m, 38_000m), 100_000m),
            new ProjectChargeIssuer(Company, "QCode S.A.S.", true),
            Guid.CreateVersion7(),
            Now));
        _charges.Stored.Add(charge);

        var facts = await ReadAsync(project, charge);

        var invoiced = Assert.Single(facts.Lines);
        Assert.Equal((200_000m, 38_000m), (invoiced.Base, invoiced.TaxAmount));
        // El producto que el tipo tiene hoy, también archivado.
        Assert.Equal((variant.VariantId, false, "Consultoría"), (invoiced.Service.VariantId, invoiced.Service.IsService, invoiced.Service.Name));
        Assert.Equal((Company, "COP", new DateOnly(2026, 12, 23), Walter, "Walter Trabajador"),
            (facts.CompanyId!.Value, facts.Currency, facts.Today, facts.ResponsibleMemberId, facts.ResponsibleName));
    }

    [Fact]
    public async Task TheAccountOfTheLivePreInvoiceWins()
    {
        var project = Quoted();
        var charge = Milestone(project, AdvanceMilestone, 100m, 0m, 19m);

        var fromTheQuotation = await ReadAsync(project, charge);
        charge.GeneratePreInvoice(
            1, new ProjectBillingPayee(Company, new ProjectBillingAccount("Davivienda", "999", "COP")), preInvoiceRequired: true, Now);
        var fromThePreInvoice = await ReadAsync(project, charge);
        charge.VoidPreInvoice("Otra cuenta", InvoiceGates.Of(), Now);
        var afterVoiding = await ReadAsync(project, charge);

        Assert.Equal(("Bancolombia", "100-COP"), (fromTheQuotation.Account!.BankName, fromTheQuotation.Account.AccountNumber));
        Assert.Equal(("Davivienda", "999"), (fromThePreInvoice.Account!.BankName, fromThePreInvoice.Account.AccountNumber));
        Assert.Equal("Bancolombia", afterVoiding.Account!.BankName);
    }

    [Fact]
    public async Task AChargeTheAdvanceCoveredHasNothingToBill()
    {
        var project = Quoted();
        var charge = Milestone(project, AdvanceMilestone, 0m, 0m, 0m);

        var facts = await ReadAsync(project, charge);

        Assert.Equal(["projects.charge.nothing_to_bill"], facts.Blockers);
        Assert.False(facts.CanBePrepared);
        Assert.Empty(facts.Lines);
    }

    [Fact]
    public async Task AChargeThatIsNotConfirmedHasNoLines()
    {
        var project = Quoted();
        var charge = Milestone(project, AdvanceMilestone, 100m, 0m, 19m);
        charge.Void("Error", InvoiceGates.Of(), Now);

        var facts = await ReadAsync(project, charge);

        Assert.Equal(["projects.charge.not_confirmed"], facts.Blockers);
        Assert.False(facts.CanBePrepared);
        Assert.Empty(facts.Lines);
    }

    [Fact]
    public async Task ABlockedChargeThatIsConfirmedStillHasItsLines()
    {
        var project = Quoted();
        var charge = Milestone(project, BuildMilestone, 100m, 0m, 19m);
        charge.GeneratePreInvoice(1, new ProjectBillingPayee(Company, null), preInvoiceRequired: true, Now);
        var stored = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        stored.ChangeBilling(new ProjectBillingChange(null, null, null, true, false), null, new DateOnly(2026, 12, 23), Now);
        _settings.Add(stored);

        var facts = await ReadAsync(project, charge);

        Assert.Equal(["projects.charge.pre_invoice_not_accepted"], facts.Blockers);
        Assert.True(facts.CanBePrepared);
        Assert.Single(facts.Lines);
    }
}
