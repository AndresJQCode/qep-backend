using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>El alta de un workspace por un miembro (spec 2026-12-02 § 6): quién puede, idempotencia, cupo, orden y auditoría.</summary>
public sealed class MemberWorkspaceRegistrationTests
{
    private const string Email = "ana@example.com";
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static readonly TenantRegistrationData Data =
        new("Mi Tienda", "mi-tienda", "es-CO", "America/Bogota", "dd/MM/yyyy");

    private sealed class Fixture
    {
        public Fixture(
            MembershipState state = MembershipState.Active,
            TenantStatus originStatus = TenantStatus.Active,
            bool allowed = true,
            INewTenantProvisioning[]? provisioning = null,
            string? originName = null,
            int slugCollisions = 0)
        {
            Origin = NewTenant("origen", "Origen", MembershipId.New(), Now.AddYears(-1));
            Tenants = new InMemoryTenants(Steps, Origin);
            var originMembership = originName is null
                ? MembershipIn(state, Origin, User)
                : Membership.CreateActive(
                    MembershipId.New(), User, Origin.Id, ["advisor"], "console", Now.AddDays(-30), originName);
            Memberships = new InMemoryMembershipRepository(originMembership);
            Creation = new FakeWorkspaceCreation(Steps);
            Creation.States[Origin.Id] = new WorkspaceCreationState(originStatus, allowed);
            var unitOfWork = new SlugCollidingUnitOfWork(Steps, slugCollisions, () =>
            {
                Tenants.All.RemoveAll(tenant => tenant != Origin);
                foreach (var membership in Memberships.All.Where(value => value != originMembership).ToList())
                {
                    Memberships.Remove(membership);
                }

                Modules.Added.Clear();
                Audit.Entries.Clear();
                Outbox.Events.Clear();
            });
            Service = new TenantRegistrationService(
                Tenants, Memberships, Modules, new Defaults(), unitOfWork, Audit, Outbox,
                new FixedClock(Now), new UnusedSlugAvailability(), new FakeSlugSuggestions(),
                provisioning ?? [new Step(Steps, "provision")],
                Tenants, Creation, new RecordingTenantAccessVersion(Steps), Log,
                new StubUserDirectory(new Dictionary<Guid, string>()));
        }

        public Guid User { get; } = Guid.CreateVersion7();
        public List<string> Steps { get; } = [];
        public Tenant Origin { get; }
        public InMemoryTenants Tenants { get; }
        public InMemoryMembershipRepository Memberships { get; }
        public ModuleRows Modules { get; } = new();
        public FakeWorkspaceCreation Creation { get; }
        public RecordingAuditRecorder Audit { get; } = new();
        public RecordingOutboxWriter Outbox { get; } = new();
        public RecordingProvisioningLog Log { get; } = new();
        public TenantRegistrationService Service { get; }

        public Task<Guid> RegisterAsync(TenantRegistrationData? data = null) =>
            Service.RegisterMemberWorkspaceAsync(
                Origin.Id, User, Email, data ?? Data, "trace", TestContext.Current.CancellationToken);

        /// <summary>Un tenant que ya existe con ese slug, con una membresía de <paramref name="owner"/> que es su dueña.</summary>
        public Tenant AddExisting(Guid owner, DateTimeOffset createdAt, string displayName = "Mi Tienda")
        {
            var membershipId = MembershipId.New();
            var tenant = NewTenant("mi-tienda", displayName, membershipId, createdAt);
            Tenants.All.Add(tenant);
            Memberships.Add(Membership.CreateActive(
                membershipId, owner, tenant.Id, [Membership.AdminRole], Membership.RegistrationOrigin, createdAt));
            return tenant;
        }

        public void AssertNothingWritten()
        {
            Assert.DoesNotContain("tenant", Steps);
            Assert.DoesNotContain("save", Steps);
            Assert.DoesNotContain("commit", Steps);
            Assert.DoesNotContain("provision", Steps);
            Assert.Empty(Audit.Entries);
        }
    }

