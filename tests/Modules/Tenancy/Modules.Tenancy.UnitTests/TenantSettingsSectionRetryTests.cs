using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>
/// Revisión I-1 (spec 2026-11-30): el token <c>Version</c> de EF frena el commit cuando otra escritura (otra
/// sección, suspender, reactivar) ganó entre la carga y el commit. Si el etag de esta sección sigue vigente, la
/// escritura se reaplica sobre el tenant recargado en vez de responder 412; si cambió, es un 412 legítimo.
/// </summary>
public sealed class TenantSettingsSectionRetryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TenantId Id = new(Guid.Parse("01900000-0000-7000-8000-0000000000bb"));
    private static readonly MembershipId Owner = new(Guid.Parse("01900000-0000-7000-8000-0000000000cc"));

    private readonly List<string> _steps = [];
    private readonly StoredTenantRepository _repository = new(() => Tenant.Create(
        Id, "qcode-demo", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd", Owner, Now));
    private readonly RecordingTenancyUnitOfWork _unitOfWork;
    private readonly RecordingAuditRecorder _audit = new();
    private readonly RecordingOutboxWriter _outbox = new();

    public TenantSettingsSectionRetryTests()
    {
        _unitOfWork = new RecordingTenancyUnitOfWork(_steps)
        {
            // La base descarta la auditoría y el outbox de la transacción que no commiteó.
            OnDiscard = () =>
            {
                _audit.Entries.Clear();
                _audit.Actions.Clear();
                _outbox.Events.Clear();
            },
        };
    }

    [Fact]
    public async Task AWriteToAnotherSectionThatWonTheCommitIsRetriedAndBothChangesStay()
    {
        var identity = await CurrentETagAsync(TenantSettingsSection.Identity);
        _unitOfWork.ConcurrencyFailures = 1;
        _unitOfWork.BeforeConcurrencyFailure = () => _repository.Committed.Add(
            tenant => tenant.UpdateRegional("CO", "America/Bogota", "yyyy-MM-dd", "USD", "1.234,56", null, Now));

        var settings = await IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(Id, "QCode Enterprise", identity, "corr-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal("QCode Enterprise", settings.DisplayName);
        Assert.Equal("USD", settings.DefaultCurrency);
        Assert.Equal(1, _unitOfWork.Commits);
        Assert.Equal(1, _unitOfWork.Discards);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(["displayName"], entry.ChangedFields);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(_outbox.Events));
        Assert.Equal(["displayName"], domainEvent.ChangedFields);
    }

    [Fact]
    public async Task SuspendingAndReactivatingInTheWindowIsRetried()
    {
        var customers = await CurrentETagAsync(TenantSettingsSection.Customers);
        _unitOfWork.ConcurrencyFailures = 1;
        _unitOfWork.BeforeConcurrencyFailure = () => _repository.Committed.Add(tenant =>
        {
            tenant.Suspend(ChangeReason.Nonpayment, Now);
            tenant.Reactivate(ChangeReason.Contract, Now);
        });

        var settings = await CustomersHandler().HandleAsync(
            new UpdateTenantCustomerRequirementsCommand(Id, "OnCustomerSave", null, customers, "corr-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal("OnCustomerSave", settings.PersonTypeRequirement);
        Assert.Equal(1, _unitOfWork.Commits);
    }

    // La misma sección: quien ganó movió el etag de ésta, así que el 412 es legítimo y no se reaplica.
    [Fact]
    public async Task AWriteToTheSameSectionThatWonTheCommitIsAConflict()
    {
        var regional = await CurrentETagAsync(TenantSettingsSection.Regional);
        _unitOfWork.ConcurrencyFailures = 1;
        _unitOfWork.BeforeConcurrencyFailure = () => _repository.Committed.Add(
            tenant => tenant.UpdateRegional("CO", "America/Bogota", "yyyy-MM-dd", "EUR", "1.234,56", null, Now));

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => RegionalHandler().HandleAsync(
            new UpdateTenantRegionalSettingsCommand(
                Id, "CO", "America/Bogota", "yyyy-MM-dd", "USD", "1.234,56", null, regional, "corr-1"),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(0, _unitOfWork.Commits);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_outbox.Events);
    }

    // Acotado: tras el último intento el choque sale como 412, igual que hoy.
    [Fact]
    public async Task TheRetryIsBounded()
    {
        var identity = await CurrentETagAsync(TenantSettingsSection.Identity);
        _unitOfWork.ConcurrencyFailures = int.MaxValue;

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => IdentityHandler().HandleAsync(
            new UpdateTenantIdentityCommand(Id, "QCode Enterprise", identity, "corr-1"),
            TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal(0, _unitOfWork.Commits);
        // Tres intentos (dos reintentos): tres lecturas más la de CurrentETagAsync, dos descartes.
        Assert.Equal(2, _unitOfWork.Discards);
        Assert.Equal(4, _repository.Reads);
    }

    private async Task<string> CurrentETagAsync(TenantSettingsSection section)
    {
        var tenant = await _repository.GetAsync(Id, TestContext.Current.CancellationToken);
        return TenantSettingsSectionETags.Of(tenant!, section);
    }

    private static SettingsUpdateExecutionContext Context() => new(Id);

    private UpdateTenantIdentityHandler IdentityHandler() =>
        new(_repository, _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantIdentityValidator(), new RecordingTenantLogoStorage(_steps));

    private UpdateTenantRegionalSettingsHandler RegionalHandler() =>
        new(_repository, _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantRegionalSettingsValidator(), new RecordingTenantLogoStorage(_steps));

    private UpdateTenantCustomerRequirementsHandler CustomersHandler() =>
        new(_repository, _unitOfWork, Context(), _audit, _outbox, new FixedClock(Now),
            new UpdateTenantCustomerRequirementsValidator(), new RecordingTenantLogoStorage(_steps));
}
