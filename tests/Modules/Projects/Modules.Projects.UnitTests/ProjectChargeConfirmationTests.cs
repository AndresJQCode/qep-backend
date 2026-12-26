using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Editar y confirmar el borrador de cobro por horas en el agregado (spec 2026-12-23, tarjeta 651). Las cifras están hechas a mano:
/// tarifa 95.000 por hora e IVA 19 %; 90 minutos son 142.500,00 y 20 minutos 31.666,67.</summary>
public sealed class ProjectChargeConfirmationTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid Nobody = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid Discovery = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Consulting = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly DateOnly PeriodFrom = new(2026, 12, 16);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly ProjectChargeIssuer Issuer = new(Company, "QCode S.A.S.", true);

    private static ProjectCharge Draft() =>
        ProjectCharge.StartDraft(
            Tenant, ProjectId, 7, "Horas", "COP", PeriodFrom, new DateOnly(2026, 12, 22), null, Now);

    private static ClaimedHour Hour(int minutes, Guid? member = null) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 3, "Talleres", Discovery, member ?? Walter, PeriodFrom, minutes, Consulting);

    private static ProjectChargeDraft Compute(ProjectCharge charge, decimal billed, params ClaimedHour[] hours) =>
        Compute(charge, billed, advanceAvailable: 0m, hours);

    private static ProjectChargeDraft Compute(
        ProjectCharge charge, decimal billed, decimal advanceAvailable, params ClaimedHour[] hours) =>
        ChargeDraftCalculator.Compute(
            hours,
            charge.ExcludedEntryIds.ToHashSet(),
            new ProjectMemberRates(
                new ProjectRateCard(
                    [ProjectRole.Create(Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 95_000m)), "COP", false, 1, Now)],
                    new Dictionary<Guid, decimal>(),
                    "COP",
                    "COP"),
                new Dictionary<Guid, Guid> { [Walter] = Developer }),
            new Dictionary<Guid, ChargeServiceType> { [Consulting] = new ChargeServiceType(Consulting, "Consultoría", 19) },
            true,
            PeriodFrom,
            [new ChargePhaseInput(Discovery, "Descubrimiento", 1_000_000m, billed)],
            advanceAvailable);

    [Fact]
    public void ConfirmingFreezesAmountsCompanyAndPhasesAndReturnsOnlyTheIncludedLines()
    {
        var charge = Draft();
        var kept = Hour(90);
        var excluded = Hour(20);
        charge.ExcludeEntries([excluded.EntryId], Now.AddMinutes(1));
        var version = charge.Version;

        var lines = charge.Confirm(Compute(charge, 0m, kept, excluded), Issuer, advanceChargeId: null, Now.AddHours(1));

        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Equal(version + 1, charge.Version);
        Assert.Equal(Now.AddHours(1), charge.UpdatedAt);
        Assert.Empty(charge.ExcludedEntryIds);
        Assert.Equal((142_500m, 142_500m, 0m, 27_075m), (charge.Base, charge.TaxableBase, charge.ExemptBase, charge.TaxAmount));
        Assert.Equal((Company, "QCode S.A.S.", true), (charge.BillingCompanyId!.Value, charge.BillingCompanyName, charge.BillingChargesVat!.Value));
        var phase = Assert.Single(charge.Phases!);
        Assert.Equal((Discovery, "Descubrimiento", 142_500m), (phase.EpicId!.Value, phase.Name, phase.ThisCharge));
        var line = Assert.Single(lines);
        Assert.Equal(
            (charge.Id, Tenant, kept.EntryId, kept.StoryId, 3, "Talleres", Discovery),
            (line.ChargeId, line.TenantId, line.TimeEntryId, line.StoryId, line.StoryNumber, line.StoryTitle, line.EpicId!.Value));
        Assert.Equal(
            (Walter, Developer, "Desarrollo", PeriodFrom, 90, 95_000m, ProjectRateSource.Settings),
            (line.MemberId, line.RoleId, line.RoleName, line.Date, line.Minutes, line.HourlyRate, line.RateSource));
        Assert.Equal(
            (Consulting, "Consultoría", 19, 142_500m, false),
            (line.ServiceTypeId, line.ServiceTypeName, line.TaxPercentage, line.Value, line.Late));
        Assert.Equal((142_500m, true), (line.ToDraftLine().Value, line.ToDraftLine().Included));
    }

    [Fact]
    public void ADraftWithoutIncludedLinesIsNotConfirmed()
    {
        var everythingExcluded = Draft();
        var hour = Hour(90);
        everythingExcluded.ExcludeEntries([hour.EntryId], Now);
        var onlyUnpriceable = Draft();

        foreach (var (charge, draft) in new[]
        {
            (everythingExcluded, Compute(everythingExcluded, 0m, hour)),
            (onlyUnpriceable, Compute(onlyUnpriceable, 0m, Hour(60, Nobody))),
        })
        {
            var version = charge.Version;

            var error = Assert.Throws<ProjectsDomainException>(() => charge.Confirm(draft, Issuer, advanceChargeId: null, Now.AddHours(1)));

            Assert.Equal("projects.charge.empty", error.Code);
            Assert.Equal((ProjectChargeStatus.Draft, version, 0m), (charge.Status, charge.Version, charge.Base));
            Assert.Null(charge.BillingCompanyId);
            Assert.Null(charge.Phases);
        }

        Assert.Equal([hour.EntryId], everythingExcluded.ExcludedEntryIds);
    }

    [Theory]
    [InlineData(ProjectChargeStatus.Confirmed)]
    [InlineData(ProjectChargeStatus.Invoiced)]
    [InlineData(ProjectChargeStatus.Paid)]
    [InlineData(ProjectChargeStatus.Voided)]
    public void OnlyADraftIsEditedConfirmedOrDeleted(ProjectChargeStatus status)
    {
        var charge = InStatus(status);
        var draft = Compute(Draft(), 0m, Hour(90));
        var version = charge.Version;

        Assert.False(charge.CanEditLines);
        Assert.False(charge.CanConfirm);
        Assert.False(charge.CanDelete);
        Assert.Equal("projects.charge.not_draft", Assert.Throws<ProjectsDomainException>(charge.EnsureDraft).Code);
        Assert.Equal(
            "projects.charge.not_draft",
            Assert.Throws<ProjectsDomainException>(() => charge.ExcludeEntries([Guid.CreateVersion7()], Now.AddHours(1))).Code);
        Assert.Equal(
            "projects.charge.not_draft",
            Assert.Throws<ProjectsDomainException>(() => charge.Confirm(draft, Issuer, advanceChargeId: null, Now.AddHours(1))).Code);
        Assert.Equal((status, version), (charge.Status, charge.Version));
    }

    [Fact]
    public void ADraftCanBeEditedConfirmedAndDeleted()
    {
        var charge = Draft();

        Assert.True(charge.CanEditLines);
        Assert.True(charge.CanConfirm);
        Assert.True(charge.CanDelete);
        charge.EnsureDraft();
    }

    [Fact]
    public void APhaseOverItsEstimateIsConfirmedAndKeepsTheWarning()
    {
        var charge = Draft();

        charge.Confirm(Compute(charge, 900_000m, Hour(90)), Issuer, advanceChargeId: null, Now.AddHours(1));

        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.True(Assert.Single(charge.Phases!).OverEstimate);
    }

    // Tarjeta 655: confirmar congela lo que se descontó y de qué anticipo salió; anular lo conserva como historial.
    [Fact]
    public void ConfirmingFreezesTheAdvance()
    {
        var advance = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
        var charge = Draft();

        charge.Confirm(Compute(charge, 0m, 100_000m, Hour(90)), Issuer, advance, Now.AddHours(1));

        Assert.Equal((100_000m, 42_500m, 8_075m), (charge.AdvanceApplied, charge.Base, charge.TaxAmount));
        Assert.Equal(advance, charge.AdvanceChargeId);
        charge.Void("Se marcó por error", InvoiceGates.Of(), Now.AddHours(2));
        Assert.Equal((100_000m, advance), (charge.AdvanceApplied, charge.AdvanceChargeId!.Value));

        var untouched = Draft();
        untouched.Confirm(Compute(untouched, 0m, 0m, Hour(90)), Issuer, advance, Now.AddHours(1));
        Assert.Equal((0m, (Guid?)null), (untouched.AdvanceApplied, untouched.AdvanceChargeId));

        var unnamed = Draft();
        Assert.Throws<ArgumentException>(
            () => unnamed.Confirm(Compute(unnamed, 0m, 100_000m, Hour(90)), Issuer, advanceChargeId: null, Now.AddHours(1)));
        Assert.Equal((ProjectChargeStatus.Draft, 1L, 0m), (unnamed.Status, unnamed.Version, unnamed.Base));
    }

    [Fact]
    public void TheSameExclusionsInAnotherOrderDoNotRaiseTheVersion()
    {
        var charge = Draft();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        Assert.True(charge.ExcludeEntries([first, second], Now.AddHours(1)));
        Assert.False(charge.ExcludeEntries([second, first, second], Now.AddHours(2)));

        Assert.Equal(2, charge.Version);
        Assert.Equal(Now.AddHours(1), charge.UpdatedAt);
        Assert.Equal(2, charge.ExcludedEntryIds.Count);
        Assert.True(charge.ExcludeEntries([], Now.AddHours(3)));
        Assert.Empty(charge.ExcludedEntryIds);
    }

    private static ProjectCharge InStatus(ProjectChargeStatus status)
    {
        var amounts = new ProjectChargeAmounts(100m, 100m, 0m, 19m);
        if (status == ProjectChargeStatus.Voided)
        {
            return ProjectCharge.BornVoided(
                Tenant, ProjectId, 1, "Hito", "COP", amounts, Guid.CreateVersion7(), null, "No va", Now);
        }

        var charge = ProjectCharge.Mark(
            Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Hito", "COP", amounts, Guid.CreateVersion7(), null, Now);
        if (status is ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid)
        {
            charge.SetInvoice("FE-1", PeriodFrom, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        }

        if (status == ProjectChargeStatus.Paid)
        {
            charge.SetPayment(PeriodFrom, null, PeriodFrom, Now);
        }

        return charge;
    }
}