    // DO-1 y DO-2: cualquier rol. El servicio no mira permisos: manda el interruptor.
    [Fact]
    public async Task AMemberOfAnyRoleCreatesAWorkspaceAndOwnsIt()
    {
        var fixture = new Fixture();

        var created = await fixture.RegisterAsync();

        var tenant = fixture.Tenants.All.Single(value => value.Id.Value == created);
        Assert.Equal(
            ("mi-tienda", "Mi Tienda", "CO", "COP", false),
            (tenant.Slug, tenant.DisplayName, tenant.Country, tenant.DefaultCurrency, tenant.AllowMemberWorkspaceCreation));
        var membership = fixture.Memberships.All.Single(value => value.TenantId == tenant.Id);
        Assert.Equal(
            (fixture.User, MembershipState.Active, Membership.RegistrationOrigin),
            (membership.UserId, membership.State, membership.Origin));
        Assert.Equal([Membership.AdminRole], membership.Roles);
        Assert.True(tenant.IsOwner(membership.Id));
        // D-5: los del signup, con su origen; nada se hereda del tenant de origen.
        Assert.Equal(["catalog", "customers"], fixture.Modules.Added.Select(row => row.ModuleKey.Value));
        Assert.All(fixture.Modules.Added, row => Assert.Equal((tenant.Id, TenantModuleSources.Signup), (row.TenantId, row.Source)));
        Assert.Single(fixture.Outbox.Events.OfType<MembershipAcceptedDomainEvent>());
    }

    // § 7: la fila del tenant nuevo, como hoy, y la del de origen, que une origen, nuevo y actor.
    [Fact]
    public async Task TheAuditLinksTheOriginTheNewTenantAndTheActor()
    {
        var fixture = new Fixture();

        var created = await fixture.RegisterAsync();

        Assert.Equal(
            [
                (created, fixture.User, "tenancy.tenant.registered", "tenant", created.ToString()),
                (fixture.Origin.Id.Value, fixture.User, "tenancy.workspace.created", "tenant", created.ToString()),
            ],
            fixture.Audit.Entries.Select(entry =>
                (entry.TenantId!.Value, entry.ActorId, entry.Action, entry.ResourceType, entry.ResourceId)));
        Assert.All(fixture.Audit.Entries, entry => Assert.Empty(entry.ChangedFields));
    }

    // El candado, el descarte y la relectura antes de decidir; guardar, confirmar y sólo entonces aprovisionar.
    [Fact]
    public async Task ItLocksThenRereadsThenSavesCommitsAndProvisions()
    {
        var fixture = new Fixture();

        var created = await fixture.RegisterAsync();

        Assert.Equal([$"lock:{Email}", "discard", "read-switch"], fixture.Steps.Take(3));
        Assert.Equal(
            ["tenant", $"bump:{created}", "save", "commit", $"bump:{created}", "provision"], fixture.Steps.Skip(3));
    }

    [Theory]
    [InlineData(MembershipState.Invited)]
    [InlineData(MembershipState.Suspended)]
    [InlineData(MembershipState.Expired)]
    [InlineData(MembershipState.Removed)]
    public async Task AMembershipThatIsNotActiveIsDenied(MembershipState state)
    {
        var fixture = new Fixture(state);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.RegisterAsync());

        Assert.Equal("authorization.denied", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task SomeoneWithoutAMembershipIsDenied()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            fixture.Service.RegisterMemberWorkspaceAsync(
                fixture.Origin.Id, Guid.CreateVersion7(), Email, Data, "trace", TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", error.Code);
        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task AnInactiveOrMissingOriginIsDenied()
    {
        var inactive = new Fixture(originStatus: TenantStatus.Suspended);
        var missing = new Fixture();
        missing.Creation.States.Clear();

        foreach (var fixture in new[] { inactive, missing })
        {
            var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.RegisterAsync());
            Assert.Equal("authorization.denied", error.Code);
            fixture.AssertNothingWritten();
        }
    }

    // Antes que el formato: un interruptor apagado responde lo mismo con cualquier cuerpo.
    [Fact]
    public async Task WithTheSwitchOffItIsDisabledWhateverTheBody()
    {
        var fixture = new Fixture(allowed: false);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.RegisterAsync(Data with { Slug = "a" }));

        Assert.Equal("tenancy.workspace_creation.disabled", error.Code);
        fixture.AssertNothingWritten();
    }

