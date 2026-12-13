namespace Bootstrapper.UnitTests;

/// <summary>
/// Las dos reglas del nombre visible de un miembro (decisión del owner, 2026-12-13): en la consola, nombre o correo; en lo que sale
/// de la empresa, sólo el nombre.
/// </summary>
public sealed class MemberDisplayNameTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TheConsoleRuleShowsTheNameWhenThereIsOne()
    {
        Assert.Equal("Ana Pérez", MemberDisplayName.ForConsole("Ana Pérez", "ana@example.com"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TheConsoleRuleFallsBackToTheEmailWhenTheNameIsMissingOrBlank(string? displayName)
    {
        Assert.Equal("ana@example.com", MemberDisplayName.ForConsole(displayName, "ana@example.com"));
    }

    [Fact]
    public void TheConsoleRuleWithoutNameNorEmailIsNullOrTheLabel()
    {
        Assert.Null(MemberDisplayName.ForConsole(null, null));
        Assert.Null(MemberDisplayName.ForConsole(" ", ""));
        Assert.Equal("Sin nombre", MemberDisplayName.ForConsole(null, null, "Sin nombre"));
        Assert.Equal("ana@example.com", MemberDisplayName.ForConsole(null, "ana@example.com", "Sin nombre"));
    }

    [Fact]
    public void TheCustomerRuleShowsOnlyTheName()
    {
        Assert.Equal("Ana Pérez", MemberDisplayName.ForCustomer("Ana Pérez"));
        Assert.Null(MemberDisplayName.ForCustomer(null));
        Assert.Null(MemberDisplayName.ForCustomer("  "));
        Assert.Equal("Cajero", MemberDisplayName.ForCustomer(null, "Cajero"));
        Assert.Equal("Ana Pérez", MemberDisplayName.ForCustomer("Ana Pérez", "Cajero"));
    }

    [Fact]
    public async Task EmailsOfUnnamedAskIdentityOnceAndOnlyForTheUnnamed()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var named = Guid.CreateVersion7();
        var users = new StubUserDirectory(new Dictionary<Guid, string>
        {
            [first] = "ana@example.com",
            [second] = "beto@example.com",
            [named] = "zoe@example.com",
        });

        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, [(first, null), (second, "  "), (named, "Zoe Named")], Ct);

        Assert.Equal(2, emails.Count);
        Assert.Equal("ana@example.com", emails[first]);
        Assert.Equal("beto@example.com", emails[second]);
        Assert.Equal(1, users.GetEmailsCalls);
        Assert.Equal(0, users.GetEmailCalls);
    }

    [Fact]
    public async Task EmailsOfUnnamedDoNotAskIdentityWhenEveryoneHasAName()
    {
        var users = new StubUserDirectory(new Dictionary<Guid, string>());

        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(users, [(Guid.CreateVersion7(), "Zoe Named")], Ct);

        Assert.Empty(emails);
        Assert.Equal(0, users.GetEmailsCalls);
        Assert.Equal(0, users.GetEmailCalls);
    }
}
