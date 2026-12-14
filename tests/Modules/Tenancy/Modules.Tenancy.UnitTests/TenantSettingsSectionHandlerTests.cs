using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>
/// Los handlers de las rutas por sección de /settings (spec 2026-11-30): el If-Match es el etag de
/// la sección, y la auditoría y el evento llevan sólo los campos de la sección.
/// </summary>
public sealed class TenantSettingsSectionHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly List<string> _steps = [];
    private readonly Tenant _tenant;
    private readonly RecordingTenancyUnitOfWork _unitOfWork;
    private readonly RecordingAuditRecorder _audit = new();
    private readonly RecordingOutboxWriter _outbox = new();
    private readonly RecordingTenantLogoStorage _storage;

    public TenantSettingsSectionHandlerTests()
    {
        _tenant = Tenant.Create(
            TenantId.New(), "qcode-demo", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd",
            MembershipId.New(), Now);
        _unitOfWork = new RecordingTenancyUnitOfWork(_steps);
        _storage = new RecordingTenantLogoStorage(_steps);
    }

    [Fact]
    public async Task IdentityWithTheCurrentETagUpdatesAndAuditsOnlyTheName()
    {
        var settings = await IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(_tenant.Id, "QCode Enterprise", ETag(TenantSettingsSection.Identity), "corr-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal("QCode Enterprise", settings.DisplayName);
        Assert.Equal(1, _unitOfWork.Commits);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("tenancy.settings.updated", entry.Action);
        Assert.Equal(["displayName"], entry.ChangedFields);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(_outbox.Events));
        Assert.Equal(["displayName"], domainEvent.ChangedFields);
        Assert.Equal(TenantSettingsSectionETags.All(_tenant), settings.SectionETags);
    }

    [Fact]
    public async Task AStaleIdentityETagIsAConflictWithoutCommitting()
    {
        var stale = ETag(TenantSettingsSection.Identity);
        _tenant.UpdateIdentity("QCode Other", Now);
        _tenant.PullDomainEvents();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(_tenant.Id, "QCode Enterprise", stale, "corr-1"),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal("QCode Other", _tenant.DisplayName);
        Assert.Equal(0, _unitOfWork.Commits);
        Assert.Empty(_audit.Entries);
    }

    // El If-Match de las rutas viejas (la versión) no es un etag de sección: no coincide.
    [Fact]
    public async Task TheAggregateVersionIsNotASectionETag()
    {
        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(_tenant.Id, "QCode Enterprise", _tenant.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), "corr-1"),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    // El caso que motiva el cambio: otra card guardó antes, y ésta guarda igual.
    [Fact]
    public async Task ARegionalChangeDoesNotStaleTheIdentityETag()
    {
        var identity = ETag(TenantSettingsSection.Identity);
        await RegionalHandler().HandleAsync(
            Regional(ETag(TenantSettingsSection.Regional), currency: "USD"),
            TestContext.Current.CancellationToken);

        var settings = await IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(_tenant.Id, "QCode Enterprise", identity, "corr-2"),
            TestContext.Current.CancellationToken);

        Assert.Equal("QCode Enterprise", settings.DisplayName);
        Assert.Equal("USD", settings.DefaultCurrency);
    }

    [Fact]
    public async Task ASectionWriteWithoutChangesDoesNotCommitNorAudit()
    {
        var before = TenantSettingsSectionETags.All(_tenant);
        var version = _tenant.Version;

        var settings = await IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(_tenant.Id, "QCode Demo", before.Identity, "corr-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal(before, settings.SectionETags);
        Assert.Equal(version, settings.Version);
        Assert.Equal(0, _unitOfWork.Commits);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_outbox.Events);
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        var handler = new UpdateTenantIdentityHandler(
            new InMemoryTenantRepository(_tenant), _unitOfWork, new SettingsUpdateExecutionContext(TenantId.New()),
            _audit, _outbox, new FixedClock(Now), new UpdateTenantIdentityValidator(), _storage);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => handler.HandleAsync(
            new UpdateTenantIdentityCommand(_tenant.Id, "QCode Enterprise", ETag(TenantSettingsSection.Identity), "corr-1"),
            TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", error.Code);
    }

    [Fact]
    public async Task RegionalAuditsOnlyTheRegionalFieldsAndKeepsTheCulture()
    {
        var settings = await RegionalHandler().HandleAsync(
            Regional(ETag(TenantSettingsSection.Regional), country: "MX", currency: "USD", language: "es-ES"),
            TestContext.Current.CancellationToken);

        Assert.Equal("es-CO", settings.DefaultCulture);
        Assert.Equal("QCode Demo", settings.DisplayName);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(["defaultCurrency", "country", "language"], entry.ChangedFields);
    }

    [Fact]
    public async Task RegionalWithoutLanguageKeepsTheStoredOne()
    {
        _tenant.UpdateRegional("CO", "America/Bogota", "yyyy-MM-dd", "COP", "1.234,56", "es-ES", Now);
        _tenant.PullDomainEvents();

        var settings = await RegionalHandler().HandleAsync(
            Regional(ETag(TenantSettingsSection.Regional), currency: "USD"),
            TestContext.Current.CancellationToken);

        Assert.Equal("es-ES", settings.Language);
    }

    [Fact]
    public async Task RegionalWithACurrencyOutsideTheCatalogueIsTheSettingsCode()
    {
        var error = await Assert.ThrowsAsync<TenantDomainException>(() => RegionalHandler().HandleAsync(
            Regional(ETag(TenantSettingsSection.Regional), currency: "XYZ"),
            TestContext.Current.CancellationToken));

        Assert.Equal("tenancy.settings.default_currency.invalid", error.Code);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task CustomersAuditsOnlyTheCustomerFields()
    {
        var settings = await CustomersHandler().HandleAsync(
            new UpdateTenantCustomerRequirementsCommand(
                _tenant.Id,
                "OnCustomerSave",
                new CustomerFieldPolicyInput(new FieldRequirementInput(false, true), new FieldRequirementInput(false, false)),
                ETag(TenantSettingsSection.Customers),
                "corr-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal("OnCustomerSave", settings.PersonTypeRequirement);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(["personTypeRequirement", "customerFieldPolicy"], entry.ChangedFields);
    }

    [Fact]
    public async Task CustomersWithoutKeysKeepsWhatIsStored()
    {
        var policy = new CustomerFieldPolicy(new FieldRequirement(false, true), FieldRequirement.Always);
        _tenant.UpdateCustomerRequirements(PersonTypeRequirement.OnOrderApproval, policy, Now);
        _tenant.PullDomainEvents();

        var settings = await CustomersHandler().HandleAsync(
            new UpdateTenantCustomerRequirementsCommand(_tenant.Id, null, null, ETag(TenantSettingsSection.Customers), "corr-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal("OnOrderApproval", settings.PersonTypeRequirement);
        Assert.Equal(policy, settings.CustomerFieldPolicy);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task CustomersWithAnUnknownRequirementIsTheDomainCode()
    {
        var error = await Assert.ThrowsAsync<TenantDomainException>(() => CustomersHandler().HandleAsync(
            new UpdateTenantCustomerRequirementsCommand(_tenant.Id, "Always", null, ETag(TenantSettingsSection.Customers), "corr-1"),
            TestContext.Current.CancellationToken));

        Assert.Equal("tenancy.settings.person_type_requirement.invalid", error.Code);
    }

    [Fact]
    public async Task AppearanceWithTheCurrentETagUpdatesAndAuditsOnlyTheColors()
    {
        var settings = await AppearanceHandler().HandleAsync(
            Appearance("#1A7F5A", "#FF6600", ETag(TenantSettingsSection.Appearance)),
            TestContext.Current.CancellationToken);

        Assert.Equal(new TenantAppearanceDto("#1A7F5A", "#FF6600"), settings.Appearance);
        Assert.Equal(1, _unitOfWork.Commits);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("tenancy.settings.updated", entry.Action);
        Assert.Equal(["brandColor", "actionColor"], entry.ChangedFields);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(_outbox.Events));
        Assert.Equal(["brandColor", "actionColor"], domainEvent.ChangedFields);
        Assert.Equal(TenantSettingsSectionETags.All(_tenant), settings.SectionETags);
    }

    [Fact]
    public async Task AStaleAppearanceETagIsAConflictWithoutCommitting()
    {
        var stale = ETag(TenantSettingsSection.Appearance);
        _tenant.UpdateAppearance("#000000", "#FFFFFF", Now);
        _tenant.PullDomainEvents();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => AppearanceHandler().HandleAsync(
            Appearance("#1A7F5A", "#FF6600", stale),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal("#000000", _tenant.BrandColor);
        Assert.Equal(0, _unitOfWork.Commits);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AnInvalidColorIsTheDomainCodeWithoutCommitting()
    {
        var error = await Assert.ThrowsAsync<TenantDomainException>(() => AppearanceHandler().HandleAsync(
            Appearance("rojo", "#FF6600", ETag(TenantSettingsSection.Appearance)),
            TestContext.Current.CancellationToken));

        Assert.Equal("tenancy.appearance.brand_color_invalid", error.Code);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    [Fact]
    public async Task AppearanceWithoutUpdatePermissionIsForbidden()
    {
        var handler = new UpdateTenantAppearanceHandler(
            new InMemoryTenantRepository(_tenant), _unitOfWork,
            new OperatorContext(_tenant.Id, TenancyPermissions.SettingsRead),
            _audit, _outbox, new FixedClock(Now), new UpdateTenantAppearanceValidator(), _storage);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => handler.HandleAsync(
            Appearance("#1A7F5A", "#FF6600", ETag(TenantSettingsSection.Appearance)),
            TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, _unitOfWork.Commits);
    }

    // PUT /identity/logo: con el etag de identity no importa la versión (un cambio de región la subió).
    [Fact]
    public async Task SetLogoWithTheIdentityETagIgnoresTheAggregateVersion()
    {
        var identity = ETag(TenantSettingsSection.Identity);
        await RegionalHandler().HandleAsync(
            Regional(ETag(TenantSettingsSection.Regional), currency: "USD"),
            TestContext.Current.CancellationToken);
        var fileId = Guid.CreateVersion7();

        var settings = await SetLogoHandler().HandleAsync(
            new SetTenantLogoCommand(_tenant.Id, fileId, 0, "corr-2", ExpectedIdentityETag: identity),
            TestContext.Current.CancellationToken);

        Assert.Equal(fileId, settings.Logo!.FileId);
        Assert.NotEqual(identity, settings.SectionETags.Identity);
    }

    [Fact]
    public async Task SetLogoWithAStaleIdentityETagIsRejectedWithoutPublishing()
    {
        var stale = ETag(TenantSettingsSection.Identity);
        _tenant.UpdateIdentity("QCode Other", Now);
        _tenant.PullDomainEvents();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SetLogoHandler().HandleAsync(
            new SetTenantLogoCommand(_tenant.Id, Guid.CreateVersion7(), 0, "corr-1", ExpectedIdentityETag: stale),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Empty(_storage.Calls);
    }

    [Fact]
    public async Task RemoveLogoWithTheIdentityETag()
    {
        _tenant.SetLogo(Guid.CreateVersion7(), "tenants/x/media/y/original.png", Now);
        _tenant.PullDomainEvents();

        var settings = await RemoveLogoHandler().HandleAsync(
            new RemoveTenantLogoCommand(_tenant.Id, 0, "corr-1", ExpectedIdentityETag: ETag(TenantSettingsSection.Identity)),
            TestContext.Current.CancellationToken);

        Assert.Null(settings.Logo);
    }

    [Fact]
    public async Task RemoveLogoWithAStaleIdentityETagIsAConflict()
    {
        _tenant.SetLogo(Guid.CreateVersion7(), "tenants/x/media/y/original.png", Now);
        _tenant.PullDomainEvents();
        var stale = ETag(TenantSettingsSection.Identity);
        _tenant.UpdateIdentity("QCode Other", Now);
        _tenant.PullDomainEvents();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => RemoveLogoHandler().HandleAsync(
            new RemoveTenantLogoCommand(_tenant.Id, 0, "corr-1", ExpectedIdentityETag: stale),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Empty(_storage.Calls);
    }

    private string ETag(TenantSettingsSection section) => TenantSettingsSectionETags.Of(_tenant, section);

    private UpdateTenantRegionalSettingsCommand Regional(
        string etag, string country = "CO", string currency = "COP", string? language = null) =>
        new(_tenant.Id, country, "America/Bogota", "yyyy-MM-dd", currency, "1.234,56", language, etag, "corr-1");

    private UpdateTenantAppearanceCommand Appearance(string? brandColor, string? actionColor, string etag) =>
        new(_tenant.Id, brandColor, actionColor, etag, "corr-1");

    private SettingsUpdateExecutionContext Context() => new(_tenant.Id);

    private UpdateTenantAppearanceHandler AppearanceHandler() =>
        new(new InMemoryTenantRepository(_tenant), _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantAppearanceValidator(), _storage);

    private UpdateTenantIdentityHandler IdentityHandler() =>
        new(new InMemoryTenantRepository(_tenant), _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantIdentityValidator(), _storage);

    private UpdateTenantRegionalSettingsHandler RegionalHandler() =>
        new(new InMemoryTenantRepository(_tenant), _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantRegionalSettingsValidator(), _storage);

    private UpdateTenantCustomerRequirementsHandler CustomersHandler() =>
        new(new InMemoryTenantRepository(_tenant), _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantCustomerRequirementsValidator(), _storage);

    private SetTenantLogoHandler SetLogoHandler() =>
        new(new InMemoryTenantRepository(_tenant), _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            _storage, new SetTenantLogoValidator());

    private RemoveTenantLogoHandler RemoveLogoHandler() =>
        new(new InMemoryTenantRepository(_tenant), _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            _storage, new RemoveTenantLogoValidator());
}