    [Theory]
    [InlineData("a", "Mi Tienda", "America/Bogota", null, "tenancy.slug.invalid")]
    [InlineData("mi-tienda", "M", "America/Bogota", null, "tenancy.settings.display_name.invalid")]
    [InlineData("mi-tienda", "Mi Tienda", "Marte/Olimpo", null, "tenancy.settings.time_zone.invalid")]
    [InlineData("mi-tienda", "Mi Tienda", "America/Bogota", "en-US", "tenancy.settings.language.invalid")]
    public async Task TheFormatFailsWithTheCodesOfTheRegistration(
        string slug, string displayName, string timeZone, string? language, string code)
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.RegisterAsync(
            Data with { Slug = slug, DisplayName = displayName, TimeZone = timeZone, Language = language }));

        Assert.Equal(code, error.Code);
        fixture.AssertNothingWritten();
    }

    // § 6.1, paso 6: el doble clic o la respuesta perdida reciben el mismo workspace, sin escribir y aunque el cupo esté lleno.
    [Fact]
    public async Task ARepeatedRequestReturnsTheWorkspaceItAlreadyCreated()
    {
        var fixture = new Fixture();
        var existing = fixture.AddExisting(fixture.User, Now.AddMinutes(-10));
        fixture.Creation.Creations.AddRange(Enumerable.Repeat(Now.AddMinutes(-10), 5));

        Assert.Equal(
            existing.Id.Value, await fixture.RegisterAsync(Data with { Slug = " MI-Tienda ", DisplayName = " Mi Tienda " }));

        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task ASlugThatIsNotTheSameRequestIsTaken()
    {
        var otherName = new Fixture();
        otherName.AddExisting(otherName.User, Now.AddMinutes(-1), "Otra Tienda");
        var otherOwner = new Fixture();
        otherOwner.AddExisting(Guid.CreateVersion7(), Now.AddMinutes(-1));
        var old = new Fixture();
        old.AddExisting(old.User, Now.AddMinutes(-10).AddTicks(-1));
        var suspended = new Fixture();
        suspended.AddExisting(suspended.User, Now.AddMinutes(-1)).Suspend(ChangeReason.Nonpayment, Now);
        // Miembro de ese tenant, pero no su dueño.
        var memberOnly = new Fixture();
        var foreign = memberOnly.AddExisting(Guid.CreateVersion7(), Now.AddMinutes(-1));
        memberOnly.Memberships.Add(MembershipIn(MembershipState.Active, foreign, memberOnly.User));

        foreach (var fixture in new[] { otherName, otherOwner, old, suspended, memberOnly })
        {
            var error = await Assert.ThrowsAsync<TenantDomainException>(() => fixture.RegisterAsync());
            Assert.Equal("tenancy.slug.taken", error.Code);
            fixture.AssertNothingWritten();
        }
    }

    // Spec 2026-12-08: sin slug lo genera el alta, y la repetición se reconoce por la persona y el nombre.
    [Fact]
    public async Task AWorkspaceWithoutSlugGetsTheSuggestionForItsName()
    {
        var fixture = new Fixture();

        var created = await fixture.RegisterAsync(Data with { Slug = "" });

        Assert.Equal("mi-tienda", fixture.Tenants.All.Single(value => value.Id.Value == created).Slug);
    }

    [Theory]
    [InlineData("Ana Origen")]
    [InlineData(null)]
    public async Task TheOwnerOfTheNewWorkspaceCarriesTheNameOfTheOriginMembership(string? originName)
    {
        var fixture = new Fixture(originName: originName);

        var created = await fixture.RegisterAsync(Data with { Slug = "" });

        var owner = fixture.Memberships.All.Single(value => value.TenantId.Value == created);
        Assert.Equal(originName, owner.DisplayName);
    }

    [Fact]
    public async Task ARepeatedRequestWithoutSlugReturnsTheWorkspaceItAlreadyCreated()
    {
        var fixture = new Fixture();
        var existing = TenantId.New();
        fixture.Creation.Recent.Add((existing, "Mi Tienda", Now.AddMinutes(-10)));
        fixture.Creation.Creations.AddRange(Enumerable.Repeat(Now.AddMinutes(-10), 5));

        Assert.Equal(existing.Value, await fixture.RegisterAsync(Data with { Slug = "", DisplayName = " Mi Tienda " }));

        fixture.AssertNothingWritten();
    }

    [Fact]
    public async Task ARequestWithoutSlugAndAnotherNameIsANewWorkspace()
    {
        var fixture = new Fixture();
        var existing = TenantId.New();
        fixture.Creation.Recent.Add((existing, "Otra", Now.AddMinutes(-1)));

        var created = await fixture.RegisterAsync(Data with { Slug = "" });

        Assert.NotEqual(existing.Value, created);
        Assert.Equal(2, fixture.Tenants.All.Count);
    }

    [Fact]
    public async Task AGeneratedSlugLostInTheSaveIsRetriedUnderTheSameLock()
    {
        var fixture = new Fixture(slugCollisions: 1);

        var created = await fixture.RegisterAsync(Data with { Slug = "" });

        Assert.Equal("mi-tienda-2", Assert.Single(fixture.Tenants.All, value => value.Id != fixture.Origin.Id).Slug);
        Assert.Single(fixture.Steps, step => step == $"lock:{Email}");
        Assert.Single(fixture.Steps, step => step == "commit");
        Assert.Equal(
            ["tenancy.tenant.registered", "tenancy.workspace.created"], fixture.Audit.Entries.Select(entry => entry.Action));
        Assert.All(fixture.Audit.Entries, entry => Assert.Equal(created.ToString(), entry.ResourceId));
    }

    [Fact]
    public async Task TheFormatWithoutSlugFailsBeforeLookingForARepetition()
    {
        var fixture = new Fixture();
        fixture.Creation.Recent.Add((TenantId.New(), "M", Now.AddMinutes(-1)));

        var error = await Assert.ThrowsAsync<TenantDomainException>(
            () => fixture.RegisterAsync(Data with { Slug = "", DisplayName = "M" }));

        Assert.Equal("tenancy.settings.display_name.invalid", error.Code);
        fixture.AssertNothingWritten();
    }

    // D-6: cinco cada 24 horas. El de hace 24 horas exactas ya no cuenta, así que éste es el quinto.
    [Fact]
    public async Task TheFifthWorkspaceOfTheDayIsCreated()
    {
        var fixture = new Fixture();
        fixture.Creation.Creations.AddRange(
            [Now.AddHours(-24), Now.AddHours(-23), Now.AddHours(-3), Now.AddHours(-2), Now.AddHours(-1)]);

        await fixture.RegisterAsync();

        Assert.Equal(2, fixture.Tenants.All.Count);
    }

    [Fact]
    public async Task TheSixthWorkspaceOfTheDayIsRateLimited()
    {
        var fixture = new Fixture();
        // Seis ya creados (el registro público no tiene cupo): hay sitio cuando salga el quinto más reciente, no el más viejo.
        fixture.Creation.Creations.AddRange(
            [Now.AddHours(-23), Now.AddHours(-20), Now.AddHours(-4), Now.AddHours(-3), Now.AddHours(-2), Now.AddHours(-1)]);

        var error = await Assert.ThrowsAsync<RequestRateLimitedException>(() => fixture.RegisterAsync());

        Assert.Equal(
            ("tenancy.workspace_creation.limit_reached", (TimeSpan?)TimeSpan.FromHours(4)), (error.Code, error.RetryAfter));
        fixture.AssertNothingWritten();
    }

    // § 6.4: el tenant ya existe; un fallo del aprovisionamiento se registra, no corta los demás pasos y responde bien.
    [Fact]
    public async Task AProvisioningFailureIsLoggedAndTheWorkspaceStands()
    {
        var provisioned = new List<string>();
        var failure = new InvalidOperationException("quotations is down");
        var fixture = new Fixture(provisioning: [new Failing(failure), new Step(provisioned, "second")]);

        var created = await fixture.RegisterAsync();

        Assert.Equal([(new TenantId(created), nameof(Failing), (Exception)failure)], fixture.Log.Failures);
        Assert.Equal(["second"], provisioned);
        Assert.Contains("commit", fixture.Steps);
    }

    // Cerrar la pestaña después del commit no deja el workspace a medio aprovisionar.
    [Fact]
    public async Task ProvisioningIgnoresTheCancellationOfTheRequest()
    {
        var recorder = new TokenRecorder();
        var fixture = new Fixture(provisioning: [recorder]);

        await fixture.RegisterAsync();

        Assert.Equal(CancellationToken.None, recorder.Received);
    }

    private static Tenant NewTenant(string slug, string displayName, MembershipId owner, DateTimeOffset createdAt) =>
        Tenant.Create(TenantId.New(), slug, displayName, "es-CO", "America/Bogota", "dd/MM/yyyy", owner, createdAt);

    private static Membership MembershipIn(MembershipState state, Tenant tenant, Guid userId)
    {
        var at = Now.AddDays(-30);
        Membership membership;
        if (state is MembershipState.Invited or MembershipState.Expired)
        {
            membership = Membership.Invite(
                MembershipId.New(), userId, tenant.Id, "Ana", ["advisor"], "console", "token", new string('a', 64), at,
                TimeSpan.FromHours(72));
            if (state == MembershipState.Expired)
            {
                membership.Expire(Now);
            }
        }
        else
        {
            membership = Membership.CreateActive(MembershipId.New(), userId, tenant.Id, ["advisor"], "console", at);
            if (state == MembershipState.Suspended)
            {
                membership.Suspend(tenant, Now);
            }
            else if (state == MembershipState.Removed)
            {
                membership.Remove(tenant, Now);
            }
        }

        Assert.Equal(state, membership.State);
        return membership;
    }

    private sealed class Defaults : ITenantModuleDefaults
    {
        public IReadOnlyCollection<TenantModuleKey> ForNewTenants { get; } = [TenantModuleKeys.Catalog, TenantModuleKeys.Customers];
    }

    private sealed class ModuleRows : ITenantModuleRepository
    {
        public List<TenantModule> Added { get; } = [];

        public void Add(TenantModule tenantModule) => Added.Add(tenantModule);

        public Task<IReadOnlyList<TenantModule>> ListByTenantAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedSlugAvailability : ITenantSlugAvailability
    {
        public Task<bool> IsTakenAsync(string normalizedSlug, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The member registration finds the slug owner through ITenantSlugDirectory.");
    }

    private sealed class Step(List<string> steps, string name) : INewTenantProvisioning
    {
        public Task ProvisionAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            steps.Add(name);
            return Task.CompletedTask;
        }
    }

    private sealed class Failing(Exception failure) : INewTenantProvisioning
    {
        public Task ProvisionAsync(TenantId tenantId, CancellationToken cancellationToken) => throw failure;
    }

    private sealed class TokenRecorder : INewTenantProvisioning
    {
        public CancellationToken? Received { get; private set; }

        public Task ProvisionAsync(TenantId tenantId, CancellationToken cancellationToken)
        {
            Received = cancellationToken;
            return Task.CompletedTask;
        }
    }
}
