using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Las reglas de la rentabilidad (spec 2026-12-23, tarjeta 673). Los esperados son literales resueltos a mano: el costo de cada registro es
/// minutos × costo / 60 redondeado a dos decimales.</summary>
public sealed class ProjectProfitabilityCalculatorTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly Guid Unpaid = Guid.Parse("01900000-0000-7000-8000-000000000a03");
    private static readonly Guid Ana = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Beto = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Carla = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Dora = Guid.Parse("01900000-0000-7000-8000-0000000000b4");
    private static readonly Guid Discovery = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    private static readonly Guid Build = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly January = new(2026, 1, 1);
    private static readonly DateOnly Day = new(2026, 1, 10);

    private static readonly IReadOnlyDictionary<Guid, decimal?> Quoted =
        new Dictionary<Guid, decimal?> { [Discovery] = 500_000m, [Build] = 900_000m, [Guid.Empty] = 70_000m };

    private readonly List<ProjectRoleCost> _costs =
    [
        ProjectRoleCost.Create(Tenant, Developer, "COP", January, 65_000m, Now),
        ProjectRoleCost.Create(Tenant, Designer, "COP", January, 40_000m, Now),
    ];

    private readonly Dictionary<Guid, Guid> _team = new() { [Ana] = Developer, [Beto] = Designer, [Dora] = Unpaid };

    private static QuotedItem Item(string text, decimal hours) =>
        new(Guid.CreateVersion7(), text, null, Guid.CreateVersion7(), [new QuotedEstimate(Developer, hours)]);

    // «Descubrimiento» (2 ítems de 2 h y 1,5 h), «Construcción» (1 de 8 h) y un ítem suelto de 1 h.
    private static Project Quotation(bool looseItem = true) =>
        Project.CreateFromQuotation(
            Tenant, "Portal de pacientes", Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [
                    new QuotedPhase(Discovery, "Descubrimiento", false, true, [Item("Talleres", 2m), Item("Mapa", 1.5m)]),
                    new QuotedPhase(Build, "Construcción", false, true, [Item("Módulos", 8m)]),
                ],
                looseItem ? [Item("Capacitación", 1m)] : [],
                string.Empty, string.Empty),
            null, Now);

    private static Project Blank() =>
        Project.CreateBlank(Tenant, "Interno", Responsible, Guid.CreateVersion7(), "Verde Esencial S.A.S.", Now);

    private static Guid EpicOf(Project project, Guid phaseId) => project.Epics.Single(epic => epic.SourcePhaseId == phaseId).Id;

    private static List<Guid> StoriesOf(Project project, Guid? phaseId) =>
        project.Stories
            .Where(story => !story.OutOfScope && story.EpicId == (phaseId is { } id ? EpicOf(project, id) : null))
            .OrderBy(story => story.Number)
            .Select(story => story.Id)
            .ToList();

    private static void Move(Project project, Guid storyId, StoryColumn column) =>
        project.MoveStory(storyId, column, advancePending: false, Responsible, Now);

    private static CostedHour Hour(Guid story, Guid member, int minutes, DateOnly? date = null, bool billable = true) =>
        new(story, member, date ?? Day, minutes, billable);

    private ProjectMemberRates Rates(decimal? designerRate = 90_000m)
    {
        var designerRates = designerRate is { } rate ? RoleRates.Of(("COP", rate)) : RoleRates.Of(("USD", 30m));
        var roles = ProjectRoleCatalog.Replace(
            Tenant,
            [],
            [
                new ProjectRoleInput(Developer, "Desarrollo", RoleRates.Of(("COP", 100_000m)), false),
                new ProjectRoleInput(Designer, "Diseño", designerRates, false),
                new ProjectRoleInput(Unpaid, "Soporte", RoleRates.Of(("COP", 80_000m)), false),
            ],
            "COP",
            Now);
        return new ProjectMemberRates(
            new ProjectRateCard([.. roles], new Dictionary<Guid, decimal>(), "COP", "COP"), _team);
    }

    private static ProjectCharge Charge(
        Project project, ProjectChargeStatus status, decimal amount, ProjectChargeKind kind = ProjectChargeKind.Milestone,
        string currency = "COP", long number = 1, decimal advanceApplied = 0m, string concept = "Cobro")
    {
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, number, kind, concept, currency, new ProjectChargeAmounts(amount, amount, 0m, amount * 19m / 100m),
            kind == ProjectChargeKind.Milestone ? Guid.CreateVersion7() : null, null, Now);
        typeof(ProjectCharge).GetProperty(nameof(ProjectCharge.Status))!.SetValue(charge, status);
        typeof(ProjectCharge).GetProperty(nameof(ProjectCharge.AdvanceApplied))!.SetValue(charge, advanceApplied);
        return charge;
    }

    private ProjectProfitability Compute(
        Project project,
        IReadOnlyList<CostedHour> hours,
        IReadOnlyDictionary<Guid, decimal?>? quoted = null,
        IReadOnlyCollection<ProjectCharge>? charges = null,
        decimal? agreed = null,
        ProjectMemberRates? rates = null) =>
        ProjectProfitabilityCalculator.Compute(
            project, "COP", agreed, charges ?? [], hours, rates ?? Rates(), new ProjectRoleCosts(_costs), quoted);

    private static PhaseProfitability Phase(ProjectProfitability result, Project project, Guid? phaseId) =>
        result.Phases.Single(phase => phase.EpicId == (phaseId is { } id ? EpicOf(project, id) : null));

    [Fact]
    public void EachHourUsesTheCostOfItsDate()
    {
        _costs.Clear();
        _costs.Add(ProjectRoleCost.Create(Tenant, Developer, "COP", January, 60_000m, Now));
        _costs.Add(ProjectRoleCost.Create(Tenant, Developer, "COP", new DateOnly(2026, 3, 1), 70_000m, Now));
        var project = Quotation();
        var story = project.Stories[0].Id;

        var result = Compute(
            project, [Hour(story, Ana, 60, new DateOnly(2026, 2, 28)), Hour(story, Ana, 60, new DateOnly(2026, 3, 1))], Quoted);

        Assert.Equal(130_000m, result.Cost);
    }

    [Fact]
    public void TheCostIsRoundedPerEntry()
    {
        var project = Quotation();
        var story = project.Stories[0].Id;

        var result = Compute(project, [Hour(story, Ana, 7), Hour(story, Ana, 7), Hour(story, Ana, 7)], Quoted);

        Assert.Equal(22_749.99m, result.Cost);
        Assert.Equal(21, result.Minutes);
    }

    [Fact]
    public void ANonBillableHourCosts()
    {
        var project = Quotation();

        var result = Compute(project, [Hour(project.Stories[0].Id, Ana, 60, billable: false)], Quoted);

        Assert.Equal(65_000m, result.Cost);
    }

    [Fact]
    public void HoursWithoutACostAreCountedApart()
    {
        _costs.Add(ProjectRoleCost.Create(Tenant, Unpaid, "USD", January, 20m, Now));
        var project = Quotation();
        var story = project.Stories[0].Id;

        var sinRol = Compute(project, [Hour(story, Carla, 10)], Quoted);
        var sinCosto = Compute(project, [Hour(story, Dora, 20)], Quoted);
        var antes = Compute(project, [Hour(story, Ana, 30, new DateOnly(2025, 12, 31))], Quoted);

        Assert.Equal((10, 0m), (sinRol.MinutesWithoutCost, sinRol.Cost));
        Assert.Equal((20, 0m), (sinCosto.MinutesWithoutCost, sinCosto.Cost));
        Assert.Equal((30, 0m), (antes.MinutesWithoutCost, antes.Cost));
        _costs.Add(ProjectRoleCost.Create(Tenant, Unpaid, "COP", January, 0m, Now));
        var gratis = Compute(project, [Hour(story, Dora, 20)], Quoted);
        Assert.Equal((0, 0m), (gratis.MinutesWithoutCost, gratis.Cost));
    }

    [Theory]
    [InlineData(ProjectChargeKind.Milestone)]
    [InlineData(ProjectChargeKind.Support)]
    [InlineData(ProjectChargeKind.Executed)]
    [InlineData(ProjectChargeKind.OutOfScope)]
    public void OnlyLiveChargesAreRevenue(ProjectChargeKind kind)
    {
        var project = Quotation();
        ProjectCharge[] charges =
        [
            Charge(project, ProjectChargeStatus.Draft, 1m, kind, number: 1),
            Charge(project, ProjectChargeStatus.Confirmed, 10m, kind, number: 2),
            Charge(project, ProjectChargeStatus.Invoiced, 100m, kind, number: 3),
            Charge(project, ProjectChargeStatus.Paid, 1_000m, kind, number: 4),
            Charge(project, ProjectChargeStatus.Voided, 10_000m, kind, number: 5),
        ];

        var result = Compute(project, [], Quoted, charges);

        Assert.Equal(1_110m, result.Revenue);
    }

    [Fact]
    public void ADiscountedAdvanceIsCountedOnce()
    {
        var project = Quotation();
        ProjectCharge[] charges =
        [
            Charge(project, ProjectChargeStatus.Paid, 2_000_000m, number: 1),
            Charge(project, ProjectChargeStatus.Confirmed, 3_000_000m, ProjectChargeKind.Executed, number: 2, advanceApplied: 2_000_000m),
        ];

        var result = Compute(project, [], Quoted, charges);

        Assert.Equal(5_000_000m, result.Revenue);
    }

    [Fact]
    public void WithoutRevenueThereIsNoPercent()
    {
        var project = Quotation();

        var result = Compute(project, [Hour(project.Stories[0].Id, Ana, 120)], Quoted);

        Assert.Equal((0m, -130_000m, (decimal?)null), (result.Revenue, result.Margin, result.MarginPercent));
    }

    [Fact]
    public void TheMarginPercentHasTwoDecimals()
    {
        _costs.Clear();
        _costs.Add(ProjectRoleCost.Create(Tenant, Developer, "COP", January, 26_294_000m, Now));
        var project = Quotation();

        var result = Compute(
            project, [Hour(project.Stories[0].Id, Ana, 60)], Quoted, [Charge(project, ProjectChargeStatus.Paid, 47_600_000m)]);

        Assert.Equal((21_306_000m, (decimal?)44.76m), (result.Margin, result.MarginPercent));
    }

    [Fact]
    public void AChargeInAnotherCurrencyGoesApart()
    {
        var project = Quotation();

        var result = Compute(
            project, [], Quoted,
            [Charge(project, ProjectChargeStatus.Paid, 100m), Charge(project, ProjectChargeStatus.Invoiced, 40m, currency: "USD", number: 2)],
            agreed: 1_000m);

        Assert.Equal((100m, (decimal?)1_000m, "COP"), (result.Revenue, result.Agreed, result.Currency));
        Assert.Equal([new CurrencyRevenue("USD", 40m)], result.OtherCurrencyRevenue);
    }

    [Fact]
    public void TheRevenueSaysWhichChargesItComesFrom()
    {
        var project = Quotation();
        var advance = Charge(project, ProjectChargeStatus.Paid, 4_000_000m, number: 1, concept: "Anticipo");
        var hours = Charge(
            project, ProjectChargeStatus.Confirmed, 0m, ProjectChargeKind.Executed, number: 2, concept: "Horas trabajadas");
        var extra = Charge(
            project, ProjectChargeStatus.Invoiced, 100_000m, ProjectChargeKind.OutOfScope, number: 3,
            concept: "Fuera del alcance cotizado");
        var voided = Charge(project, ProjectChargeStatus.Voided, 70_000m, number: 4);
        var dollars = Charge(project, ProjectChargeStatus.Paid, 40m, currency: "USD", number: 5);

        var result = Compute(project, [], Quoted, [dollars, voided, extra, hours, advance]);

        Assert.Equal(
            [
                new RevenueCharge(advance.Id, 1, ProjectChargeKind.Milestone, "Anticipo", 4_000_000m),
                new RevenueCharge(hours.Id, 2, ProjectChargeKind.Executed, "Horas trabajadas", 0m),
                new RevenueCharge(extra.Id, 3, ProjectChargeKind.OutOfScope, "Fuera del alcance cotizado", 100_000m),
            ],
            result.RevenueCharges);
        Assert.Equal(4_100_000m, result.Revenue);
        Assert.Equal([new CurrencyRevenue("USD", 40m)], result.OtherCurrencyRevenue);
    }

    [Fact]
    public void WithoutChargesTheRevenueListIsEmpty() => Assert.Empty(Compute(Quotation(), [], Quoted).RevenueCharges);

    [Fact]
    public void APhasePercentIsItsMarginOverItsValue()
    {
        var project = Quotation();
        var story = StoriesOf(project, Build)[0];
        CostedHour[] hours = [Hour(story, Ana, 60)];

        var pending = Phase(Compute(project, hours, Quoted), project, Build);
        Move(project, story, StoryColumn.Done);
        var done = Phase(Compute(project, hours, Quoted), project, Build);

        Assert.Null(pending.MarginPercent);
        Assert.Equal(((decimal?)835_000m, (decimal?)92.78m), (done.Margin, done.MarginPercent));
    }

    [Theory]
    [InlineData(79_900, 0.13)]
    [InlineData(80_100, -0.13)]
    public void ThePhasePercentRoundsAwayFromZero(int hourlyCost, double expected)
    {
        _costs.Clear();
        _costs.Add(ProjectRoleCost.Create(Tenant, Developer, "COP", January, hourlyCost, Now));
        var project = Quotation();
        var story = StoriesOf(project, Build)[0];
        Move(project, story, StoryColumn.Done);
        var quoted = new Dictionary<Guid, decimal?> { [Build] = 80_000m };

        var build = Phase(Compute(project, [Hour(story, Ana, 60)], quoted), project, Build);

        Assert.Equal((decimal?)(decimal)expected, build.MarginPercent);
    }

    [Fact]
    public void APhaseWorthNothingHasNoPercent()
    {
        var project = Quotation();
        var story = StoriesOf(project, Build)[0];
        Move(project, story, StoryColumn.Done);

        var build = Phase(Compute(project, [Hour(story, Ana, 60, billable: false)]), project, Build);

        Assert.Equal(((decimal?)0m, (decimal?)-65_000m, (decimal?)null), (build.Value, build.Margin, build.MarginPercent));
    }

    [Fact]
    public void APhaseSaysHowManyMinutesItWentOver()
    {
        var project = Quotation();
        var story = StoriesOf(project, Discovery)[0];

        var over = Phase(Compute(project, [Hour(story, Ana, 215)], Quoted), project, Discovery);
        var exact = Phase(Compute(project, [Hour(story, Ana, 210)], Quoted), project, Discovery);
        var untouched = Phase(Compute(project, [], Quoted), project, Discovery);

        Assert.Equal((ProjectPhaseStatus.InProgress, (int?)5), (over.Status, over.MinutesOverEstimate));
        Assert.Equal((int?)0, exact.MinutesOverEstimate);
        Assert.Equal((int?)0, untouched.MinutesOverEstimate);
    }

    [Fact]
    public void OutOfScopeHoursDoNotGoOverTheEstimate()
    {
        var project = Quotation();
        var story = StoriesOf(project, Build)[0];
        var extra = project.AddStory("Extra", EpicOf(project, Build), Guid.CreateVersion7(), Responsible, Now);

        var build = Phase(Compute(project, [Hour(story, Ana, 480), Hour(extra.Id, Ana, 60)], Quoted), project, Build);

        Assert.Equal((480, (int?)480, (int?)0), (build.Minutes, build.EstimatedMinutes, build.MinutesOverEstimate));
    }

    [Fact]
    public void APhaseWithoutAnEstimateHasNothingToGoOver()
    {
        var blank = Blank();
        var note = blank.AddStory("Soporte", null, Guid.CreateVersion7(), Responsible, Now);

        var loose = Assert.Single(Compute(blank, [Hour(note.Id, Ana, 30)]).Phases);

        Assert.Null(loose.MinutesOverEstimate);
    }

    [Theory]
    [InlineData(new ProjectChargeStatus[0], null)]
    [InlineData(new[] { ProjectChargeStatus.Voided, ProjectChargeStatus.Voided }, null)]
    [InlineData(new[] { ProjectChargeStatus.Draft }, ProjectChargeStatus.Draft)]
    [InlineData(new[] { ProjectChargeStatus.Confirmed }, ProjectChargeStatus.Confirmed)]
    [InlineData(new[] { ProjectChargeStatus.Invoiced }, ProjectChargeStatus.Invoiced)]
    [InlineData(new[] { ProjectChargeStatus.Paid }, ProjectChargeStatus.Paid)]
    [InlineData(new[] { ProjectChargeStatus.Paid, ProjectChargeStatus.Draft }, ProjectChargeStatus.Draft)]
    [InlineData(new[] { ProjectChargeStatus.Confirmed, ProjectChargeStatus.Voided }, ProjectChargeStatus.Confirmed)]
    public void TheOutOfScopeRowCarriesTheStateOfItsCharge(ProjectChargeStatus[] statuses, ProjectChargeStatus? expected)
    {
        var project = Quotation();
        // En el orden de la tabla: cada cobro fuera del alcance tiene un número mayor que el anterior.
        List<ProjectCharge> charges = statuses
            .Select((status, index) => Charge(project, status, 100m, ProjectChargeKind.OutOfScope, number: index + 1))
            .ToList();
        charges.Add(Charge(project, ProjectChargeStatus.Paid, 100m, number: 99));

        var inOrder = Compute(project, [], Quoted, charges);
        charges.Reverse();
        var reversed = Compute(project, [], Quoted, charges);

        Assert.Equal(expected, inOrder.OutOfScope.ChargeStatus);
        Assert.Equal(expected, reversed.OutOfScope.ChargeStatus);
    }

    [Fact]
    public void APhaseHasNoMarginUntilEveryStoryIsDone()
    {
        var project = Quotation();
        var stories = StoriesOf(project, Discovery);
        CostedHour[] hours = [Hour(stories[0], Ana, 60)];
        Move(project, stories[0], StoryColumn.Done);
        Move(project, stories[1], StoryColumn.InReview);

        var pending = Phase(Compute(project, hours, Quoted), project, Discovery);
        Move(project, stories[1], StoryColumn.Done);
        var done = Phase(Compute(project, hours, Quoted), project, Discovery);

        Assert.Equal((ProjectPhaseStatus.InProgress, (decimal?)null), (pending.Status, pending.Margin));
        Assert.Equal((ProjectPhaseStatus.Done, (decimal?)435_000m), (done.Status, done.Margin));
    }

    private static void Deliver(Project project, Guid phaseId) =>
        project.DeliverEpic(
            EpicOf(project, phaseId), new DateOnly(2026, 12, 22), "Marta Ruiz", null, null, new DateOnly(2026, 12, 23), Now);

    [Fact]
    public void ADeliveredPhaseKeepsItsMargin()
    {
        var project = Quotation();
        var stories = StoriesOf(project, Discovery);
        CostedHour[] hours = [Hour(stories[0], Ana, 60)];
        Move(project, stories[0], StoryColumn.Done);
        Move(project, stories[1], StoryColumn.Done);
        Deliver(project, Discovery);

        var delivered = Phase(Compute(project, hours, Quoted), project, Discovery);
        Move(project, stories[1], StoryColumn.InProgress);
        var reopened = Phase(Compute(project, hours, Quoted), project, Discovery);

        Assert.Equal((ProjectPhaseStatus.Delivered, (decimal?)435_000m), (delivered.Status, delivered.Margin));
        Assert.Equal((ProjectPhaseStatus.Delivered, (decimal?)435_000m), (reopened.Status, reopened.Margin));
    }

    [Fact]
    public void ADeliveredPhaseWithUncostedMinutesHasNoMargin()
    {
        var project = Quotation();
        var stories = StoriesOf(project, Discovery);
        Move(project, stories[0], StoryColumn.Done);
        Move(project, stories[1], StoryColumn.Done);
        Deliver(project, Discovery);

        var phase = Phase(Compute(project, [Hour(stories[0], Dora, 60)], Quoted), project, Discovery);

        Assert.Equal((ProjectPhaseStatus.Delivered, 60, (decimal?)null), (phase.Status, phase.MinutesWithoutCost, phase.Margin));
    }

    [Fact]
    public void ThePhaseStatusFollowsItsStoriesAndItsTime()
    {
        var project = Quotation();
        var empty = project.AddEpic("Sin historias", Now);

        var untouched = Compute(project, [], Quoted);
        var timed = Compute(project, [Hour(StoriesOf(project, Build)[0], Ana, 5)], Quoted);

        Assert.Equal(ProjectPhaseStatus.NotStarted, untouched.Phases.Single(phase => phase.EpicId == empty.Id).Status);
        Assert.Equal(ProjectPhaseStatus.NotStarted, Phase(untouched, project, Build).Status);
        Assert.Equal(ProjectPhaseStatus.InProgress, Phase(timed, project, Build).Status);
    }

    [Fact]
    public void AnOutOfScopeStoryInTheEpicDoesNotHoldThePhase()
    {
        var project = Quotation();
        var story = StoriesOf(project, Build)[0];
        var extra = project.AddStory("Extra", EpicOf(project, Build), Guid.CreateVersion7(), Responsible, Now);
        Move(project, story, StoryColumn.Done);

        var result = Compute(project, [Hour(story, Ana, 60), Hour(extra.Id, Ana, 30)], Quoted);

        var build = Phase(result, project, Build);
        Assert.Equal((ProjectPhaseStatus.Done, 60, 65_000m, (decimal?)835_000m), (build.Status, build.Minutes, build.Cost, build.Margin));
        Assert.Equal((30, (decimal?)50_000m, 32_500m, 0), (
            result.OutOfScope.Minutes, result.OutOfScope.Value, result.OutOfScope.Cost, result.OutOfScope.MinutesWithoutCost));
    }

    [Fact]
    public void AQuotedPhaseIsWorthItsQuotedPrice()
    {
        var project = Quotation();
        var created = project.AddEpic("Nueva", Now);

        var result = Compute(project, [], Quoted);

        var discovery = Phase(result, project, Discovery);
        Assert.Equal(((decimal?)500_000m, (int?)210), (discovery.Value, discovery.EstimatedMinutes));
        var added = result.Phases.Single(phase => phase.EpicId == created.Id);
        Assert.Equal(((decimal?)null, (int?)null), (added.Value, added.EstimatedMinutes));
    }

    [Fact]
    public void AnExecutedPhaseIsWorthItsBillableHours()
    {
        var project = Quotation();
        var story = StoriesOf(project, Discovery)[0];

        var priced = Compute(project, [Hour(story, Ana, 60), Hour(story, Ana, 60, billable: false)]);
        var unpriced = Compute(project, [Hour(story, Ana, 60), Hour(story, Carla, 5)]);

        Assert.Equal((decimal?)100_000m, Phase(priced, project, Discovery).Value);
        Assert.Null(Phase(unpriced, project, Discovery).Value);
        Assert.Null(priced.Agreed);

        var blank = Blank();
        var note = blank.AddStory("Soporte", null, Guid.CreateVersion7(), Responsible, Now);
        var loose = Assert.Single(Compute(blank, [Hour(note.Id, Ana, 30)]).Phases);
        Assert.Equal((null, (decimal?)50_000m, (int?)null), (loose.EpicId, loose.Value, loose.EstimatedMinutes));
    }

    [Fact]
    public void APhaseWithHoursWithoutCostHasNoMargin()
    {
        var project = Quotation();
        var story = StoriesOf(project, Build)[0];
        Move(project, story, StoryColumn.Done);

        var build = Phase(Compute(project, [Hour(story, Carla, 10)], Quoted), project, Build);

        Assert.Equal((ProjectPhaseStatus.Done, 10, (decimal?)null), (build.Status, build.MinutesWithoutCost, build.Margin));
    }

    [Fact]
    public void TheLooseRowOnlyAppearsWithSomethingInIt()
    {
        var bare = Quotation(looseItem: false);
        var looseStories = Quotation(looseItem: false);
        looseStories.AddStory("Suelta fuera", null, Guid.CreateVersion7(), Responsible, Now);

        Assert.DoesNotContain(Compute(bare, [], Quoted).Phases, phase => phase.EpicId is null);
        Assert.DoesNotContain(Compute(looseStories, [], Quoted).Phases, phase => phase.EpicId is null);
        var withItem = Compute(Quotation(), [], Quoted).Phases[^1];
        Assert.Equal((null, null, (decimal?)70_000m, (int?)60), (withItem.EpicId, withItem.Name, withItem.Value, withItem.EstimatedMinutes));
    }

    [Fact]
    public void AMemberWithoutARoleIsListedWithoutMargin()
    {
        var project = Quotation();

        var member = Assert.Single(Compute(project, [Hour(project.Stories[0].Id, Carla, 15)], Quoted).Members);

        Assert.Equal(
            (Carla, (string?)null, 15, (decimal?)null, 0m, (decimal?)null, 15),
            (member.MemberId, member.RoleName, member.Minutes, member.ValueAtRate, member.Cost, member.Margin, member.MinutesWithoutCost));
    }

    [Fact]
    public void TheValueAtRateCoversEveryHour()
    {
        var project = Quotation();
        var story = project.Stories[0].Id;

        var member = Assert.Single(Compute(project, [Hour(story, Ana, 60), Hour(story, Ana, 30, billable: false)], Quoted).Members);

        Assert.Equal(("Desarrollo", (decimal?)150_000m, 97_500m, (decimal?)52_500m), (member.RoleName, member.ValueAtRate, member.Cost, member.Margin));
    }

    // Una hora de cada persona, todas en la misma historia.
    private static CostedHour[] AnHourOfEach(Project project, params Guid[] members) =>
        members.Select(member => Hour(project.Stories[0].Id, member, 60)).ToArray();

    [Fact]
    public void TheMemberTotalsAddUpTheirRows()
    {
        var project = Quotation();

        var result = Compute(
            project, AnHourOfEach(project, Ana, Beto), Quoted, [Charge(project, ProjectChargeStatus.Paid, 1_000_000m)]);

        Assert.Equal(new MemberTotals(190_000m, 85_000m), result.MemberTotals);
        Assert.Equal(895_000m, result.Margin);
    }

    [Fact]
    public void AMemberWithoutARateLeavesTheTotalsEmpty()
    {
        var project = Quotation();

        var result = Compute(project, AnHourOfEach(project, Ana, Carla), Quoted);

        Assert.Equal(new MemberTotals(null, null), result.MemberTotals);
    }

    [Fact]
    public void AMemberWithoutACostOnlyLeavesTheMarginEmpty()
    {
        var project = Quotation();

        var result = Compute(project, AnHourOfEach(project, Ana, Dora), Quoted);

        Assert.Equal(new MemberTotals(180_000m, null), result.MemberTotals);
    }

    [Fact]
    public void WithoutHoursTheMemberTotalsAreZero() =>
        Assert.Equal(new MemberTotals(0m, 0m), Compute(Quotation(), [], Quoted).MemberTotals);

    [Fact]
    public void EveryTotalAddsUpByPhaseAndByMember()
    {
        var project = Quotation();
        var extra = project.AddStory("Extra", null, Guid.CreateVersion7(), Responsible, Now);
        CostedHour[] hours =
        [
            Hour(StoriesOf(project, Discovery)[0], Ana, 7),
            Hour(StoriesOf(project, Build)[0], Ana, 7),
            Hour(StoriesOf(project, null)[0], Beto, 50),
            Hour(extra.Id, Beto, 7),
            Hour(StoriesOf(project, Discovery)[1], Carla, 30),
        ];

        var result = Compute(project, hours, Quoted);

        Assert.Equal((101, 53_166.66m, 30), (result.Minutes, result.Cost, result.MinutesWithoutCost));
        Assert.Equal(
            (101, 53_166.66m, 30),
            (result.Phases.Sum(phase => phase.Minutes) + result.OutOfScope.Minutes,
                result.Phases.Sum(phase => phase.Cost) + result.OutOfScope.Cost,
                result.Phases.Sum(phase => phase.MinutesWithoutCost) + result.OutOfScope.MinutesWithoutCost));
        Assert.Equal(
            (101, 53_166.66m, 30),
            (result.Members.Sum(member => member.Minutes), result.Members.Sum(member => member.Cost),
                result.Members.Sum(member => member.MinutesWithoutCost)));
    }

    [Fact]
    public void AnHourOfAStoryThatIsGoneIsLeftOutOfEverySum()
    {
        var project = Quotation();

        var result = Compute(project, [Hour(Guid.CreateVersion7(), Ana, 60)], Quoted);

        Assert.Equal((0, 0m), (result.Minutes, result.Cost));
        Assert.Empty(result.Members);
    }
}
