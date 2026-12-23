using BuildingBlocks.Application;
using Modules.Identity.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wholesale.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// <c>POST /wholesale-invitations/{token}/session</c> con Google: la sesión se abre para el usuario que el subject ya tiene o,
/// si no tiene ninguno, para el que se aprovisiona por el <b>correo verificado de Google</b>. Spec 598: sólo si la cuenta es la
/// del correo invitado, y se comprueba antes de vincular o aprovisionar. Nunca se aprovisiona un usuario que después no se usa.
/// </summary>
public sealed class WholesaleInvitationGoogleSessionTests
{
    private const string GoogleEmail = "ana@gmail.com";
    private const string Subject = "google-sub-1";

    private readonly FakeIdentity _identity = new();
    private readonly FakeTenancyUnitOfWork _tenancy = new();

    private WholesaleInvitationGoogleSession Session() => new(_tenancy, _identity, _identity, _identity, _identity);

    private static Distributor Invitation(string email = GoogleEmail) =>
        Distributor.Invite(
            Guid.CreateVersion7(), email, "Distribuciones Norte", "CO", "NIT", "900123456", "Ana Perez", PriceListId.New(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), InvitationTokens.HashOf(InvitationTokens.Generate()), Guid.CreateVersion7(), null, null,
            DateTimeOffset.UtcNow);

    private Task<ProviderLinkOutcome> OpenAsync(Distributor invitation, string verifiedEmail = GoogleEmail) =>
        Session().OpenAsync(invitation, verifiedEmail, Subject, TestContext.Current.CancellationToken);

    [Fact]
    public async Task ASubjectAlreadyLinkedUsesThatUserAndProvisionsNothing()
    {
        var existing = _identity.AddUser(GoogleEmail, Subject);

        var outcome = await OpenAsync(Invitation());

        Assert.Equal(ProviderLinkOutcome.Linked(existing), outcome);
        Assert.Empty(_identity.Provisioned);
        Assert.Equal((1, 1, GoogleEmail), (_tenancy.Scopes, _tenancy.Commits, _tenancy.LockedEmail));
    }

    // El correo invitado sin usuario: se aprovisiona y se vincula, como antes.
    [Fact]
    public async Task TheInvitedEmailWithoutAUserIsProvisionedAndLinked()
    {
        var outcome = await OpenAsync(Invitation());

        var provisioned = Assert.Single(_identity.Provisioned);
        Assert.Equal(ProviderLinkOutcome.Linked(provisioned), outcome);
        Assert.Equal(GoogleEmail, _identity.EmailOf(provisioned));
        Assert.Equal(provisioned, _identity.UserForSubject(Subject));
        Assert.Equal((1, GoogleEmail), (_tenancy.Commits, _tenancy.LockedEmail));
    }

    // Spec 598 D-4: un subject sin vincular con otro correo no vincula ni aprovisiona; tampoco si ese otro correo ya tiene usuario.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnlinkedSubjectWithAnotherEmailIs403AndNothingIsLinkedOrProvisioned(bool otherEmailHasAUser)
    {
        if (otherEmailHasAUser)
        {
            _identity.AddUser(GoogleEmail, subject: null);
        }

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => OpenAsync(Invitation("invitada@distri.co")));

