using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El alta sin sesión de una integración (spec 2026-10-29 §8.3): lo que hace con el consecutivo, la clave externa y lo
/// pendiente. Contra Postgres lo prueba la suite de integración.
/// </summary>
public sealed class ExternalQuotationServiceTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid AdvisorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
    private const string Key = "ai:job-1:call-1";

    private static Quotation Saved(string number, string? externalKey = null)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, number, ClientId, new MemberId(AdvisorId), null, null, null, QuotationParties.Empty,
            null, "COP", false, [], MunicipalContext.None, new MemberId(AdvisorId), Now);
        if (externalKey is not null)
        {
            quotation.AssignExternalKey(externalKey);
        }

        return quotation;
    }

    private static ExternalQuotationDraft Draft() =>
        new(TenantId, ClientId, AdvisorId, new QuotationBillingAccountRequest(CompanyId, "Banco", "001", "COP"), [], null, Key);

    private sealed class Harness
    {
        public StubQuotationRepository Repository { get; } = new(Saved("QUO-2026-0099"));

        public RecordingUnitOfWork UnitOfWork { get; } = new();

        public RecordingQuotationAuditPublisher Audit { get; } = new();

        public SequentialQuotationNumberGenerator Numbers { get; } = new();

        public Task<ExternalQuotationResult> CreateAsync()
        {
            var settings = new FixedQuotationSettingsStore();
            var drafts = new QuotationDraftBuilder(
                new StubQuotationCustomerLookup(new QuotationCustomerRef(
                    ClientId, TenantId, "CUC-1", true, "Ferretería El Tornillo", null, null, false, false)),
                new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>
                {
                    [CompanyId] = new(
                        CompanyId, "Mi empresa", "900123456", "NIT", "CO", true, null, null,
                        [new QuotationCompanyAccountRef("Banco", "001", "COP")]),
                }),
                new StubQuotationProductPricingLookup(),
                settings,
                new FixedTenantPriceRounding(),
                new ShippingResolver(new StubCarrierRepository(), new StubQuotationTaxRateLookup(null), settings),
                new FixedTenantDefaultCurrency(),
                new StubQuotationWithholdingLookup(),
                new StubQuotationGeographyLookup(new Dictionary<Guid, string>()));
            var service = new ExternalQuotationService(
                Repository, UnitOfWork, Audit, drafts, Numbers, new DefaultNumberingFormats(), new StubTenantDirectory(),
                new FixedTenantClock(Now), new CreateQuotationValidator());
            return service.CreateDraftAsync(Draft(), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ADraftIsSavedOnceWithItsKeyHistoryAndAudit()
    {
        var harness = new Harness();

        var result = await harness.CreateAsync();

        var quotation = Assert.Single(harness.Repository.Added);
        Assert.Equal(
            (quotation.Id.Value, "QUO-2026-0001", AdvisorId, false),
            (result.QuotationId, result.QuotationNumber, result.AdvisorMembershipId, result.AlreadyExisted));
        Assert.Equal((Key, 1, 0), (quotation.ExternalKey, harness.UnitOfWork.Saves, harness.UnitOfWork.Discards));
        Assert.Equal(QuotationHistoryEventType.Created, Assert.Single(harness.Repository.HistoryEntries).EventType);
        Assert.Equal(["quotation.quotation.created"], harness.Audit.Actions);
    }

    [Fact]
    public async Task TheSameKeyReturnsTheSavedQuotationWithoutSpendingANumber()
    {
        var harness = new Harness();
        var saved = Saved("QUO-2026-0007", Key);
        harness.Repository.Stored.Add(saved);

        var result = await harness.CreateAsync();

        Assert.Equal((saved.Id.Value, "QUO-2026-0007", true), (result.QuotationId, result.QuotationNumber, result.AlreadyExisted));
        Assert.Equal((0, 0), (harness.UnitOfWork.Saves, harness.Numbers.Calls));
    }

    [Fact]
    public async Task LosingTheKeyRaceDiscardsAndReturnsTheWinner()
    {
        var harness = new Harness();
        var winner = Saved("QUO-2026-0008", Key);
        harness.UnitOfWork.OnSave = () =>
        {
            harness.Repository.Stored.Add(winner);
            throw new QuotationsDomainException(ExternalQuotationErrors.ExternalKeyTaken, "Otra llamada guardó primero.");
        };

        var result = await harness.CreateAsync();

        Assert.Equal((winner.Id.Value, true), (result.QuotationId, result.AlreadyExisted));
        Assert.True(harness.UnitOfWork.Discards > 0);
    }

    [Fact]
    public async Task AFailureWhileSavingDiscardsWhatWasPending()
    {
        var harness = new Harness();
        harness.UnitOfWork.OnSave = () => throw new TimeoutException("La base no respondió.");

        await Assert.ThrowsAsync<TimeoutException>(harness.CreateAsync);

        Assert.True(harness.UnitOfWork.Discards > 0);
    }

    private sealed class RecordingUnitOfWork : IQuotationsUnitOfWork
    {
        public Action? OnSave { get; set; }

        public int Saves { get; private set; }

        public int Discards { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            OnSave?.Invoke();
            Saves++;
            return Task.FromResult(1);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IQuotationsTransaction>(new NoOpQuotationsTransaction());

        public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void DiscardPendingChanges() => Discards++;
    }
}
