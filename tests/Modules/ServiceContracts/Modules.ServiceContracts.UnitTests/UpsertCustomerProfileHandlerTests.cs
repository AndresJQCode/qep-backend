using BuildingBlocks.Application;
using Modules.ServiceContracts.Application;
using Modules.ServiceContracts.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.ServiceContracts.UnitTests;

/// <summary>
/// <see cref="UpsertCustomerProfileHandler"/> con puertos dobles. La guarda del cliente inactivo es una decisión del handler (tarjeta 587:
/// bajo el candado se exige que esté activo, y sin la guarda el 422 diría que el cliente no existe), así que se prueba sin host ni base.
/// La carrera real contra la fusión no se prueba en ServiceContracts: el candado es el de <c>CustomerReferenceLock.Protocol</c> y lo cubren
/// <c>CustomerReferenceLockTests</c> y las carreras de los otros módulos con la fusión real por HTTP.
/// </summary>
public sealed class UpsertCustomerProfileHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid CustomerId = Guid.CreateVersion7();
    private static readonly Guid AssigneeId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnInactiveCustomerWithoutProfileIsRejectedAndNothingIsSaved()
    {
        var profiles = new FakeProfiles();
        var unitOfWork = new FakeUnitOfWork();
        var audit = new FakeAudit();
        var handler = HandlerFor(isActive: false, profiles, unitOfWork, audit);

        var failure = await Assert.ThrowsAsync<ServiceContractsDomainException>(
            () => handler.HandleAsync(new UpsertCustomerProfileCommand(TenantId, CustomerId, "WhatsApp", AssigneeId), Ct));

        Assert.Equal("billing.customer.inactive", failure.Code);
        Assert.Empty(profiles.Added);
        Assert.Equal(0, audit.Published);
        Assert.Equal(0, unitOfWork.Saves);
    }

    [Fact]
    public async Task AnActiveCustomerWithoutProfileGetsItCreated()
    {
        var profiles = new FakeProfiles();
        var unitOfWork = new FakeUnitOfWork();
        var audit = new FakeAudit();
        var handler = HandlerFor(isActive: true, profiles, unitOfWork, audit);

        var created = await handler.HandleAsync(new UpsertCustomerProfileCommand(TenantId, CustomerId, "WhatsApp", AssigneeId), Ct);

        Assert.Equal(CustomerId, created.CustomerId);
        Assert.Single(profiles.Added);
        Assert.Equal(1, audit.Published);
        Assert.Equal(1, unitOfWork.Saves);
    }

    private static UpsertCustomerProfileHandler HandlerFor(bool isActive, FakeProfiles profiles, FakeUnitOfWork unitOfWork, FakeAudit audit) =>
        new(
            new FakeExecutionContext(),
            new FakeTenantModules(),
            new FakeCustomers(new ServiceContractsCustomerRef(CustomerId, "Panadería La Esquina", "+573001234567", "pan@example.com", isActive)),
            new FakeMembers(),
            profiles,
            unitOfWork,
            audit,
            new FakeClock(),
            new UpsertCustomerProfileValidator());

    private sealed class FakeExecutionContext : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.CreateVersion7();

        public TenantId TenantId { get; } = new(UpsertCustomerProfileHandlerTests.TenantId);

        public bool HasPermission(string permission) => permission == ServiceContractsPermissions.Manage;
    }

    // Sin tenant simulado (FindAsync en null): el guardia del módulo no bloquea.
    private sealed class FakeTenantModules : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult<TenantModuleSet?>(null);
    }

    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeCustomers(ServiceContractsCustomerRef customer) : IServiceContractsCustomerLookup
    {
        public Task<ServiceContractsCustomerRef?> FindAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            Task.FromResult<ServiceContractsCustomerRef?>(customer.Id == customerId ? customer : null);

        public Task<IReadOnlyList<ServiceContractsCustomerRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> customerIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> SearchIdsAsync(Guid tenantId, string term, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ServiceContractsCustomerRef>> FindByIdentificationAsync(
            Guid tenantId, string identificationType, string identificationNumber, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ServiceContractsCustomerRef>> FindByPhoneE164Async(
            Guid tenantId, string phoneE164, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ServiceContractsCustomerRef>> FindByEmailAsync(
            Guid tenantId, string email, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeMembers : IServiceContractsMemberDirectory
    {
        public Task<IReadOnlyList<ServiceContractsMemberRef>> FindAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
        {
            IReadOnlyList<ServiceContractsMemberRef> found = [new(AssigneeId, "Ana Admin", "ana@example.com", IsActive: true, CanManage: true)];
            return Task.FromResult(found);
        }

        public Task<IReadOnlyList<ServiceContractsMemberRef>> ListManagersAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ServiceContractsMemberRef?> FindManagerByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProfiles : ICustomerBillingProfileRepository
    {
        public List<CustomerBillingProfile> Added { get; } = [];

        public Task<CustomerBillingProfile?> FindAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            Task.FromResult<CustomerBillingProfile?>(null);

        public Task<IReadOnlyList<CustomerBillingProfile>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerBillingProfile>> ListByCustomersAsync(
            Guid tenantId, IReadOnlyCollection<Guid> customerIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(CustomerBillingProfile profile) => Added.Add(profile);
    }

    private sealed class FakeUnitOfWork : IServiceContractsUnitOfWork
    {
        public int Saves { get; private set; }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.CompletedTask;
        }

        public Task<IServiceContractsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public Task<T> RunBatchItemAsync<T>(Func<Task<T>> item, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeAudit : IServiceContractsAuditPublisher
    {
        public int Published { get; private set; }

        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceType, string resourceId, string outcome,
            IReadOnlyCollection<string> changedFields, DateTimeOffset occurredAt) => Published++;
    }
}
