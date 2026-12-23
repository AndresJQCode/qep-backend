using System.Reflection;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 647), tarea 1: el estado de cobro de un registro de tiempo, apartarlo como no facturable, que uno cobrado no se
/// toque y el valor de una hora. Nada acá escribe un cobro: el reclamo (<c>ChargeId</c>) lo pone la rebanada de cobrar, y estas pruebas lo ponen
/// por reflexión.</summary>
public sealed class TimeEntryBillingTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static Project Create() =>
        Project.CreateFromQuotation(
            TenantId,
            "Portal de pacientes",
            Responsible,
            new ProjectQuotationOrigin(Guid.CreateVersion7(), "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [new QuotedItem(Guid.CreateVersion7(), "Talleres con el cliente", null, null, [new QuotedEstimate(Developer, 8m)])])],
                [],
                string.Empty,
                string.Empty),
            Responsible,
            Now);

    private static TimeEntry NewEntry(Project project) =>
        project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(new DateOnly(2026, 12, 19), 90, "Taller"), Today, Now);

    // El reclamo lo escribirá la rebanada de cobrar; acá se pone por reflexión para no abrir una API que nada usa todavía.
    private static ProjectRole Role(Guid id, string name, decimal rate) => ProjectRole.Create(TenantId, id, name, RoleRates.Of(("COP", rate)), "COP", false, 1, Now);

    [Fact]
    public void AnEntryIsBornBillableAndWithoutACharge()
    {
        var entry = NewEntry(Create());

        Assert.True(entry.Billable);
        Assert.Null(entry.ChargeId);
    }

    [Theory]
    [InlineData(true, null, TimeEntryState.Unbilled)]
    [InlineData(true, ProjectChargeStatus.Voided, TimeEntryState.Unbilled)]
    [InlineData(true, ProjectChargeStatus.Draft, TimeEntryState.InDraft)]
    [InlineData(true, ProjectChargeStatus.Confirmed, TimeEntryState.Billed)]
    [InlineData(true, ProjectChargeStatus.Invoiced, TimeEntryState.Billed)]
    [InlineData(true, ProjectChargeStatus.Paid, TimeEntryState.Billed)]
    [InlineData(false, null, TimeEntryState.NonBillable)]
    [InlineData(false, ProjectChargeStatus.Paid, TimeEntryState.NonBillable)]
    public void TheStateIsDerivedFromBillableAndTheChargeStatus(bool billable, ProjectChargeStatus? status, TimeEntryState expected) =>
        Assert.Equal(expected, TimeEntryBilling.StateOf(billable, status));

    [Fact]
    public void EveryChargeStatusHasAStateAndNoneIsMissed()
    {
        // Si ProjectChargeStatus gana un valor, esta prueba obliga a decidir su estado en vez de caer en el de «sin cobrar».
        foreach (var status in Enum.GetValues<ProjectChargeStatus>())
        {
            var expected = status switch
            {
                ProjectChargeStatus.Draft => TimeEntryState.InDraft,
                ProjectChargeStatus.Confirmed or ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid => TimeEntryState.Billed,
                ProjectChargeStatus.Voided => TimeEntryState.Unbilled,
                _ => throw new InvalidOperationException($"Decide el estado de un registro con un cobro {status}."),
            };
            Assert.Equal(expected, TimeEntryBilling.StateOf(true, status));
        }
    }

    [Fact]
    public void MarkingNonBillableBumpsTheVersionOnceAndSecondTimeChangesNothing()
    {
        var project = Create();
        var entry = NewEntry(project);

        var changed = project.SetTimeEntryBillable(entry, false, null, Now.AddHours(1));
        var same = project.SetTimeEntryBillable(entry, false, null, Now.AddHours(2));

        Assert.True(changed);
        Assert.False(same);
        Assert.False(entry.Billable);
        Assert.Equal(2, entry.Version);
        Assert.Equal(Now.AddHours(1), entry.UpdatedAt);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public void MarkingBillableAgainRevertsAnEntryThatWasNotCharged()
    {
        var project = Create();
        var entry = NewEntry(project);
        project.SetTimeEntryBillable(entry, false, null, Now);

        var changed = project.SetTimeEntryBillable(entry, true, null, Now.AddHours(1));

        Assert.True(changed);
        Assert.True(entry.Billable);
        Assert.Equal(3, entry.Version);
    }

    [Fact]
    public void MarkingNonBillableAnEntryInADraftReleasesItsClaim()
    {
        var project = Create();
        var entry = NewEntry(project);
        TestEntries.ClaimedBy(entry, Guid.CreateVersion7());

        var changed = project.SetTimeEntryBillable(entry, false, ProjectChargeStatus.Draft, Now);

        Assert.True(changed);
        Assert.False(entry.Billable);
        Assert.Null(entry.ChargeId);
    }

    [Theory]
    [InlineData(ProjectChargeStatus.Confirmed)]
    [InlineData(ProjectChargeStatus.Invoiced)]
    [InlineData(ProjectChargeStatus.Paid)]
    public void ABilledEntryIsNeitherEditedNorRemovedNorMarkedNonBillable(ProjectChargeStatus status)
    {
        var project = Create();
        var entry = NewEntry(project);
        TestEntries.ClaimedBy(entry, Guid.CreateVersion7());

        var edit = Assert.Throws<ProjectsDomainException>(
            () => project.EditTimeEntry(entry, new TimeEntryValues(Today, 45, null), Today, Now, status));
        var remove = Assert.Throws<ProjectsDomainException>(() => project.RemoveTimeEntry(entry, status));
        var mark = Assert.Throws<ProjectsDomainException>(() => project.SetTimeEntryBillable(entry, false, status, Now));

        Assert.All([edit, remove, mark], error => Assert.Equal("projects.time_entry.billed", error.Code));
        Assert.Equal(90, entry.Minutes);
        Assert.True(entry.Billable);
        Assert.Equal(1, entry.Version);
        Assert.NotNull(entry.ChargeId);
    }

    [Fact]
    public void ABilledEntryIsRejectedEvenWhenTheNewValueIsTheSame()
    {
        var project = Create();
        var entry = NewEntry(project);
        TestEntries.ClaimedBy(entry, Guid.CreateVersion7());

        // Pedir lo mismo que ya tiene no abre la puerta: el 422 no depende de que haya algo que cambiar.
        var error = Assert.Throws<ProjectsDomainException>(() => project.SetTimeEntryBillable(entry, true, ProjectChargeStatus.Paid, Now));

        Assert.Equal("projects.time_entry.billed", error.Code);
    }

    [Theory]
    [InlineData(ProjectChargeStatus.Draft)]
    [InlineData(ProjectChargeStatus.Voided)]
    public void AnEntryInADraftOrOfAVoidedChargeCanStillBeEditedAndRemoved(ProjectChargeStatus status)
    {
        var project = Create();
        var entry = NewEntry(project);
        TestEntries.ClaimedBy(entry, Guid.CreateVersion7());

        var changed = project.EditTimeEntry(entry, new TimeEntryValues(Today, 45, "Taller"), Today, Now.AddHours(1), status);
        project.RemoveTimeEntry(entry, status);

        Assert.Equal([TimeEntryField.Date, TimeEntryField.Minutes], changed);
    }

    [Fact]
    public void TheBilledRuleComesAfterThePauseAndBeforeTheDate()
    {
        var project = Create();
        var entry = NewEntry(project);
        TestEntries.ClaimedBy(entry, Guid.CreateVersion7());
        var tomorrow = new TimeEntryValues(new DateOnly(2026, 12, 21), 30, null);

        // Con fecha futura, cobrado gana: el 422 de la fecha no tapa el de cobrado.
        var billedFirst = Assert.Throws<ProjectsDomainException>(
            () => project.EditTimeEntry(entry, tomorrow, Today, Now, ProjectChargeStatus.Invoiced));
        project.Pause(null, Now);
        var pausedFirst = Assert.Throws<ProjectsDomainException>(
            () => project.EditTimeEntry(entry, tomorrow, Today, Now, ProjectChargeStatus.Invoiced));
        var removePaused = Assert.Throws<ProjectsDomainException>(() => project.RemoveTimeEntry(entry, ProjectChargeStatus.Invoiced));

        Assert.Equal("projects.time_entry.billed", billedFirst.Code);
        Assert.Equal("projects.project.paused", pausedFirst.Code);
        Assert.Equal("projects.project.paused", removePaused.Code);
    }

    [Fact]
    public void MarkingBillableWorksOnAPausedProject()
    {
        var project = Create();
        var entry = NewEntry(project);
        project.Pause(null, Now);

        // Apartar horas es cobro, no trabajo del tablero: el proyecto pausado no lo frena.
        var changed = project.SetTimeEntryBillable(entry, false, null, Now.AddHours(1));

        Assert.True(changed);
        Assert.False(entry.Billable);
    }

    [Fact]
    public void AnEntryOfAnotherProjectCannotBeMarked()
    {
        var project = Create();
        var foreign = NewEntry(Create());

        Assert.Throws<InvalidOperationException>(() => project.SetTimeEntryBillable(foreign, false, null, Now));
    }

    [Theory]
    [InlineData(60, "100000", "100000.00")]
    [InlineData(50, "100000", "83333.33")]
    [InlineData(1, "60100", "1001.67")]
    [InlineData(45, "0.10", "0.08")]
    [InlineData(1440, "95000", "2280000.00")]
    public void HourValueRoundsEachEntryToTwoDecimalsAwayFromZero(int minutes, string rate, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            HourValue.Of(minutes, decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void ATotalOfRoundedValuesIsTheSumOfWhatTheListShows()
    {
        // Tres registros de 50 min a 100 000: cada uno vale 83 333,33 y el total es 249 999,99, no 250 000 (que saldría de sumar minutos).
        var values = Enumerable.Repeat(50, 3).Select(minutes => HourValue.Of(minutes, 100_000m)).ToList();

        Assert.Equal(249_999.99m, values.Sum());
    }

    [Fact]
    public void ARateIsTheRoleOfThePersonInThatProject()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m), Role(Designer, "Diseño", 80_000m)],
            new Dictionary<Guid, decimal> { [Developer] = 95_000m },
            "COP",
            "COP");
        var rates = new ProjectMemberRates(card, new Dictionary<Guid, Guid> { [Walter] = Developer, [Lina] = Designer });

        Assert.Equal(95_000m, rates.HourlyRateOf(Walter));
        Assert.Equal(80_000m, rates.HourlyRateOf(Lina));
        Assert.Equal(142_500m, rates.ValueOf(Walter, 90));
    }

    [Fact]
    public void WithoutARoleOrWithARoleTheSettingsDoNotKnowThereIsNoRate()
    {
        var card = new ProjectRateCard([Role(Developer, "Desarrollo", 120_000m)], new Dictionary<Guid, decimal>(), "COP", "COP");
        var rates = new ProjectMemberRates(card, new Dictionary<Guid, Guid> { [Lina] = Guid.CreateVersion7() });

        Assert.Null(rates.HourlyRateOf(Walter));
        Assert.Null(rates.HourlyRateOf(Lina));
        Assert.Null(rates.ValueOf(Walter, 60));
    }

    // A-1 y A-2: la regla de la moneda vive sólo en ProjectRateCard; la persona sólo hereda su resultado.
    [Fact]
    public void ThePersonGetsTheRateOfTheirRoleInTheProjectCurrencyOrNoneAtAll()
    {
        var withDollars = ProjectRole.Create(
            TenantId, Developer, "Desarrollo", RoleRates.Of(("COP", 120_000m), ("USD", 35m)), "COP", false, 1, Now);
        var pesosOnly = Role(Designer, "Diseño", 80_000m);
        var card = new ProjectRateCard([withDollars, pesosOnly], new Dictionary<Guid, decimal>(), "USD", "COP");
        var rates = new ProjectMemberRates(card, new Dictionary<Guid, Guid> { [Walter] = Developer, [Lina] = Designer });

        Assert.Equal(35m, rates.HourlyRateOf(Walter));
        Assert.Equal(52.5m, rates.ValueOf(Walter, 90));
        Assert.Null(rates.HourlyRateOf(Lina));
        Assert.Null(rates.ValueOf(Lina, 90));
    }

    [Fact]
    public void AQuotedRateStillValuesThePersonWhenTheRoleHasNoRateInTheProjectCurrency()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)], new Dictionary<Guid, decimal> { [Developer] = 25m }, "USD", "COP");
        var rates = new ProjectMemberRates(card, new Dictionary<Guid, Guid> { [Walter] = Developer });

        Assert.Equal(25m, rates.HourlyRateOf(Walter));
    }

    [Fact]
    public void HoldingAndReleasingAClaimedEntryRaiseItsVersion()
    {
        var project = Create();
        var entry = NewEntry(project);
        var chargeId = Guid.CreateVersion7();
        project.ClaimTimeEntry(entry, chargeId, null, Now.AddHours(1));

        project.HoldTimeEntry(entry, chargeId, Now.AddHours(2));

        Assert.Equal(chargeId, entry.ChargeId);
        Assert.Equal(3, entry.Version);
        Assert.Equal(Now.AddHours(2), entry.UpdatedAt);

        project.ReleaseTimeEntry(entry, chargeId, Now.AddHours(3));

        Assert.Null(entry.ChargeId);
        Assert.True(entry.Billable);
        Assert.Equal(4, entry.Version);
        Assert.Equal(Now.AddHours(3), entry.UpdatedAt);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public void AnEntryOfAnotherChargeIsNeitherHeldNorReleased()
    {
        var project = Create();
        var entry = NewEntry(project);
        var chargeId = Guid.CreateVersion7();
        project.ClaimTimeEntry(entry, chargeId, null, Now.AddHours(1));

        Assert.Throws<InvalidOperationException>(() => project.HoldTimeEntry(entry, Guid.CreateVersion7(), Now.AddHours(2)));
        Assert.Throws<InvalidOperationException>(() => project.ReleaseTimeEntry(entry, Guid.CreateVersion7(), Now.AddHours(2)));

        Assert.Equal(chargeId, entry.ChargeId);
        Assert.Equal(2, entry.Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ProjectChargeStatus.Voided)]
    public void ClaimingAnUnbilledEntryRaisesItsVersion(ProjectChargeStatus? previous)
    {
        var project = Create();
        var entry = NewEntry(project);
        if (previous is not null)
        {
            TestEntries.ClaimedBy(entry, Guid.CreateVersion7());
        }

        var chargeId = Guid.CreateVersion7();
        project.ClaimTimeEntry(entry, chargeId, previous, Now.AddHours(1));

        Assert.Equal(chargeId, entry.ChargeId);
        Assert.Equal(2, entry.Version);
        Assert.Equal(Now.AddHours(1), entry.UpdatedAt);
        Assert.Equal(1, project.Version);
    }

    [Theory]
    [InlineData(true, ProjectChargeStatus.Draft)]
    [InlineData(true, ProjectChargeStatus.Confirmed)]
    [InlineData(true, ProjectChargeStatus.Invoiced)]
    [InlineData(true, ProjectChargeStatus.Paid)]
    [InlineData(false, null)]
    public void AClaimedBilledOrNonBillableEntryCannotBeClaimed(bool billable, ProjectChargeStatus? current)
    {
        var project = Create();
        var entry = NewEntry(project);
        if (!billable)
        {
            project.SetTimeEntryBillable(entry, false, null, Now);
        }

        var version = entry.Version;

        Assert.Throws<InvalidOperationException>(() => project.ClaimTimeEntry(entry, Guid.CreateVersion7(), current, Now.AddHours(1)));

        Assert.Null(entry.ChargeId);
        Assert.Equal(version, entry.Version);
    }
}
