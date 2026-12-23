using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El anticipo de un proyecto (spec 2026-12-22, tarjeta 638): cuándo está pendiente y cómo bloquea el agregado la entrada a «En
/// progreso». Los literales son los del contrato de la tarjeta.</summary>
public sealed class ProjectAdvanceTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(1);

    private static readonly Guid FirstMilestone = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid SecondMilestone = Guid.Parse("01900000-0000-7000-8000-000000000a02");

    private static Project Create() =>
        Project.CreateFromQuotation(
            TenantId,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [],
                [
                    new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Developer, 8m)]),
                    new QuotedItem(Guid.CreateVersion7(), "Mapa de procesos", null, null, [new QuotedEstimate(Developer, 8m)]),
                ],
                string.Empty,
                string.Empty),
            Walter,
            Now);

    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");

    private static ProjectCharge AdvanceCharge() =>
        ProjectCharge.Mark(
            TenantId, Guid.CreateVersion7(), 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(4_000_000m, 4_000_000m, 0m, 760_000m), AdvanceMilestone, Walter, Now);

    private static ProjectCharge PaidAdvance()
    {
        var charge = AdvanceCharge();
        charge.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Now);
        charge.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Later);
        return charge;
    }

    // Un cobro por horas confirmado que descontó «applied» del anticipo «advanceChargeId».
    private static ProjectCharge Discounting(decimal applied, Guid advanceChargeId)
    {
        var charge = ProjectCharge.StartDraft(
            TenantId, Guid.CreateVersion7(), 2, "Horas", "COP", new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 22), null, Now);
        var line = new ChargeDraftLine(
            new ClaimedHour(
                Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Talleres", null, Walter, new DateOnly(2026, 12, 18), 90, Guid.CreateVersion7()),
            Developer, "Desarrollo", 95_000m, ProjectRateSource.Quoted,
            new ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19), 19, 2_000_000m, Late: false, Included: true);
        charge.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(1_000_000m, 1_000_000m, 0m, 190_000m), applied),
            new ProjectChargeIssuer(Guid.CreateVersion7(), "QCode S.A.S.", true),
            advanceChargeId,
            Now);
        return charge;
    }

    private static ProjectAdvanceFunds? Funds(Guid? except = null, params ProjectCharge[] charges) =>
        ProjectAdvance.FundsOf(ProjectBillingMode.Executed, [AdvanceMilestone], charges, except);

    [Fact]
    public void OnlyAPaidAdvanceIsReceived()
    {
        var charge = AdvanceCharge();

        var confirmed = Funds(null, charge)!;
        Assert.Equal((null, 0m, null), (confirmed.ChargeId, confirmed.Received, confirmed.ReceivedOn));
        charge.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Now);
        var invoiced = Funds(null, charge)!;
        Assert.Equal((null, 0m, null), (invoiced.ChargeId, invoiced.Received, invoiced.ReceivedOn));
        charge.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Later);
        var paid = Funds(null, charge)!;

        Assert.Equal((charge.Id, 3L), (paid.ChargeId!.Value, paid.ChargeVersion));
        Assert.Equal((4_000_000m, new DateOnly(2026, 12, 21)), (paid.Received, paid.ReceivedOn!.Value));
    }

    [Fact]
    public void OnlyLiveChargesUseTheAdvance()
    {
        var advance = PaidAdvance();
        var confirmed = Discounting(1_000_000m, advance.Id);
        var invoiced = Discounting(500_000m, advance.Id);
        invoiced.SetInvoice("FV-1025", new DateOnly(2026, 12, 21), Later);
        var paid = Discounting(250_000m, advance.Id);
        paid.SetInvoice("FV-1026", new DateOnly(2026, 12, 21), Later);
        paid.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Later);
        var voided = Discounting(700_000m, advance.Id);
        voided.Void("Se marcó por error", Later);

        var all = Funds(null, advance, confirmed, invoiced, paid, voided)!;
        var without = Funds(confirmed.Id, advance, confirmed, invoiced, paid, voided)!;

        Assert.Equal((4_000_000m, 1_750_000m, 2_250_000m), (all.Received, all.Applied, all.Available));
        Assert.Equal(750_000m, without.Applied);
    }

    [Fact]
    public void AFixedProjectOrOneWithoutAnAdvanceHasNoFunds()
    {
        var advance = PaidAdvance();

        Assert.Null(ProjectAdvance.FundsOf(ProjectBillingMode.Fixed, [AdvanceMilestone], [advance], null));
        Assert.Null(ProjectAdvance.FundsOf(ProjectBillingMode.Executed, [], [advance], null));
    }

    [Fact]
    public void AnAdvanceIsInUseWhileALiveChargeDiscountsIt()
    {
        var advance = PaidAdvance();
        var charge = Discounting(1_000_000m, advance.Id);

        Assert.True(ProjectAdvance.IsInUse(advance.Id, [advance, charge]));
        charge.Void("Se marcó por error", Later);
        Assert.False(ProjectAdvance.IsInUse(advance.Id, [advance, charge]));
    }

    [Fact]
    public void TheAdvanceIsPendingOnlyWhileRequiredUnpaidAndNotWaived()
    {
        var none = new HashSet<Guid>();

        Assert.True(ProjectAdvance.IsPending(true, false, [FirstMilestone], none));
        Assert.False(ProjectAdvance.IsPending(false, false, [FirstMilestone], none));
        Assert.False(ProjectAdvance.IsPending(true, true, [FirstMilestone], none));
        Assert.False(ProjectAdvance.IsPending(true, false, [FirstMilestone], new HashSet<Guid> { FirstMilestone }));
        Assert.False(ProjectAdvance.IsPending(true, false, [], none));
        Assert.True(ProjectAdvance.IsPending(
            true, false, [FirstMilestone, SecondMilestone], new HashSet<Guid> { FirstMilestone }));
        Assert.False(ProjectAdvance.IsPending(
            true, false, [FirstMilestone, SecondMilestone], new HashSet<Guid> { FirstMilestone, SecondMilestone }));
    }

    [Theory]
    [InlineData(StoryColumn.ToDo)]
    [InlineData(StoryColumn.InReview)]
    [InlineData(StoryColumn.Done)]
    public void AStoryDoesNotEnterInProgressWhileTheAdvanceIsPending(StoryColumn from)
    {
        var project = Create();
        var storyId = project.Stories[0].Id;
        project.MoveStory(storyId, from, false, Walter, Now);
        project.PullActivity();
        var version = project.Version;

        var exception = Assert.Throws<ProjectsDomainException>(
            () => project.MoveStory(storyId, StoryColumn.InProgress, true, Walter, Later));

        Assert.Equal("projects.project.advance_unpaid", exception.Code);
        Assert.Contains("Column", exception.FieldErrors.Keys);
        Assert.Equal(from, project.Stories[0].Column);
        Assert.Equal(version, project.Version);
        Assert.Empty(project.PullActivity());
    }

    [Fact]
    public void TheOtherColumnsStayFreeWhileTheAdvanceIsPending()
    {
        var project = Create();
        var storyId = project.Stories[0].Id;

        Assert.True(project.MoveStory(storyId, StoryColumn.InReview, true, Walter, Later));
        Assert.True(project.MoveStory(storyId, StoryColumn.Done, true, Walter, Later));
        project.MoveStory(storyId, StoryColumn.InProgress, false, Walter, Later);
        Assert.False(project.MoveStory(storyId, StoryColumn.InProgress, true, Walter, Later));
        Assert.True(project.MoveStory(storyId, StoryColumn.ToDo, true, Walter, Later));
        Assert.Equal(StoryColumn.ToDo, project.Stories[0].Column);
    }

    [Fact]
    public void TheWaiverKeepsItsTrimmedReason()
    {
        var projectId = Guid.CreateVersion7();

        var waiver = ProjectAdvanceWaiver.Create(TenantId, projectId, "  El cliente paga contra la primera entrega  ", Later);

        Assert.Equal(TenantId, waiver.TenantId);
        Assert.Equal(projectId, waiver.ProjectId);
        Assert.Equal("El cliente paga contra la primera entrega", waiver.Reason);
        Assert.Equal(Later, waiver.WaivedAt);
        Assert.Equal(500, ProjectAdvanceWaiver.ReasonMaxLength);
        Assert.Equal(500, ProjectAdvanceWaiver.Create(TenantId, projectId, new string('a', 500), Later).Reason.Length);
        Assert.Throws<ArgumentException>(() => ProjectAdvanceWaiver.Create(TenantId, projectId, "   ", Later));
        Assert.ThrowsAny<ArgumentException>(() => ProjectAdvanceWaiver.Create(TenantId, projectId, new string('a', 501), Later));
    }

    [Fact]
    public void APausedProjectAnswersPausedBeforeTheAdvance()
    {
        var project = Create();
        project.Pause(Walter, Later);

        var exception = Assert.Throws<ProjectsDomainException>(
            () => project.MoveStory(project.Stories[0].Id, StoryColumn.InProgress, true, Walter, Later));

        Assert.Equal("projects.project.paused", exception.Code);
    }
}
