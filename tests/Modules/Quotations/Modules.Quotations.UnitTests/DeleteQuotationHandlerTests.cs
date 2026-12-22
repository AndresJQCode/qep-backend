using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Eliminar una cotización (tarjeta 604, spec 2026-12-22 §2.2): el orden de las guardas, el 409 que gana sobre el 412 y lo que
/// deja un borrado bueno —un solo guardado, la auditoría atómica y el evento para Pipeline—.
/// </summary>
public sealed class DeleteQuotationHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly QuotationBillingAccount BillingAccount = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    [Fact]
    public async Task DeletingADraftRecordsTheAuditAndPublishesTheEvent()
    {
        var harness = NewHandler();
        var quotation = harness.Repository.Quotation;

        var deleted = await harness.Handler.HandleAsync(
            new DeleteQuotationCommand(TenantId, quotation.Id.Value, quotation.Version), TestContext.Current.CancellationToken);

        Assert.True(deleted);
        Assert.Equal(Now, quotation.DeletedAt);
        Assert.Equal(1, harness.UnitOfWork.Saves);
        var entry = Assert.Single(harness.Audit.Entries);
        Assert.Equal(
            (TenantId, SubjectId, "quotation.quotation.deleted", quotation.Id.Value.ToString(), Now),
            (entry.TenantId, entry.ActorId, entry.Action, entry.ResourceId, entry.OccurredAt));
        Assert.Equal("quotation.quotation.deleted", DeleteQuotationHandler.AuditAction);
        Assert.Equal(quotation.Id.Value, Assert.Single(harness.Lifecycle.Deleted));
    }

    [Fact]
    public async Task ADraftWithAnOrderIsNotDeletable()
    {
        var quotation = NewQuotation();
        var harness = NewHandler(quotation, orders: [OrderOf(quotation)]);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => harness.Handler.HandleAsync(
            new DeleteQuotationCommand(TenantId, quotation.Id.Value, quotation.Version), TestContext.Current.CancellationToken));

        Assert.Equal("quotations.quotation.not_deletable", error.Code);
        Assert.Equal("quotations.quotation.not_deletable", DeleteQuotationHandler.NotDeletableCode);
        AssertNothingHappened(harness, quotation);
    }

    [Fact]
    public async Task AStaleVersionIsAConcurrencyConflict()
    {
        var harness = NewHandler();
        var quotation = harness.Repository.Quotation;

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => harness.Handler.HandleAsync(
            new DeleteQuotationCommand(TenantId, quotation.Id.Value, quotation.Version - 1), TestContext.Current.CancellationToken));

        Assert.Equal("concurrency.conflict", error.Code);
        AssertNothingHappened(harness, quotation);
    }

    [Fact]
    public async Task ASentQuotationWithAStaleVersionIsNotDeletable()
    {
        var quotation = NewQuotation();
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        var harness = NewHandler(quotation);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => harness.Handler.HandleAsync(
            new DeleteQuotationCommand(TenantId, quotation.Id.Value, quotation.Version - 1), TestContext.Current.CancellationToken));

        Assert.Equal("quotations.quotation.not_deletable", error.Code);
        Assert.Null(quotation.DeletedAt);
        Assert.Equal(0, harness.UnitOfWork.Saves);
    }

    private static void AssertNothingHappened(Harness harness, Quotation quotation)
    {
        Assert.Null(quotation.DeletedAt);
        Assert.Equal(0, harness.UnitOfWork.Saves);
        Assert.Empty(harness.Audit.Entries);
        Assert.Empty(harness.Lifecycle.Deleted);
    }

    private static Quotation NewQuotation(QuotationId? id = null)
    {
        var quotation = Quotation.Create(
            id ?? QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, AdvisorId, new DateOnly(2027, 1, 31),
            paymentMethod: "Transferencia bancaria", notes: null, QuotationParties.Empty, BillingAccount, "COP",
            customerVatSurplus: false, [], MunicipalContext.None, AdvisorId, Now);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 119_000m, 0m, 19, AdvisorId, Now);
        return quotation;
    }

    // El pedido que salió de la cotización, sobre una copia con su mismo id que sí se convirtió: la guardada sigue en Draft.
    private static Order OrderOf(Quotation draft)
    {
        var converted = NewQuotation(draft.Id);
        converted.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        converted.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);
        return Order.FromQuotation(
            OrderId.New(), TenantId, "PED-2026-0001", converted, null, AdvisorId, [], Now.AddHours(1),
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
    }

    private static Harness NewHandler(Quotation? quotation = null, Order[]? orders = null)
    {
        var repository = new StubQuotationRepository(quotation ?? NewQuotation());
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditRecorder();
        var lifecycle = new RecordingQuotationLifecycleEventPublisher();
        var handler = new DeleteQuotationHandler(
            repository,
            new StubOrderListRepository(orders ?? []),
            unitOfWork,
            audit,
            lifecycle,
            new StubMembershipDirectory(AdvisorId.Value),
            FixedTenantModules.Simulated,
            new StubExecutionContext(SubjectId, TenantId),
            new FixedClock(Now));
        return new Harness(handler, repository, unitOfWork, audit, lifecycle);
    }

    private sealed record Harness(
        DeleteQuotationHandler Handler,
        StubQuotationRepository Repository,
        TokenAwareQuotationsUnitOfWork UnitOfWork,
        RecordingQuotationAuditRecorder Audit,
        RecordingQuotationLifecycleEventPublisher Lifecycle);
}
