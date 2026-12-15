using Modules.Buyers.Domain;

namespace Modules.Buyers.UnitTests;

public sealed class BuyerAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private static BuyerAccount NewAccount() => BuyerAccount.Register(Guid.NewGuid(), "ana@correo.com", "hash-1", Now);

    [Fact]
    public void RegisterStartsUnverified()
    {
        var account = NewAccount();
        Assert.False(account.IsVerified);
        Assert.Null(account.EmailVerifiedAt);
        Assert.Equal(Now, account.CreatedAt);
    }

    [Fact]
    public void MarkVerificationResentRestartsTheRetentionOfAnUnverifiedAccount()
    {
        var account = NewAccount();

        account.MarkVerificationResent(Now.AddDays(6));

        Assert.Equal(Now.AddDays(6), account.UpdatedAt);
        Assert.False(account.IsVerified);
    }

    [Fact]
    public void MarkVerificationResentDoesNotTouchAVerifiedAccount()
    {
        var account = NewAccount();
        account.MarkEmailVerified(Now);

        account.MarkVerificationResent(Now.AddDays(6));

        Assert.Equal(Now, account.UpdatedAt);
    }

    [Fact]
    public void ReplacePendingRegistrationThrowsOnAVerifiedAccount()
    {
        var account = NewAccount();
        account.MarkEmailVerified(Now);
        Assert.Throws<InvalidOperationException>(() => account.ReplacePendingRegistration("hash-2", Now));
    }

    [Fact]
    public void ReplacePendingRegistrationSwapsTheHashAndMovesUpdatedAt()
    {
        var account = NewAccount();
        var later = Now.AddHours(1);
        account.ReplacePendingRegistration("hash-2", later);
        Assert.Equal("hash-2", account.PasswordHash);
        Assert.Equal(later, account.UpdatedAt);
    }

    [Fact]
    public void RegisteringKeepsTheConsentPendingUntilItIsReleased()
    {
        var id = Guid.NewGuid();
        var account = BuyerAccount.Register(
            Guid.NewGuid(), "ana@correo.com", "hash-1", Now, new PendingBuyerConsent("203.0.113.10", "acme.lulocrm.com"));

        var consent = account.ReleasePendingConsent(id);

        Assert.NotNull(consent);
        Assert.Equal(id, consent.Id);
        Assert.Equal(account.Id, consent.AccountId);
        Assert.Equal("ana@correo.com", consent.Email);
        Assert.Equal("203.0.113.10", consent.VisitorIp);
        Assert.Equal("acme.lulocrm.com", consent.StoreHost);
        Assert.Equal("https://acme.lulocrm.com/cuenta/politica", consent.PolicyUrl);
        Assert.Equal(Now, consent.AcceptedAt);
        // Una sola vez por cuenta: lo pendiente ya salió.
        Assert.Null(account.ReleasePendingConsent(Guid.NewGuid()));
    }

    [Fact]
    public void DiscardingThePendingConsentLeavesNothingToRelease()
    {
        var account = BuyerAccount.Register(
            Guid.NewGuid(), "ana@correo.com", "hash-1", Now, new PendingBuyerConsent("203.0.113.10", "acme.lulocrm.com"));

        account.DiscardPendingConsent();

        Assert.Null(account.ReleasePendingConsent(Guid.NewGuid()));
    }

    [Fact]
    public void AnAccountRegisteredWithoutAConsentReleasesNothing()
    {
        Assert.Null(NewAccount().ReleasePendingConsent(Guid.NewGuid()));
    }

    [Fact]
    public void ReplacingAPendingRegistrationReplacesItsPendingConsent()
    {
        var account = BuyerAccount.Register(
            Guid.NewGuid(), "ana@correo.com", "hash-1", Now, new PendingBuyerConsent("198.51.100.7", "otra.lulocrm.com"));
        var later = Now.AddHours(2);

        account.ReplacePendingRegistration("hash-2", later, new PendingBuyerConsent("203.0.113.10", "acme.lulocrm.com"));

        var consent = account.ReleasePendingConsent(Guid.NewGuid());
        Assert.NotNull(consent);
        Assert.Equal("203.0.113.10", consent.VisitorIp);
        Assert.Equal("acme.lulocrm.com", consent.StoreHost);
        Assert.Equal(later, consent.AcceptedAt);
    }

    [Fact]
    public void MarkEmailVerifiedKeepsTheFirstTimestamp()
    {
        var account = NewAccount();
        account.MarkEmailVerified(Now.AddMinutes(1));
        account.MarkEmailVerified(Now.AddMinutes(9));
        Assert.True(account.IsVerified);
        Assert.Equal(Now.AddMinutes(1), account.EmailVerifiedAt);
    }

    [Fact]
    public void ChangePasswordHashSwapsTheHash()
    {
        var account = NewAccount();
        account.ChangePasswordHash("hash-3", Now.AddDays(1));
        Assert.Equal("hash-3", account.PasswordHash);
        Assert.Equal(Now.AddDays(1), account.UpdatedAt);
    }
}