        Assert.Equal("wholesale.invitation.email_mismatch", error.Code);
        Assert.Empty(_identity.Provisioned);
        Assert.Null(_identity.UserForSubject(Subject));
        Assert.Equal(0, _tenancy.Commits);
    }

    [Fact]
    public async Task AnEmailWithAUserAndANewSubjectLinksThatUserWithoutProvisioning()
    {
        var existing = _identity.AddUser(GoogleEmail, subject: null);

        var outcome = await OpenAsync(Invitation());

        Assert.Equal(ProviderLinkOutcome.Linked(existing), outcome);
        Assert.Empty(_identity.Provisioned);
    }

    // Spec 598 D-4: manda el correo de la cuenta del subject, no el del token.
    [Fact]
    public async Task ASubjectLinkedToAnAccountWithAnotherEmailIs403()
    {
        _identity.AddUser("otra@distri.co", Subject);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => OpenAsync(Invitation()));

        Assert.Equal("wholesale.invitation.email_mismatch", error.Code);
        Assert.Empty(_identity.Provisioned);
        Assert.Equal(0, _tenancy.Commits);
    }

    [Fact]
    public async Task ASubjectLinkedToTheInvitedAccountOpensItEvenIfGoogleReportsAnotherEmail()
    {
        var existing = _identity.AddUser(GoogleEmail, Subject);

        var outcome = await OpenAsync(Invitation(), verifiedEmail: "cambiada@gmail.com");

        Assert.Equal(ProviderLinkOutcome.Linked(existing), outcome);
        Assert.Empty(_identity.Provisioned);
        Assert.Equal(1, _tenancy.Commits);
    }

    [Fact]
    public async Task ADenialOtherThanAMissingUserIsReturnedWithoutProvisioning()
    {
        _identity.DenyWith = "email_invalid";

        var outcome = await OpenAsync(Invitation());

        Assert.Equal(ProviderLinkOutcome.Denied("email_invalid"), outcome);
        Assert.Empty(_identity.Provisioned);
        Assert.Equal(0, _tenancy.Commits);
    }

    /// <summary>Las reglas de <c>ProviderLinkingService</c> e <c>IdentityProvisioningService</c> sobre un directorio en memoria.</summary>
    private sealed class FakeIdentity : IIdentityProvisioning, IProviderLinking, IProviderIdentityResolver, IUserDirectory
    {
        private readonly Dictionary<Guid, string> _emails = [];
        private readonly Dictionary<string, Guid> _subjects = [];

        public List<Guid> Provisioned { get; } = [];

        public string? DenyWith { get; set; }

        public Guid AddUser(string email, string? subject)
        {
            var id = Guid.CreateVersion7();
            _emails[id] = email;
            if (subject is not null)
            {
                _subjects[subject] = id;
            }

            return id;
        }

        public string? EmailOf(Guid userId) => _emails.TryGetValue(userId, out var email) ? email : null;

        public Guid? UserForSubject(string subject) => _subjects.TryGetValue(subject, out var id) ? id : null;

        public Task<Guid?> ResolveUserIdAsync(string provider, string subject, CancellationToken cancellationToken) =>
            Task.FromResult(UserForSubject(subject));

        public Task<string?> GetEmailAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(EmailOf(userId));

        public Task<Guid?> FindUserIdByEmailAsync(string email, CancellationToken cancellationToken) =>
            Task.FromResult(FindByEmail(email));

        public Task<Guid> GetOrProvisionInvitedUserAsync(string email, CancellationToken cancellationToken)
        {
            if (FindByEmail(email) is { } existing)
            {
                return Task.FromResult(existing);
            }

            var id = AddUser(email, subject: null);
            Provisioned.Add(id);
            return Task.FromResult(id);
        }

        public Task<ProviderLinkOutcome> LinkAndActivateAsync(
            string provider, string subject, string? email, bool emailVerified, CancellationToken cancellationToken)
        {
            if (_subjects.TryGetValue(subject, out var linked))
            {
                return Task.FromResult(ProviderLinkOutcome.Linked(linked));
            }

            if (DenyWith is not null)
            {
                return Task.FromResult(ProviderLinkOutcome.Denied(DenyWith));
            }

            if (FindByEmail(email) is not { } user)
            {
                return Task.FromResult(ProviderLinkOutcome.Denied("invitation_required"));
            }

            _subjects[subject] = user;
            return Task.FromResult(ProviderLinkOutcome.Linked(user));
        }

        private Guid? FindByEmail(string? email) =>
            _emails.Where(pair => string.Equals(pair.Value, email, StringComparison.OrdinalIgnoreCase))
                .Select(pair => (Guid?)pair.Key)
                .FirstOrDefault();
    }

    private sealed class FakeTenancyUnitOfWork : ITenancyUnitOfWork
    {
        public int Scopes { get; private set; }

        public int Commits { get; private set; }

        public string? LockedEmail { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<IUserLifecycleScope> BeginUserLifecycleScopeAsync(string email, CancellationToken cancellationToken)
        {
            Scopes++;
            LockedEmail = email;
            return Task.FromResult<IUserLifecycleScope>(new Scope(this));
        }

        public Task<ITenantChangeScope> BeginTenantChangeScopeAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private sealed class Scope(FakeTenancyUnitOfWork owner) : IUserLifecycleScope
        {
            public Task CommitAsync(CancellationToken cancellationToken)
            {
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
