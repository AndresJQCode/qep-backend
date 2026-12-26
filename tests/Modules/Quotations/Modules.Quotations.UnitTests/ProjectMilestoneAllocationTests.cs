using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>El plan de pagos (spec 2026-12-15 de precio, §2 y §5 del spec base): la base y el IVA de cada hito salen de lo que
/// falta por asignar y la suma siempre cierra con el documento. Los montos esperados son los del prototipo y los de la tarjeta,
/// escritos a mano.</summary>
public sealed class ProjectMilestoneAllocationTests
{
    private readonly ProjectPricingFixtures _fixtures = new();
    private readonly IReadOnlySet<Guid> _noOptional = new HashSet<Guid>();

    private ProjectMilestoneAmounts Allocate(
        ProjectPricing pricing, IReadOnlySet<Guid>? accepted = null, bool itemizesVat = true, ProjectPlan? plan = null) =>
        ProjectMilestoneAllocation.Allocate(plan ?? _fixtures.Plan(), pricing, accepted ?? _noOptional, itemizesVat);

    // Dos ítems al 19 % y uno exento en una fase opcional: por tasa 38,01; por ítem daría 38,02 (tarjeta 670).
    private (ProjectPlan Plan, Guid Phase) OptionalPhasePlan()
    {
        var phase = Guid.CreateVersion7();
        ProjectPlanItem Item(Guid? type, decimal value) => new(Guid.CreateVersion7(), "Ítem", null, [], type, value);
        var scope = ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    phase, "Fase opcional", true,
                    [Item(_fixtures.ImplantationType, 100.03m), Item(_fixtures.ImplantationType, 100.03m), Item(null, 50m)], 250.06m)
            ],
            [],
            string.Empty,
            string.Empty);
        return (_fixtures.Plan(scope), phase);
    }

    [Fact]
    public void AnOptionalPhaseAloneRoundsItsVatOncePerRate()
    {
        var (plan, phase) = OptionalPhasePlan();

        var amount = ProjectMilestoneAllocation.OptionalPhase(plan, _fixtures.Pricing(), phase, itemizesVat: true);

        Assert.Equal(new ProjectMilestoneAmount(phase, 250.06m, 200.06m, 50m, 38.01m, [new ProjectRateBase(19, 200.06m)]), amount);
    }

    [Fact]
    public void AnOptionalPhaseWithoutItemizedVatIsExempt()
    {
        var (plan, phase) = OptionalPhasePlan();

        var amount = ProjectMilestoneAllocation.OptionalPhase(plan, _fixtures.Pricing(), phase, itemizesVat: false);

        Assert.Equal(new ProjectMilestoneAmount(phase, 250.06m, 0m, 250.06m, 0m, []), amount);
    }

    // Tarjeta 731: fase A con 1.000.000 al 19 %; sueltos 600.000 al 5 % y 200.000 al 8 %. El hito de A por 1.400.000 toma la fase y
    // 400.000 del resto (100.000 al 8 % y 300.000 al 5 %); IVA 190.000 + 8.000 + 15.000 = 213.000.
    [Fact]
    public void AMilestoneOverItsPhaseKeepsTheBaseOfEveryRate()
    {
        var phase = Guid.CreateVersion7();
        var five = new ProjectServiceTypeSnapshot(
            Guid.CreateVersion7(), "Cinco", Guid.CreateVersion7(), Guid.CreateVersion7(), 5, ProductKind.Service, SalesUnit.Service);
        var eight = new ProjectServiceTypeSnapshot(
            Guid.CreateVersion7(), "Ocho", Guid.CreateVersion7(), Guid.CreateVersion7(), 8, ProductKind.Service, SalesUnit.Service);
        ProjectPlanItem Item(Guid type, decimal value) => new(Guid.CreateVersion7(), "Ítem", null, [], type, value);
        var plan = _fixtures.Plan(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(phase, "Fase A", false, [Item(_fixtures.ImplantationType, 1_000_000m)], 1_000_000m)],
                [Item(five.Id, 600_000m), Item(eight.Id, 200_000m)],
                string.Empty,
                string.Empty));
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("Entrega A", 1_400_000m, ProjectMilestoneTrigger.PhaseDelivery, phase),
            ProjectPricingFixtures.Amount("Resto", 400_000m, ProjectMilestoneTrigger.Closing)
        ]) with
        {
            ServiceTypes = [_fixtures.Implantation, five, eight]
        };

        var amounts = ProjectMilestoneAllocation.Allocate(plan, pricing, _noOptional, itemizesVat: true);

        var first = amounts.Milestones[0];
        Assert.Equal(
            [new ProjectRateBase(19, 1_000_000m), new ProjectRateBase(8, 100_000m), new ProjectRateBase(5, 300_000m)], first.TaxedBases);
        Assert.Equal((1_400_000m, 213_000m), (first.TaxableBase, first.TaxAmount));
        var second = amounts.Milestones[1];
        Assert.Equal([new ProjectRateBase(8, 100_000m), new ProjectRateBase(5, 300_000m)], second.TaxedBases);
        Assert.Equal(23_000m, second.TaxAmount);
    }

    [Fact]
    public void ExemptBasesAreNotInTheBreakdown()
    {
        var phase = Guid.CreateVersion7();
        ProjectPlanItem Item(Guid type, decimal value) => new(Guid.CreateVersion7(), "Ítem", null, [], type, value);
        var plan = _fixtures.Plan(
            ProjectPlanScope.Create(
                [
                    new ProjectPlanPhase(
                        phase, "Fase", false,
                        [Item(_fixtures.ImplantationType, 6_000_000m), Item(_fixtures.DevelopmentType, 2_000_000m)], 8_000_000m)
                ],
                [],
                string.Empty,
                string.Empty));
        var pricing = _fixtures.Pricing(
            [ProjectPricingFixtures.Amount("Todo", 8_000_000m)],
            new ProjectSupport(30, 2_000_000m, _fixtures.ImplantationType));

        var amounts = Allocate(pricing, plan: plan);

        Assert.Equal([new ProjectRateBase(19, 6_000_000m)], Assert.Single(amounts.Milestones).TaxedBases);
        Assert.Null(amounts.Support!.TaxedBases);
    }

    [Fact]
    public void FortyThirtyThirty()
    {
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Percent("Al aprobar", 40m),
            ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Build),
            ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
        ]);

        var amounts = Allocate(pricing);

        Assert.Equal(3, amounts.Milestones.Count);
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], amounts.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([532_000m, 399_000m, 399_000m], amounts.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([2_800_000m, 2_100_000m, 2_100_000m], amounts.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([24_400_000m, 18_300_000m, 18_300_000m], amounts.Milestones.Select(milestone => milestone.ExemptBase));
        Assert.Equal(pricing.Milestones.Select(milestone => (Guid?)milestone.Id), amounts.Milestones.Select(milestone => milestone.Id));
        Assert.Null(amounts.Support);
    }

    [Fact]
    public void AFixedPhaseAndTheRestByPercentNeverExceedTheDocumentVat()
    {
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("Entrega de descubrimiento", 12_000_000m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Discovery),
            ProjectPricingFixtures.Percent("Al cierre", 82.35m, ProjectMilestoneTrigger.Closing)
        ]);

        var amounts = Allocate(pricing);

        Assert.Equal([12_000_000m, 56_000_000m], amounts.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([760_000m, 570_000m], amounts.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal([4_000_000m, 3_000_000m], amounts.Milestones.Select(milestone => milestone.TaxableBase));
        Assert.Equal([8_000_000m, 53_000_000m], amounts.Milestones.Select(milestone => milestone.ExemptBase));
    }

    [Fact]
    public void AnAmountBeyondItsPhaseSpillsIntoTheRest()
    {
        // La fase 1 vale 12.000.000: los 2.000.000 de más salen de la mezcla de lo que queda (3.000.000 gravados de 56.000.000,
        // porque los 4.000.000 gravados de la fase ya se tomaron): 107.142,86 gravados, con 20.357,14 de IVA.
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("Entrega de descubrimiento", 14_000_000m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Discovery),
            ProjectPricingFixtures.Percent("Al cierre", 79.41m, ProjectMilestoneTrigger.Closing)
        ]);

        var amounts = Allocate(pricing);

        Assert.Equal(14_000_000m + 54_000_000m, amounts.Milestones.Sum(milestone => milestone.Base));
        Assert.Equal(1_330_000m, amounts.Milestones.Sum(milestone => milestone.TaxAmount));
        Assert.Equal(780_357.14m, amounts.Milestones[0].TaxAmount);
    }

    // Sólo un hito de entrega se ata a una fase: un phaseId suelto en otro disparador no cambia el reparto del IVA.
    [Fact]
    public void APhaseIdOnAnotherTriggerIsIgnored()
    {
        var withStray = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("Anticipo", 12_000_000m, ProjectMilestoneTrigger.Closing, _fixtures.Discovery),
            ProjectPricingFixtures.Percent("Resto", 82.35m, ProjectMilestoneTrigger.Closing),
        ]);
        var without = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("Anticipo", 12_000_000m, ProjectMilestoneTrigger.Closing),
            ProjectPricingFixtures.Percent("Resto", 82.35m, ProjectMilestoneTrigger.Closing),
        ]);

        var amounts = Allocate(withStray);

        Assert.Equal(
            Allocate(without).Milestones.Select(m => (m.Base, m.TaxableBase, m.TaxAmount)),
            amounts.Milestones.Select(m => (m.Base, m.TaxableBase, m.TaxAmount)));
        Assert.NotEqual(760_000m, amounts.Milestones[0].TaxAmount);
    }

    [Fact]
    public void ThePartsAlwaysAddUpToTheDocument()
    {
        var random = new Random(4930);
        for (var round = 0; round < 500; round++)
        {
            var (plan, pricing) = RandomPlan(random);
            var total = plan.Scope.Phases.Where(phase => !phase.Optional).SelectMany(phase => phase.Items).Sum(item => item.Value ?? 0m);
            var supportBase = pricing.Support.Price ?? 0m;
            Assert.Empty(ProjectMilestoneAllocation.Validate(plan, pricing));

            var amounts = ProjectMilestoneAllocation.Allocate(plan, pricing, _noOptional, itemizesVat: true);

            Assert.Equal(total, amounts.Milestones.Sum(milestone => milestone.Base));
            Assert.All(amounts.Milestones, milestone =>
            {
                Assert.True(milestone.Base >= 0m);
                Assert.True(milestone.TaxAmount >= 0m);
                Assert.Equal(milestone.Base, milestone.TaxableBase + milestone.ExemptBase);
            });
            Assert.Equal(supportBase, amounts.Support?.Base ?? 0m);
            // El IVA del documento, sacado aparte: línea por tasa, con el precio con IVA y su IVA contenido.
            var documentTax = ExpectedDocumentTax(plan, pricing);
            Assert.Equal(documentTax, amounts.Milestones.Sum(milestone => milestone.TaxAmount) + (amounts.Support?.TaxAmount ?? 0m));
        }
    }

    // Resuelto a mano: 0,12 gravados al 19 % dan 0,02 de IVA en el documento (0,12 × 1,19 = 0,1428 → 0,14, y 0,14 × 19/119 = 0,02),
    // y cada hito de 0,03 pesa 0,0057 de IVA: las cuotas son de 0,5 centavos y, en empate, los dos centavos van a los dos últimos.
    // El último ya no resta lo que los demás redondearon: no queda en −0,01.
    [Fact]
    public void TheVatOfTheLastMilestoneIsNeverNegative()
    {
        var phase = Guid.CreateVersion7();
        var item = new ProjectPlanItem(Guid.CreateVersion7(), "Ítem", null, [], _fixtures.ImplantationType, 0.12m);
        var plan = _fixtures.Plan(
            ProjectPlanScope.Create([new ProjectPlanPhase(phase, "Fase", false, [item], 0.12m)], [], string.Empty, string.Empty));
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("A", 0.03m),
            ProjectPricingFixtures.Amount("B", 0.03m, ProjectMilestoneTrigger.Closing),
            ProjectPricingFixtures.Amount("C", 0.03m, ProjectMilestoneTrigger.Closing),
            ProjectPricingFixtures.Amount("D", 0.03m, ProjectMilestoneTrigger.Closing)
        ]);
        Assert.Empty(ProjectMilestoneAllocation.Validate(plan, pricing));

        var amounts = ProjectMilestoneAllocation.Allocate(plan, pricing, _noOptional, itemizesVat: true);

        Assert.Equal([0.03m, 0.03m, 0.03m, 0.03m], amounts.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([0m, 0m, 0.01m, 0.01m], amounts.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(0.02m, amounts.Milestones.Sum(milestone => milestone.TaxAmount));
    }

    // Propiedad, con semilla fija: sea cual sea el plan (valores desde un centavo hasta millones, tasas de 0, 5 y 19 %, de 1 a 8 hitos
    // de monto, atados o no a una fase, el último a veces por porcentaje, con soporte o sin él), el IVA de ningún hito ni del soporte
    // es negativo y lo que suman es exactamente el IVA del documento, sacado aparte por tasa.
    [Fact]
    public void EveryMilestoneVatIsNonNegativeAndAddsUpToTheDocument()
    {
        var random = new Random(5140);
        for (var round = 0; round < 1_500; round++)
        {
            var (plan, pricing) = RandomAmountsPlan(random);
            Assert.Empty(ProjectMilestoneAllocation.Validate(plan, pricing));

            var amounts = ProjectMilestoneAllocation.Allocate(plan, pricing, _noOptional, itemizesVat: true);

            var everyPart = amounts.Milestones.Concat(amounts.Support is null ? [] : [amounts.Support]).ToList();
            Assert.All(everyPart, part =>
            {
                Assert.True(part.TaxAmount >= 0m, $"Round {round}: a part has VAT {part.TaxAmount}.");
                Assert.True(part.Base >= 0m, $"Round {round}: a part has base {part.Base}.");
                Assert.Equal(part.Base, part.TaxableBase + part.ExemptBase);
            });
            Assert.Equal(ExpectedDocumentTax(plan, pricing), everyPart.Sum(part => part.TaxAmount));
        }
    }

    [Fact]
    public void PercentsThatDoNotAddUpMarkMilestones()
    {
        var short39 = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Percent("A", 40m),
            ProjectPricingFixtures.Percent("B", 30m, ProjectMilestoneTrigger.Closing),
            ProjectPricingFixtures.Percent("C", 29m, ProjectMilestoneTrigger.Closing)
        ]);
        var almost = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Percent("A", 40m),
            ProjectPricingFixtures.Percent("B", 30m, ProjectMilestoneTrigger.Closing),
            ProjectPricingFixtures.Percent("C", 29.995m, ProjectMilestoneTrigger.Closing)
        ]);

        var problems = ProjectMilestoneAllocation.Validate(_fixtures.Plan(), short39);

        Assert.Contains(problems, problem => problem.Field == "Milestones");
        Assert.Empty(ProjectMilestoneAllocation.Validate(_fixtures.Plan(), almost));
        // El último absorbe la diferencia: el 29,995 % son 20.396.600 y la base del último queda en lo que falta para 68.000.000.
        var amounts = Allocate(almost);
        Assert.Equal(68_000_000m, amounts.Milestones.Sum(milestone => milestone.Base));
        Assert.Equal(20_400_000m, amounts.Milestones[2].Base);
    }

    [Fact]
    public void AmountsThatDoNotAddUpMarkMilestones()
    {
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Amount("A", 30_000_000m),
            ProjectPricingFixtures.Amount("B", 37_999_999m, ProjectMilestoneTrigger.Closing)
        ]);

        Assert.Contains(ProjectMilestoneAllocation.Validate(_fixtures.Plan(), pricing), problem => problem.Field == "Milestones");
        Assert.Empty(ProjectMilestoneAllocation.Validate(
            _fixtures.Plan(),
            _fixtures.Pricing(
            [
                ProjectPricingFixtures.Amount("A", 30_000_000m),
                ProjectPricingFixtures.Amount("B", 38_000_000m, ProjectMilestoneTrigger.Closing)
            ])));
    }

    [Fact]
    public void AMilestoneOfAMissingOrOptionalPhaseMarksIt()
    {
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Percent("A", 50m),
            ProjectPricingFixtures.Percent("Opcional", 25m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Mobile),
            ProjectPricingFixtures.Percent("Inexistente", 25m, ProjectMilestoneTrigger.PhaseDelivery, Guid.CreateVersion7())
        ]);

        var problems = ProjectMilestoneAllocation.Validate(_fixtures.Plan(), pricing);

        Assert.Equal(["Milestones[1].PhaseId", "Milestones[2].PhaseId"], problems.Select(problem => problem.Field));
    }

    [Fact]
    public void ExecutedOnlyAdmitsAnAdvance()
    {
        var oneAdvance = _fixtures.Pricing(
            [ProjectPricingFixtures.Percent("Anticipo", 20m)], billing: ProjectBillingMode.Executed);
        var two = _fixtures.Pricing(
            [ProjectPricingFixtures.Percent("Anticipo", 20m), ProjectPricingFixtures.Percent("Otro", 10m)],
            billing: ProjectBillingMode.Executed);
        var closing = _fixtures.Pricing(
            [ProjectPricingFixtures.Percent("Cierre", 20m, ProjectMilestoneTrigger.Closing)], billing: ProjectBillingMode.Executed);

        Assert.Empty(ProjectMilestoneAllocation.Validate(_fixtures.Plan(), oneAdvance));
        Assert.Contains(ProjectMilestoneAllocation.Validate(_fixtures.Plan(), two), problem => problem.Field == "Milestones");
        Assert.Contains(ProjectMilestoneAllocation.Validate(_fixtures.Plan(), closing), problem => problem.Field == "Milestones");
        // Un anticipo no es «lo que falta»: toma su parte y nada más (20 % de 68.000.000, con su mezcla de IVA).
        var amounts = Allocate(oneAdvance);
        Assert.Equal(13_600_000m, amounts.Milestones.Single().Base);
        Assert.Equal(1_400_000m, amounts.Milestones.Single().TaxableBase);
        Assert.Equal(266_000m, amounts.Milestones.Single().TaxAmount);
    }

    [Fact]
    public void SupportWithPriceGetsItsOwnClosingAmount()
    {
        var milestones = new[]
        {
            ProjectPricingFixtures.Percent("Al aprobar", 40m),
            ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Build),
            ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
        };
        var withSupport = _fixtures.Pricing(milestones, new ProjectSupport(30, 2_000_000m, _fixtures.ImplantationType));

        var amounts = Allocate(withSupport);

        Assert.NotNull(amounts.Support);
        Assert.Null(amounts.Support.Id);
        Assert.Equal(2_000_000m, amounts.Support.Base);
        Assert.Equal(2_000_000m, amounts.Support.TaxableBase);
        Assert.Equal(0m, amounts.Support.ExemptBase);
        Assert.Equal(380_000m, amounts.Support.TaxAmount);
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], amounts.Milestones.Select(milestone => milestone.Base));
        Assert.Equal([532_000m, 399_000m, 399_000m], amounts.Milestones.Select(milestone => milestone.TaxAmount));
    }

    [Fact]
    public void AnAcceptedOptionalPhaseAddsItsOwnMilestoneAndMovesNoOther()
    {
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Percent("Al aprobar", 40m),
            ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Build),
            ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
        ]);

        var without = Allocate(pricing);
        var with = Allocate(pricing, new HashSet<Guid> { _fixtures.Mobile });

        Assert.Equal(4, with.Milestones.Count);
        Assert.Equal(
            without.Milestones.Select(milestone => (milestone.Base, milestone.TaxAmount)),
            with.Milestones.Take(3).Select(milestone => (milestone.Base, milestone.TaxAmount)));
        var optional = with.Milestones[3];
        Assert.Equal(_fixtures.Mobile, optional.Id);
        Assert.Equal(9_500_000m, optional.Base);
        Assert.Equal(0m, optional.TaxAmount);
        Assert.Equal(0m, optional.TaxableBase);
        Assert.Equal(9_500_000m, optional.ExemptBase);
    }

    // La opcional «App móvil» (9.500.000) facturada al 19 %: aceptarla suma 1.805.000 de IVA al documento (16.500.000 × 19 % menos
    // los 7.000.000 gravados de antes), y todo ese IVA es de su hito: los otros tres siguen en 532.000, 399.000 y 399.000.
    [Fact]
    public void AnAcceptedTaxableOptionalPhaseMovesNoOtherMilestone()
    {
        var taxedMobile = _fixtures.Plan(ProjectPlanScope.Create(
            [.. _fixtures.PricedScope().Phases.Select(phase => phase.Id != _fixtures.Mobile
                ? phase
                : phase with { Items = [.. phase.Items.Select(item => item with { ServiceTypeId = _fixtures.ImplantationType })] })],
            [],
            string.Empty,
            string.Empty));
        var pricing = _fixtures.Pricing(
        [
            ProjectPricingFixtures.Percent("Al aprobar", 40m),
            ProjectPricingFixtures.Percent("Al entregar construcción", 30m, ProjectMilestoneTrigger.PhaseDelivery, _fixtures.Build),
            ProjectPricingFixtures.Percent("Al cierre", 30m, ProjectMilestoneTrigger.Closing)
        ]);

        var without = ProjectMilestoneAllocation.Allocate(taxedMobile, pricing, _noOptional, itemizesVat: true);
        var with = ProjectMilestoneAllocation.Allocate(
            taxedMobile, pricing, new HashSet<Guid> { _fixtures.Mobile }, itemizesVat: true);

        Assert.Equal([532_000m, 399_000m, 399_000m], without.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(
            [(27_200_000m, 532_000m), (20_400_000m, 399_000m), (20_400_000m, 399_000m)],
            with.Milestones.Take(3).Select(milestone => (milestone.Base, milestone.TaxAmount)));
        var optional = with.Milestones[3];
        Assert.Equal(_fixtures.Mobile, optional.Id);
        Assert.Equal(9_500_000m, optional.Base);
        Assert.Equal(9_500_000m, optional.TaxableBase);
        Assert.Equal(0m, optional.ExemptBase);
        Assert.Equal(1_805_000m, optional.TaxAmount);
    }

    [Fact]
    public void WithoutItemizedVatEverythingIsExempt()
    {
        var pricing = _fixtures.Pricing(
            [ProjectPricingFixtures.Percent("Anticipo", 50m), ProjectPricingFixtures.Percent("Cierre", 50m, ProjectMilestoneTrigger.Closing)],
            new ProjectSupport(10, 1_000_000m, _fixtures.ImplantationType));

        var amounts = Allocate(pricing, itemizesVat: false);

        Assert.Equal([34_000_000m, 34_000_000m], amounts.Milestones.Select(milestone => milestone.Base));
        Assert.All(amounts.Milestones, milestone =>
        {
            Assert.Equal(0m, milestone.TaxAmount);
            Assert.Equal(0m, milestone.TaxableBase);
        });
        Assert.Equal(0m, amounts.Support!.TaxAmount);
        Assert.Equal(1_000_000m, amounts.Support.ExemptBase);
    }

    // El IVA del documento, aparte: por cada tasa la base de sus ítems y del soporte se vuelve precio con IVA y se le saca el IVA
    // contenido, como lo haría la línea de la cotización.
    private static decimal ExpectedDocumentTax(ProjectPlan plan, ProjectPricing pricing)
    {
        var byRate = new Dictionary<int, decimal>();
        void Add(Guid? typeId, decimal value)
        {
            var rate = pricing.ServiceTypes.Single(type => type.Id == (typeId ?? pricing.DefaultServiceTypeId)).TaxPercentage;
            byRate[rate] = byRate.GetValueOrDefault(rate) + value;
        }

        foreach (var phase in plan.Scope.Phases.Where(phase => !phase.Optional))
        {
            foreach (var item in phase.Items)
            {
                Add(item.ServiceTypeId, item.Value ?? 0m);
            }
        }

        if (pricing.Support.Price is { } support)
        {
            Add(pricing.Support.ServiceTypeId, support);
        }

        return byRate.Sum(pair =>
        {
            var withVat = Math.Round(pair.Value * (100 + pair.Key) / 100m, 2, MidpointRounding.AwayFromZero);
            return Math.Round(withVat * pair.Key / (100m + pair.Key), 2, MidpointRounding.AwayFromZero);
        });
    }

    // Planes al azar para la propiedad del IVA: valores que van de un centavo a millones, y un plan de pagos de montos que suman el
    // total exacto en centavos (cada hito toma al menos uno), atados a una fase o al cierre, con el último a veces por porcentaje.
    private static (ProjectPlan Plan, ProjectPricing Pricing) RandomAmountsPlan(Random random)
    {
        var fixtures = new ProjectPricingFixtures();
        var five = Guid.CreateVersion7();
        var types = new List<ProjectServiceTypeSnapshot>
        {
            fixtures.Development,
            fixtures.Implantation,
            fixtures.Development with { Id = five, VariantId = Guid.CreateVersion7(), ProductId = Guid.CreateVersion7(), TaxPercentage = 5 }
        };
        decimal ValueOf() => random.Next(2) == 0 ? random.Next(1, 500) / 100m : random.Next(100_000, 900_000_000) / 100m;

        var phases = new List<ProjectPlanPhase>();
        var phaseCount = random.Next(1, 5);
        for (var phaseIndex = 0; phaseIndex < phaseCount; phaseIndex++)
        {
            var items = Enumerable.Range(0, random.Next(1, 4))
                .Select(_ => new ProjectPlanItem(Guid.CreateVersion7(), "Ítem", null, [], types[random.Next(types.Count)].Id, ValueOf()))
                .ToList();
            phases.Add(new ProjectPlanPhase(Guid.CreateVersion7(), "Fase", false, items, items.Sum(item => item.Value)));
        }

        var plan = fixtures.Plan(ProjectPlanScope.Create(phases, [], string.Empty, string.Empty));
        var total = phases.Sum(phase => phase.Price ?? 0m);
        var cents = (long)(total * 100m);
        var count = (int)Math.Min(random.Next(1, 9), cents);
        var cuts = new SortedSet<long>();
        while (cuts.Count < count - 1)
        {
            cuts.Add(random.NextInt64(1, cents));
        }

        long[] edges = [0, .. cuts, cents];
        var milestones = new List<ProjectMilestone>();
        for (var index = 0; index < count; index++)
        {
            var amount = (edges[index + 1] - edges[index]) / 100m;
            if (index == count - 1 && random.Next(2) == 0)
            {
                milestones.Add(new ProjectMilestone(
                    Guid.CreateVersion7(), "Resto", ProjectMilestoneTrigger.Closing, null, null,
                    ProjectMilestoneUnit.Percent, Math.Round(amount * 100m / total, 2)));
            }
            else if (random.Next(2) == 0)
            {
                milestones.Add(new ProjectMilestone(
                    Guid.CreateVersion7(), "Entrega", ProjectMilestoneTrigger.PhaseDelivery, phases[random.Next(phases.Count)].Id, null,
                    ProjectMilestoneUnit.Amount, amount));
            }
            else
            {
                milestones.Add(new ProjectMilestone(
                    Guid.CreateVersion7(), "Hito", ProjectMilestoneTrigger.Closing, null, null, ProjectMilestoneUnit.Amount, amount));
            }
        }

        var support = random.Next(2) == 0
            ? new ProjectSupport(30, random.Next(1, 90_000_000) / 100m, types[random.Next(types.Count)].Id)
            : new ProjectSupport(0, null, null);
        return (plan, fixtures.Pricing(milestones, support) with { ServiceTypes = types });
    }

    // Planes al azar con semilla fija: fases con ítems de valores en centavos, tipos al 0, 5 y 19 %, y un plan de pagos que
    // cuadra (porcentajes con dos decimales, y a veces un monto atado a una fase), con o sin soporte.
    private static (ProjectPlan Plan, ProjectPricing Pricing) RandomPlan(Random random)
    {
        var fixtures = new ProjectPricingFixtures();
        var five = Guid.CreateVersion7();
        var types = new List<ProjectServiceTypeSnapshot>
        {
            fixtures.Development,
            fixtures.Implantation,
            fixtures.Development with { Id = five, VariantId = Guid.CreateVersion7(), ProductId = Guid.CreateVersion7(), TaxPercentage = 5 }
        };
        var phases = new List<ProjectPlanPhase>();
        for (var phaseIndex = 0; phaseIndex < random.Next(1, 5); phaseIndex++)
        {
            var items = Enumerable.Range(0, random.Next(1, 4))
                .Select(_ => new ProjectPlanItem(
                    Guid.CreateVersion7(), "Ítem", null, [],
                    types[random.Next(types.Count)].Id,
                    random.Next(100_000, 9_000_000) / 100m))
                .ToList();
            phases.Add(new ProjectPlanPhase(Guid.CreateVersion7(), "Fase", false, items, items.Sum(item => item.Value)));
        }

        var plan = fixtures.Plan(ProjectPlanScope.Create(phases, [], string.Empty, string.Empty));
        var total = phases.Sum(phase => phase.Price ?? 0m);
        var milestones = new List<ProjectMilestone>();
        var percentOfTotal = 100m;
        if (random.Next(2) == 0)
        {
            var phase = phases[random.Next(phases.Count)];
            var amount = Math.Round(phase.Price!.Value * random.Next(10, 100) / 100m, 2);
            milestones.Add(new ProjectMilestone(
                Guid.CreateVersion7(), "Entrega", ProjectMilestoneTrigger.PhaseDelivery, phase.Id, null, ProjectMilestoneUnit.Amount, amount));
            percentOfTotal = Math.Round((total - amount) * 100m / total, 2);
        }

        var parts = random.Next(1, 5);
        var left = percentOfTotal;
        for (var part = 0; part < parts; part++)
        {
            var percent = part == parts - 1 ? left : Math.Round(left * random.Next(10, 60) / 100m, 2);
            left -= percent;
            milestones.Add(new ProjectMilestone(
                Guid.CreateVersion7(), "Hito", ProjectMilestoneTrigger.Closing, null, null, ProjectMilestoneUnit.Percent, percent));
        }

        var support = random.Next(2) == 0
            ? new ProjectSupport(30, random.Next(100_000, 900_000) / 100m, types[random.Next(types.Count)].Id)
            : new ProjectSupport(0, null, null);
        var pricing = fixtures.Pricing(milestones, support) with { ServiceTypes = types };
        return (plan, pricing);
    }
}
