using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.TestWithholdings;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 901 §3.4 y §3.5: lo que hace un borrador cuando cambian los datos tributarios de su cliente.</summary>
public sealed class CustomerTaxDataApplierTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(2);

    private readonly RecordingQuotationAuditPublisher _audit = new();

    private static readonly QuotationBillingAccount Account = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    private static Quotation Draft(
        bool vatSurplus = false, decimal quantity = 1m, QuotationBillingAccount? account = null)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, AdvisorId, new DateOnly(2026, 12, 31),
            paymentMethod: null, notes: null, QuotationParties.Empty, account, "COP", vatSurplus,
            [RetefuenteCo], MunicipalContext.None, AdvisorId, Now);
        // 119.000 con el IVA del 19 % adentro.
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity, 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        return quotation;
    }

    private static StubQuotationCustomerLookup Customer(bool vatSurplus, bool unresolvable = false) =>
        new(new QuotationCustomerRef(
            ClientId, TenantId, "CUC-1", IsActive: true, "Cliente SAS", null, null, WithRetention: true, vatSurplus))
        {
            Unresolvable = unresolvable,
        };

    private CustomerTaxDataApplier Applier(
        StubQuotationRepository repository,
        StubQuotationCustomerLookup customerLookup,
        params WithholdingRate[] customerRates) =>
        new(
            repository, customerLookup, new StubQuotationWithholdingLookup().WithCustomer(ClientId, customerRates),
            new FixedTenantClock(Later), new StubTenantDirectory(), _audit);

    private static Task<bool> ApplyAsync(CustomerTaxDataApplier applier, Quotation quotation) =>
        applier.ApplyAsync(TenantId, quotation.Id, Later, TestContext.Current.CancellationToken);

    [Fact]
    public async Task ItRecordsOneHistoryEntryAndOneAudit()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(Applier(repository, Customer(vatSurplus: true), RetefuenteCo), quotation);

        Assert.True(changed);
        Assert.True(quotation.CustomerVatSurplus);
        var entry = Assert.Single(repository.HistoryEntries);
        Assert.Equal(QuotationHistoryEventType.Edited, entry.EventType);
        Assert.Null(entry.MemberId);
        Assert.Equal("Se actualizó con los datos tributarios vigentes del cliente: ahora tiene excedente de IVA.", entry.Details);
        Assert.Equal([CustomerTaxDataApplier.AuditAction], _audit.Actions);
    }

    [Fact]
    public async Task NothingChangedLeavesNoTrace()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);
        var version = quotation.Version;

        var changed = await ApplyAsync(Applier(repository, Customer(vatSurplus: false), RetefuenteCo), quotation);

        Assert.False(changed);
        Assert.Equal(version, quotation.Version);
        Assert.Empty(repository.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }

    [Fact]
    public async Task ASentQuotationDoesNotReadTheCustomer()
    {
        var quotation = Draft(account: Account);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        var customerLookup = Customer(vatSurplus: true);

        var changed = await ApplyAsync(
            Applier(new StubQuotationRepository(quotation), customerLookup, RetefuenteCo), quotation);

        Assert.False(changed);
        Assert.Equal(0, customerLookup.FindCalls);
    }

    [Fact]
    public async Task AMissingCustomerChangesNothing()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(
            Applier(repository, Customer(vatSurplus: true, unresolvable: true), RetefuenteCo), quotation);

        Assert.False(changed);
        Assert.False(quotation.CustomerVatSurplus);
        Assert.Empty(repository.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }

    [Fact]
    public async Task ItUsesTheClientOfTheQuotation()
    {
        var quotation = Draft();
        var customerLookup = Customer(vatSurplus: false);
        var rate = Rate("ReteIVA 15 %", "ReteIVA", 15m);

        var changed = await ApplyAsync(
            Applier(new StubQuotationRepository(quotation), customerLookup, rate), quotation);

        Assert.True(changed);
        Assert.Equal(ClientId, customerLookup.LastFoundClientId);
        Assert.Equal([rate], quotation.CustomerWithholdings.Select(row => row.Rate));
    }

    [Fact]
    public async Task AnAmountThatDoesNotFitThrowsBeforeRecording()
    {
        // Con excedente el total (sin IVA) cabe; al quitarlo, el IVA lo pasa del máximo.
        var quotation = Draft(vatSurplus: true, quantity: 9_000_000m);
        var repository = new StubQuotationRepository(quotation);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => ApplyAsync(Applier(repository, Customer(vatSurplus: false), RetefuenteCo), quotation));

        Assert.Equal("quotation.quotation.total_too_large", error.Code);
        Assert.Empty(repository.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }
}
