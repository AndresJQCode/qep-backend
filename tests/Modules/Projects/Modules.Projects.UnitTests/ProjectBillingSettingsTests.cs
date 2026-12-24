using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Los ajustes de cobro de un proyecto (spec 2026-12-22, tarjeta 645): hoy sólo el equipo, con una versión propia que no es la del
/// proyecto.</summary>
public sealed class ProjectBillingSettingsTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid MemberA = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid MemberB = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid MemberC = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly Guid RoleX = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid RoleY = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(1);

    private static ProjectBillingSettings Create() => ProjectBillingSettings.Create(TenantId, ProjectId, Now);

    private static Dictionary<Guid, Guid> RolesOf(ProjectBillingSettings settings) =>
        settings.Team.ToDictionary(member => member.MemberId, member => member.RoleId);

    [Fact]
    public void NewSettingsStartAtVersionZeroWithoutTeam()
    {
        var settings = Create();

        Assert.Equal(TenantId, settings.TenantId);
        Assert.Equal(ProjectId, settings.ProjectId);
        Assert.Equal(0, settings.Version);
        Assert.Empty(settings.Team);
        Assert.Equal(Now, settings.CreatedAt);
        Assert.Equal(Now, settings.UpdatedAt);
    }

    [Fact]
    public void TheFirstTeamRaisesTheVersionToOne()
    {
        var settings = Create();

        var changed = settings.ReplaceTeam([new ProjectTeamAssignment(MemberA, RoleX)], Later);

        Assert.True(changed);
        Assert.Equal(1, settings.Version);
        Assert.Equal(Later, settings.UpdatedAt);
        Assert.Equal(new Dictionary<Guid, Guid> { [MemberA] = RoleX }, RolesOf(settings));
        Assert.All(settings.Team, member =>
        {
            Assert.Equal(TenantId, member.TenantId);
            Assert.Equal(ProjectId, member.ProjectId);
        });
    }

    [Fact]
    public void ReplacingAddsChangesAndRemovesInOneVersion()
    {
        var settings = Create();
        settings.ReplaceTeam([new ProjectTeamAssignment(MemberA, RoleX), new ProjectTeamAssignment(MemberB, RoleX)], Now);
        var versionBefore = settings.Version;

        var changed = settings.ReplaceTeam(
            [new ProjectTeamAssignment(MemberA, RoleY), new ProjectTeamAssignment(MemberC, RoleX)],
            Later);

        Assert.True(changed);
        Assert.Equal(new Dictionary<Guid, Guid> { [MemberA] = RoleY, [MemberC] = RoleX }, RolesOf(settings));
        Assert.Equal(versionBefore + 1, settings.Version);
        Assert.Equal(Later, settings.UpdatedAt);
    }

    [Fact]
    public void TheSameTeamInAnotherOrderChangesNothing()
    {
        var settings = Create();
        settings.ReplaceTeam([new ProjectTeamAssignment(MemberA, RoleX), new ProjectTeamAssignment(MemberB, RoleY)], Now);
        var version = settings.Version;
        var updatedAt = settings.UpdatedAt;

        var changed = settings.ReplaceTeam(
            [new ProjectTeamAssignment(MemberB, RoleY), new ProjectTeamAssignment(MemberA, RoleX)],
            Later);

        Assert.False(changed);
        Assert.Equal(version, settings.Version);
        Assert.Equal(updatedAt, settings.UpdatedAt);
    }

    [Fact]
    public void AnEmptyListClearsTheTeam()
    {
        var settings = Create();
        settings.ReplaceTeam([new ProjectTeamAssignment(MemberA, RoleX)], Now);

        var changed = settings.ReplaceTeam([], Later);

        Assert.True(changed);
        Assert.Empty(settings.Team);
        Assert.Equal(2, settings.Version);
    }

    [Fact]
    public void AnEmptyListOverNoTeamChangesNothing()
    {
        var settings = Create();

        var changed = settings.ReplaceTeam([], Later);

        Assert.False(changed);
        Assert.Equal(0, settings.Version);
        Assert.Equal(Now, settings.UpdatedAt);
    }

    private static readonly Guid CompanyId = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly ProjectBillingAccount Account = new("Bancolombia", "123456", "COP");

    [Fact]
    public void ChangingTheCutDayKeepsTheCutThatAlreadyHappened()
    {
        var settings = Create();

        var changed = settings.ChangeBilling(new ProjectBillingChange(18, null, null, false, false), 15, new DateOnly(2026, 12, 20), Later);

        Assert.True(changed);
        Assert.Equal(1, settings.Version);
        Assert.Equal(18, settings.CutDay);
        Assert.Equal(new DateOnly(2026, 12, 20), settings.CutDayChangedOn);
        Assert.Equal(new DateOnly(2026, 12, 15), settings.CutBeforeChange);
        Assert.Equal(new DateOnly(2026, 11, 15), settings.PreviousCutBeforeChange);
        Assert.Equal(new DateOnly(2026, 12, 15), BillingCutSchedule.Of(15, settings).LastBefore(new DateOnly(2026, 12, 22)));
    }

    // Segundo cambio con el corte del 28 de febrero aún pendiente: el anterior sigue siendo el del 31 de enero, del primer calendario.
    [Fact]
    public void ASecondCutDayChangeKeepsThePreviousCutOfTheOriginalDay()
    {
        var settings = Create();
        settings.ChangeBilling(new ProjectBillingChange(15, null, null, false, false), null, new DateOnly(2027, 3, 11), Later);

        settings.ChangeBilling(new ProjectBillingChange(28, null, null, false, false), null, new DateOnly(2027, 3, 12), Later);

        Assert.Equal(
            (new DateOnly(2027, 2, 28), new DateOnly(2027, 1, 31)), (settings.CutBeforeChange, settings.PreviousCutBeforeChange));
    }

    [Fact]
    public void ChangingOnlyTheCompanyDoesNotTouchTheCut()
    {
        var settings = Create();

        var changed = settings.ChangeBilling(new ProjectBillingChange(15, CompanyId, Account, false, false), 15, new DateOnly(2026, 12, 20), Later);

        Assert.True(changed);
        Assert.Null(settings.CutDay);
        Assert.Null(settings.CutDayChangedOn);
        Assert.Null(settings.CutBeforeChange);
        Assert.Equal(CompanyId, settings.BillingCompanyId);
        Assert.Equal(Account, settings.BillingAccount);
        Assert.Equal(15, BillingCutSchedule.Of(15, settings).CutDay);
    }

    [Fact]
    public void TheSameValuesDoNotRaiseTheVersion()
    {
        var settings = Create();
        var values = new ProjectBillingChange(18, CompanyId, Account, false, false);
        settings.ChangeBilling(values, 15, new DateOnly(2026, 12, 20), Now);

        var changed = settings.ChangeBilling(values, 15, new DateOnly(2026, 12, 25), Later);

        Assert.False(changed);
        Assert.Equal(1, settings.Version);
        Assert.Equal(Now, settings.UpdatedAt);
        Assert.Equal(new DateOnly(2026, 12, 20), settings.CutDayChangedOn);
    }

    [Fact]
    public void ChangingBillingAndTheTeamShareTheVersion()
    {
        var settings = Create();
        settings.ReplaceTeam([new ProjectTeamAssignment(MemberA, RoleX)], Now);

        settings.ChangeBilling(new ProjectBillingChange(18, CompanyId, null, false, false), 15, new DateOnly(2026, 12, 20), Later);

        Assert.Equal(2, settings.Version);
        Assert.Null(settings.BillingAccount);
        Assert.Single(settings.Team);
    }

    [Fact]
    public void TurningPreInvoicesOnRaisesTheVersionOnce()
    {
        var settings = Create();
        Assert.False(settings.PreInvoiceEnabled);
        var turnOn = new ProjectBillingChange(null, null, null, true, false);

        var changed = settings.ChangeBilling(turnOn, null, new DateOnly(2026, 12, 20), Later);
        var again = settings.ChangeBilling(turnOn, null, new DateOnly(2026, 12, 20), Later);

        Assert.True(changed);
        Assert.False(again);
        Assert.True(settings.PreInvoiceEnabled);
        Assert.Equal(1, settings.Version);
    }

    [Fact]
    public void RequiringThePurchaseOrderRaisesTheVersionOnce()
    {
        var settings = Create();
        Assert.False(settings.PurchaseOrderRequired);
        var require = new ProjectBillingChange(null, null, null, false, true);

        var changed = settings.ChangeBilling(require, null, new DateOnly(2026, 12, 20), Later);
        var again = settings.ChangeBilling(require, null, new DateOnly(2026, 12, 20), Later);

        Assert.True(changed);
        Assert.False(again);
        Assert.True(settings.PurchaseOrderRequired);
        Assert.Equal(1, settings.Version);
    }
}
