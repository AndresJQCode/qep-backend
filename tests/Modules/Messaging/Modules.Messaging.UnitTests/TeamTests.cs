using Modules.Messaging.Domain;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-06 §6 A1: reglas del agregado <see cref="Team"/> y de su fila de pertenencia.</summary>
public sealed class TeamTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(1);

    [Fact]
    public void CreateTrimsTheNameAndStartsAtVersionOne()
    {
        var team = Team.Create(TenantId, "  Ventas ", Now);

        Assert.Equal("Ventas", team.Name);
        Assert.Equal(1, team.Version);
        Assert.Equal(TenantId, team.TenantId);
        Assert.NotEqual(Guid.Empty, team.Id);
        Assert.Equal(Now, team.CreatedAt);
        Assert.Equal(Now, team.UpdatedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyNameIsNameInvalid(string? name)
    {
        var error = Assert.Throws<MessagingDomainException>(() => Team.Create(TenantId, name, Now));

        Assert.Equal(MessagingErrorCodes.TeamNameInvalid, error.Code);
        Assert.Equal("messaging.team.name_invalid", error.Code);
    }

    [Fact]
    public void ANameOfSixtyCharactersPassesAndSixtyOneIsNameInvalid()
    {
        Assert.Equal(60, Team.Create(TenantId, new string('a', 60), Now).Name.Length);

        var error = Assert.Throws<MessagingDomainException>(() => Team.Create(TenantId, new string('a', 61), Now));

        Assert.Equal(MessagingErrorCodes.TeamNameInvalid, error.Code);
    }

    [Fact]
    public void UpdateRenamesAndBumpsTheVersion()
    {
        var team = Team.Create(TenantId, "Ventas", Now);

        team.Update("Soporte", Later);

        Assert.Equal("Soporte", team.Name);
        Assert.Equal(Later, team.UpdatedAt);
        Assert.Equal(Now, team.CreatedAt);
        Assert.Equal(2, team.Version);
    }

    [Fact]
    public void ARejectedUpdateLeavesTheTeamAsItWas()
    {
        var team = Team.Create(TenantId, "Ventas", Now);

        Assert.Throws<MessagingDomainException>(() => team.Update("", Later));

        Assert.Equal("Ventas", team.Name);
        Assert.Equal(1, team.Version);
        Assert.Equal(Now, team.UpdatedAt);
    }

    [Fact]
    public void TeamMemberCreateCarriesTheTeamTheMemberAndTheTenant()
    {
        var teamId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();

        var row = TeamMember.Create(teamId, memberId, TenantId, Now);

        Assert.Equal(teamId, row.TeamId);
        Assert.Equal(memberId, row.MemberId);
        Assert.Equal(TenantId, row.TenantId);
        Assert.Equal(Now, row.AddedAt);
    }
}
