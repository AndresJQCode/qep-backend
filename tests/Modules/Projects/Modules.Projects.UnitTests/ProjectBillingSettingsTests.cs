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
}
