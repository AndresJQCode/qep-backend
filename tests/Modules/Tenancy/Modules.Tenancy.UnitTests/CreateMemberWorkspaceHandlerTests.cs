using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>La capa del comando de <c>POST …/workspaces</c> (spec 2026-12-02): el tenant, el cuerpo y el usuario de Identity.</summary>
public sealed class CreateMemberWorkspaceHandlerTests
{
    private static readonly TenantId Origin = TenantId.New();

    private static readonly TenantRegistrationData Data =
        new("Mi Tienda", "mi-tienda", "es-CO", "America/Bogota", "dd/MM/yyyy");

    private sealed class Fixture
    {
        public Fixture(bool known = true, params string[] permissions)
        {
            Context = new OperatorContext(Origin, permissions);
            var emails = new Dictionary<Guid, string>();
            if (known)
            {
                emails[Context.SubjectId] = "ana@example.com";
            }

            Handler = new CreateMemberWorkspaceHandler(
                Registration, new StubUserDirectory(emails), Context, new CreateMemberWorkspaceValidator());
        }

        public OperatorContext Context { get; }
        public RecordingRegistration Registration { get; } = new();
        public CreateMemberWorkspaceHandler Handler { get; }

        public Task<MemberWorkspaceDto> SendAsync(TenantRegistrationData? data = null, TenantId? origin = null) =>
            Handler.HandleAsync(
                new CreateMemberWorkspaceCommand(origin ?? Origin, data ?? Data, "trace"), TestContext.Current.CancellationToken);
    }

    // DO-1: sin ningún permiso. Manda el interruptor, que relee el alta.
    [Fact]
    public async Task ASubjectWithoutPermissionsCreatesTheWorkspace()
    {
        var fixture = new Fixture();

        var created = await fixture.SendAsync();

        Assert.Equal(new MemberWorkspaceDto(fixture.Registration.Created, fixture.Context.SubjectId), created);
        Assert.Equal([(Origin, fixture.Context.SubjectId, "ana@example.com", Data, "trace")], fixture.Registration.Calls);
    }

    [Fact]
    public async Task AnotherTenantIsDeniedBeforeValidating()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            fixture.SendAsync(Data with { Slug = string.Empty }, TenantId.New()));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(fixture.Registration.Calls);
    }

    // § 8.4: con el stub, un X-Subject-Id inventado no es un usuario de Identity.
    [Fact]
    public async Task ASubjectThatIsNotAnIdentityUserIsDenied()
    {
        var fixture = new Fixture(known: false);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => fixture.SendAsync());

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(fixture.Registration.Calls);
    }

    [Fact]
    public async Task MissingOrTooLongFieldsAreValidationErrorsWithTheirField()
    {
        var fixture = new Fixture();

        var error = await Assert.ThrowsAsync<ValidationException>(() => fixture.SendAsync(Data with
        {
            DisplayName = " ",
            Slug = string.Empty,
            TimeZone = new string('x', 101),
            Language = new string('x', 11),
        }));

        Assert.Equal(
            ["DisplayName", "Language", "TimeZone"],
            error.Errors.Select(failure => failure.PropertyName).Distinct().Order(StringComparer.Ordinal));
        Assert.Empty(fixture.Registration.Calls);
    }

    // Spec 2026-12-08: sin slug el alta lo genera.
    [Fact]
    public async Task AnEmptySlugIsNotAValidationError()
    {
        var fixture = new Fixture();

        await fixture.SendAsync(Data with { Slug = string.Empty });

        Assert.Equal(string.Empty, Assert.Single(fixture.Registration.Calls).Data.Slug);
    }

    // El validador sólo cubre presencia y largo de los opcionales: no tapa slug.invalid ni display_name.invalid.
    [Fact]
    public async Task TheValidatorLeavesTheFormatToTheDomain()
    {
        var fixture = new Fixture();

        await fixture.SendAsync(Data with { DisplayName = new string('x', 200), Slug = "a" });

        Assert.Single(fixture.Registration.Calls);
    }

    private sealed class RecordingRegistration : ITenantRegistration
    {
        public Guid Created { get; } = Guid.CreateVersion7();

        public List<(TenantId Origin, Guid UserId, string Email, TenantRegistrationData Data, string CorrelationId)> Calls { get; } = [];

        public Task<Guid> RegisterMemberWorkspaceAsync(
            TenantId originTenantId, Guid userId, string userEmail, TenantRegistrationData data, string correlationId,
            CancellationToken cancellationToken)
        {
            Calls.Add((originTenantId, userId, userEmail, data, correlationId));
            return Task.FromResult(Created);
        }

        public Task<Guid> RegisterOwnerTenantAsync(
            Guid ownerUserId, TenantRegistrationData data, string correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task EnsureRegistrableAsync(TenantRegistrationData data, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> RegisterInvitedTenantAsync(
            TenantId tenantId, Guid ownerUserId, TenantRegistrationData data, IReadOnlyList<TenantModuleKey> modules,
            IReadOnlyCollection<TenantModuleKey> hiddenInMenu,
            string correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
