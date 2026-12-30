using BuildingBlocks.Application;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Customers.UnitTests;

/// <summary>Dobles de los casos de uso de escritura de clientes (alta, edición, aprovisionamiento), compartidos por
/// <c>CustomerProvisioningTests</c> y <c>CustomerWriteHandlersTests</c>. Viven anidados en una clase estática, y no como
/// tipos sueltos del namespace, para no tapar a los homónimos de <c>EngagementTestBed</c> (su <c>FixedClock</c> tiene otra
/// fecha) en los archivos que lo importan con <c>using static</c>.</summary>
internal static class CustomerWriteDoubles
{
    public static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    public static readonly DateTimeOffset Now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);
    public static readonly Guid CityId = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
    public static readonly Guid ValleCityId = Guid.Parse("01900000-0000-7000-8000-0000000000c3");
    public static readonly ClientClassification Classification =
        ClientClassification.Create(ClientClassificationId.New(), Tenant, "Mediano", "CLI", Now);

    public sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    /// <summary>El tenant que lee <see cref="CustomerPersonTypeRequirement"/>: sólo <see cref="Regional"/> responde; por
    /// defecto es colombiano y sin requisito (<c>Never</c>), que es lo que las pruebas anteriores al spec 2026-10-26 suponen.</summary>
    public sealed class TenantDirectory : ITenantDirectory
    {
        public TenantRegionalSettings? Regional { get; init; } = new("America/Bogota", "dd/MM/yyyy", "COP", "1.234,56");

        public static TenantDirectory With(string country, PersonTypeRequirement requirement) =>
            new() { Regional = new("America/Bogota", "dd/MM/yyyy", "COP", "1.234,56", country, requirement) };

        public static TenantDirectory WithPolicy(CustomerFieldPolicy policy) =>
            new() { Regional = new("America/Bogota", "dd/MM/yyyy", "COP", "1.234,56", CustomerFieldPolicy: policy) };

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Regional);

        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    public sealed class PlusNormalizer : IPhoneNumberNormalizer
    {
        public string? ToE164(string? phone, string country) =>
            phone is null ? null : "+57" + new string(phone.Where(char.IsDigit).ToArray());

        public bool IsKnownRegion(string regionCode) => regionCode == "CO";

        public string? RegionOf(string? e164) => null;
    }

    public sealed class RecordingAudit : ICustomersAuditPublisher
    {
        public List<(Guid Tenant, Guid Actor, string Action, string ResourceId, string Outcome, string? Source)> Human { get; } = [];

        public List<(Guid Tenant, string Action, string ResourceId, string Outcome)> ByIntegration { get; } = [];

        public List<(Guid Tenant, string Action, string ResourceId, string Outcome)> BySystem { get; } = [];

        /// <summary>Lo que se audita con foto (<c>changedFields</c>): el borrado de clientes.</summary>
        public List<(Guid Tenant, Guid Actor, string Action, string ResourceId, string Outcome, IReadOnlyCollection<string> ChangedFields)> Detailed { get; } = [];

        public void Publish(Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt, string? source = null) =>
            Human.Add((tenantId, actorId, action, resourceId, outcome, source));

        public void PublishWithChangedFields(Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt, IReadOnlyCollection<string> changedFields) =>
            Detailed.Add((tenantId, actorId, action, resourceId, outcome, changedFields));

        public void PublishByIntegration(Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
            ByIntegration.Add((tenantId, action, resourceId, outcome));

        public void PublishBySystem(Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt, string? source = null) =>
            BySystem.Add((tenantId, action, resourceId, outcome));
    }

    /// <summary>La unidad de trabajo que anota en <paramref name="calls"/> cuándo abre, guarda y confirma: el borrado masivo
    /// prueba el orden de sus pasos dentro de la transacción.</summary>
    public sealed class RecordingUnitOfWork(List<string> calls) : ICustomersUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            calls.Add("save");
            return Task.FromResult(1);
        }

        public Task<ICustomersTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            calls.Add("begin");
            return Task.FromResult<ICustomersTransaction>(new RecordingTransaction(calls));
        }
    }

    public sealed class RecordingTransaction(List<string> calls) : ICustomersTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            calls.Add("commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Las referencias de otros módulos del borrado: bloqueos, conteos y claves de R2 los fija la prueba.</summary>
    public sealed class DeletionReferences(List<string> calls) : ICustomerDeletionReferences
    {
        public Dictionary<Guid, IReadOnlyList<string>> Blockers { get; } = [];

        public Dictionary<Guid, CustomerDeletionCounts> Counts { get; } = [];

        public Dictionary<Guid, IReadOnlyList<string>> StorageKeys { get; } = [];

        public List<Guid> Locked { get; } = [];

        public List<Guid> Removed { get; } = [];

        public Task LockAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            calls.Add("lock");
            Locked.AddRange(ids);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> FindBlockersAsync(
            Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            calls.Add("find-blockers");
            return Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>(
                Blockers.Where(pair => ids.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));
        }

        public Task<CustomerDeletionOutcome> RemoveAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            calls.Add("remove");
            Removed.AddRange(ids);
            return Task.FromResult(new CustomerDeletionOutcome(
                ids.ToDictionary(id => id, id => Counts.GetValueOrDefault(id) ?? new CustomerDeletionCounts(0, 0, 0, 0, 0)),
                StorageKeys.Where(pair => ids.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
    }

    /// <summary>El almacén de Customers del borrado: sólo encuentra a <see cref="Customers"/> del tenant y sin fusionar.</summary>
    public sealed class DeletionStore(List<string> calls) : ICustomerDeletionStore
    {
        public List<Customer> Customers { get; } = [];

        public Dictionary<Guid, int> MergedCounts { get; } = [];

        /// <summary>Cuántos consentimientos tiene cada cliente; el que no está, ninguno (como el adaptador).</summary>
        public Dictionary<Guid, int> ConsentCounts { get; } = [];

        public List<(Guid CustomerId, string Name, string? PhoneE164)> Snapshots { get; } = [];

        public List<Guid> Deleted { get; } = [];

        public Task<IReadOnlyList<Customer>> FindDeletableAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            calls.Add("find-deletable");
            return Task.FromResult<IReadOnlyList<Customer>>(Customers
                .Where(customer => customer.TenantId == tenantId && !customer.IsMerged && ids.Contains(customer.Id.Value))
                .ToArray());
        }

        public List<Guid> RowsLocked { get; } = [];

        public Task LockRowsAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            calls.Add("lock-rows");
            RowsLocked.AddRange(ids);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<Guid, int>> SnapshotConsentsAsync(
            Guid tenantId, IReadOnlyCollection<(Guid CustomerId, string Name, string? PhoneE164)> customers, CancellationToken cancellationToken)
        {
            calls.Add("snapshot-consents");
            Snapshots.AddRange(customers);
            return Task.FromResult<IReadOnlyDictionary<Guid, int>>(ConsentCounts
                .Where(pair => customers.Any(customer => customer.CustomerId == pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value));
        }

        public Task<IReadOnlyDictionary<Guid, int>> DeleteAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            calls.Add("delete");
            Deleted.AddRange(ids);
            return Task.FromResult<IReadOnlyDictionary<Guid, int>>(ids.ToDictionary(id => id, id => MergedCounts.GetValueOrDefault(id)));
        }
    }

    /// <summary>Anota cada llamada tal cual, sin filtrar: quien decide no avisar sin claves es el handler.</summary>
    public sealed class RecordingMediaRelease : ICustomerMediaReleasePublisher
    {
        public List<(Guid Tenant, Guid CustomerId, IReadOnlyCollection<string> StorageKeys)> Released { get; } = [];

        public void Publish(Guid tenantId, Guid customerId, IReadOnlyCollection<string> storageKeys, DateTimeOffset occurredAt) =>
            Released.Add((tenantId, customerId, storageKeys));
    }

    public sealed class UnitOfWork(Exception? failure = null) : ICustomersUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) =>
            failure is null ? Task.FromResult(1) : Task.FromException<int>(failure);

        public Task<ICustomersTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ICustomersTransaction>(NoTransaction.Instance);
    }

    /// <summary>La transacción que no hace nada: estas pruebas no ejercen la atomicidad, que prueba
    /// <c>CustomerMergeStoreTests</c> contra la base.</summary>
    public sealed class NoTransaction : ICustomersTransaction
    {
        public static readonly NoTransaction Instance = new();

        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public sealed class Classifications(List<string> calls) : IClientClassificationRepository
    {
        public Task<ClientClassification?> FindAsync(Guid tenantId, ClientClassificationId classificationId, CancellationToken cancellationToken)
        {
            calls.Add("classification");
            return Task.FromResult<ClientClassification?>(
                tenantId == Tenant && classificationId == Classification.Id ? Classification : null);
        }

        public Task<IReadOnlyList<ClientClassification>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ClientClassification>> ListByIdsAsync(Guid tenantId, IReadOnlyCollection<ClientClassificationId> classificationIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ClientClassification?> FindByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(ClientClassification classification) => throw new NotSupportedException();

        public void Remove(ClientClassification classification) => throw new NotSupportedException();
    }

    /// <summary>El catálogo de impuestos que ven los handlers de cliente: sólo responde por las tasas que la prueba carga.</summary>
    public sealed class TaxRates(params CustomerTaxRateRef[] rates) : ICustomerTaxRateLookup
    {
        public Task<IReadOnlyDictionary<Guid, CustomerTaxRateRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taxRateIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CustomerTaxRateRef>>(
                rates.Where(rate => taxRateIds.Contains(rate.Id)).ToDictionary(rate => rate.Id));

        public Task<IReadOnlyList<CustomerTaxRateRef>> ListWithholdingAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CustomerTaxRateRef>>([.. rates.Where(rate => rate.IsActive && rate.Withholds)]);
    }

    public sealed class Geography(List<string> calls, params CustomerRegionRef[] regions) : ICustomerGeographyLookup
    {
        /// <summary>Cada llamada a <c>FindRegionsAsync</c> con los ids que pidió: sirve para contar consultas.</summary>
        public List<IReadOnlyCollection<Guid>> RegionCalls { get; } = [];

        public Task<CustomerCityRef?> FindCityAsync(Guid cityId, CancellationToken cancellationToken)
        {
            calls.Add("city");
            return Task.FromResult<CustomerCityRef?>(
                cityId == CityId
                    ? new CustomerCityRef(CityId, "08001", "Barranquilla", Guid.NewGuid(), "08", "Atlántico")
                    : cityId == ValleCityId
                        ? new CustomerCityRef(ValleCityId, "76001", "Cali", Guid.NewGuid(), "76", "Valle del Cauca")
                        : null);
        }

        public Task<IReadOnlyDictionary<Guid, CustomerRegionRef>> FindRegionsAsync(
            IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken)
        {
            RegionCalls.Add(regionIds);
            return Task.FromResult<IReadOnlyDictionary<Guid, CustomerRegionRef>>(
                regions.Where(region => regionIds.Contains(region.Id)).ToDictionary(region => region.Id));
        }

        // Como Geography.CountryCatalogs: sólo Colombia y España tienen catálogo de regiones.
        public bool HasRegionCatalog(string country) => country.Trim().ToUpperInvariant() is "CO" or "ES";

        // Sin ciudades que resolver (clientes de afuera) devuelve vacio; con una ciudad conocida, la de FindCityAsync.
        public Task<IReadOnlyDictionary<Guid, CustomerCityRef>> FindCitiesAsync(IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CustomerCityRef>>(
                cityIds.Contains(CityId)
                    ? new Dictionary<Guid, CustomerCityRef>
                    {
                        [CityId] = new(CityId, "08001", "Barranquilla", Guid.NewGuid(), "08", "Atlántico")
                    }
                    : new Dictionary<Guid, CustomerCityRef>());

        public Task<CustomerCityRef?> FindCityByNameAsync(string departmentName, string cityName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentDto>> ListDepartmentsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentWithCitiesDto>> ListDepartmentsWithCitiesAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> ListCityIdsByDepartmentsAsync(IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    public sealed class Cucs(List<string> calls) : ICucGenerator
    {
        public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            calls.Add("cuc");
            return Task.FromResult(7L);
        }

        public Task<long> NextBatchAsync(Guid tenantId, int count, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    public sealed class FakeCustomerRepository : ICustomerRepository
    {
        public List<Customer> Added { get; } = [];

        public Customer? Existing { get; init; }

        /// <summary>Otros clientes que <see cref="FindAsync"/> encuentra (el que un PUT edita, distinto del dueño del documento).</summary>
        public List<Customer> Known { get; } = [];

        /// <summary>Cuántas veces se pidió el dueño de un documento: un guardado que sale bien no debería pedirlo nunca.</summary>
        public int IdentificationLookups { get; private set; }

        public Task<IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId>> FindExistingIdentificationsAsync(
            Guid tenantId, IReadOnlyCollection<(IdentificationType Type, string Number)> identifications, CancellationToken cancellationToken)
        {
            IdentificationLookups++;
            // Sólo lo que la prueba entregó (Existing y Known); el primero que ocupa un par es su dueño, y Existing va primero.
            var owners = new Dictionary<(IdentificationType Type, string Number), CustomerId>();
            foreach (var item in Known.Prepend(Existing).OfType<Customer>().Where(item => item.TenantId == tenantId && item.MergedIntoId is null))
            {
                if (item is { IdentificationType: { } type, IdentificationNumber: { } number } && identifications.Contains((type, number)))
                {
                    owners.TryAdd((type, number), item.Id);
                }
            }

            return Task.FromResult<IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId>>(owners);
        }

        /// <summary>El orden en que se tocó el repositorio (<c>find:id</c>, <c>lock</c>): lo que importa en el vínculo es que el
        /// bloqueo vaya antes de leer a nadie.</summary>
        public List<string> Log { get; } = [];

        /// <summary>Los ids de cada <see cref="LockForCompanyLinkAsync"/>.</summary>
        public List<IReadOnlyCollection<Guid>> LockCalls { get; } = [];

        public Task<Customer?> FindAsync(Guid tenantId, CustomerId customerId, CancellationToken cancellationToken)
        {
            Log.Add("find:" + customerId.Value);
            return Task.FromResult(
                Existing is not null && Existing.TenantId == tenantId && Existing.Id == customerId
                    ? Existing
                    : Known.SingleOrDefault(item => item.TenantId == tenantId && item.Id == customerId));
        }

        /// <summary>Los (ids, empresas) de cada <see cref="LockForMergeAsync"/>.</summary>
        public List<(IReadOnlyCollection<Guid> Ids, IReadOnlyCollection<Guid> Companies)> MergeLockCalls { get; } = [];

        public Task LockForMergeAsync(Guid tenantId, IReadOnlyCollection<Guid> customerIds, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken)
        {
            Log.Add("lock-merge");
            MergeLockCalls.Add((customerIds, companyIds));
            return Task.CompletedTask;
        }

        public Task LockForCompanyLinkAsync(Guid tenantId, IReadOnlyCollection<Guid> customerIds, CancellationToken cancellationToken)
        {
            Log.Add("lock");
            LockCalls.Add(customerIds);
            return Task.CompletedTask;
        }

        public void Add(Customer customer) => Added.Add(customer);

        public Task<CustomerId?> FindIdByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<Customer> Items, int Total)> SearchAsync(Guid tenantId, CustomerListCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
        {
            SearchCalls.Add(criteria.IncludeContacts);
            return Task.FromResult<(IReadOnlyList<Customer> Items, int Total)>((SearchPage, SearchPage.Count));
        }

        /// <summary>El <c>includeContacts</c> de cada <see cref="SearchAsync"/>: lo que el handler decidió a partir de los parámetros.</summary>
        public List<bool> SearchCalls { get; } = [];

        /// <summary>La página que <see cref="SearchAsync"/> devuelve (el doble no filtra: lo que se prueba es el parámetro).</summary>
        public List<Customer> SearchPage { get; } = [];

        public Task<IReadOnlyList<Customer>> SearchSelectableAsync(Guid tenantId, string? search, int take, bool includeIncompleteWithoutDocument, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Customer>> ListForExportAsync(Guid tenantId, CustomerListCriteria criteria, int skip, int take, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> AnyWithClassificationAsync(Guid tenantId, ClientClassificationId classificationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> AnyWithTaxRateAsync(Guid tenantId, Guid taxRateId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        /// <summary>Todo lo que este doble conoce del tenant, sin repetir: <see cref="Existing"/>, <see cref="Known"/> y lo ya agregado.</summary>
        private IEnumerable<Customer> Everyone(Guid tenantId) =>
            Known.Append(Existing).OfType<Customer>().Concat(Added)
                .Where(item => item.TenantId == tenantId).DistinctBy(item => item.Id);

        public Task<IReadOnlyDictionary<string, CustomerId>> FindIdsByCucSuffixAsync(Guid tenantId, IReadOnlyCollection<string> suffixes, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, CustomerId>>(
                Everyone(tenantId)
                    .Where(item => item.Cuc is not null && suffixes.Contains(Customer.StableSuffixOf(item.Cuc)))
                    .ToDictionary(item => Customer.StableSuffixOf(item.Cuc!), item => item.Id));

        public Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerId>>> FindIdsByIdentificationNumberAsync(
            Guid tenantId, IReadOnlyCollection<string> numbers, CancellationToken cancellationToken)
        {
            IdentificationNumberLookups.Add(numbers);
            var owners = Everyone(tenantId)
                    .Where(item => (IncludeMergedInNumberLookup || item.MergedIntoId is null) && item.IdentificationNumber is not null && numbers.Contains(item.IdentificationNumber))
                    .GroupBy(item => item.IdentificationNumber!)
                    .ToDictionary(group => group.Key, group => (IReadOnlyList<CustomerId>)group.Select(item => item.Id).ToArray());
            AfterNumberLookup?.Invoke();
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<CustomerId>>>(owners);
        }

        /// <summary>Para simular lo que cambia entre la búsqueda por número y la toma de los bloqueos.</summary>
        public Action? AfterNumberLookup { get; set; }

        /// <summary>Para simular la carrera en que una empresa se fusiona entre la búsqueda por número y la lectura de la fila.</summary>
        public bool IncludeMergedInNumberLookup { get; set; }

        /// <summary>Los números que se pidieron en cada <see cref="FindIdsByIdentificationNumberAsync"/>: el lote es uno solo por archivo.</summary>
        public List<IReadOnlyCollection<string>> IdentificationNumberLookups { get; } = [];

        public Task<IReadOnlySet<Guid>> SearchIdsByIdentificationNumberAsync(Guid tenantId, string term, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<Guid>> SearchIdsByNameOrBusinessNameAsync(Guid tenantId, string term, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<Guid>> SearchIdsByCucAsync(Guid tenantId, string term, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<CustomerId, string>> FindNamesByIdsAsync(Guid tenantId, IReadOnlyCollection<CustomerId> customerIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<CustomerId, Customer>> FindManyAsync(Guid tenantId, IReadOnlyCollection<CustomerId> customerIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<CustomerId, Customer>>(
                Known.Append(Existing).OfType<Customer>()
                    .Where(item => item.TenantId == tenantId && customerIds.Contains(item.Id))
                    .DistinctBy(item => item.Id)
                    .ToDictionary(item => item.Id));

        public Task<Customer?> FindByWhatsAppUserIdAsync(Guid tenantId, string whatsAppUserId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Customer?> FindByInstagramUserIdAsync(Guid tenantId, string instagramUserId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Customer?> FindOldestByPhoneE164Async(Guid tenantId, string phoneE164, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Customer>> ListByPhoneE164Async(Guid tenantId, string phoneE164, int take, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

        /// <summary>Para simular la carrera en que un cliente cambia (se inactiva, cambia de teléfono) entre la búsqueda por
        /// teléfono y la lectura de la fila.</summary>
        public Action? AfterPhoneLookup { get; set; }

        public Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>>> FindActiveOwnersByPhoneE164Async(
            Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken)
        {
            var owners = Everyone(tenantId)
                    .Where(item => item.PhoneE164 is not null && phonesE164.Contains(item.PhoneE164)
                        && item.IsActive && item.MergedIntoId is null)
                    .GroupBy(item => item.PhoneE164!)
                    .ToDictionary(
                        group => group.Key,
                        group => (IReadOnlyList<CustomerPhoneOwner>)group
                            .Select(item => new CustomerPhoneOwner(item.Id, item.IdentificationType, item.IdentificationNumber))
                            .ToArray());
            AfterPhoneLookup?.Invoke();
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>>>(owners);
        }

        public Task<IReadOnlySet<string>> FindExistingPhonesE164Async(Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken) =>
                throw new NotSupportedException();

        public Task<Customer?> FindOldestByUnnormalizedPhoneAsync(Guid tenantId, string phone, CancellationToken cancellationToken) =>
                    throw new NotSupportedException();

        public Task<bool> TryAttachWhatsAppUserIdAsync(Guid tenantId, CustomerId customerId, string whatsAppUserId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryReplaceWhatsAppUserIdAsync(Guid tenantId, string previous, string current, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerWhatsAppRef>> FindWhatsAppRefsAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> FindIdsByNameAsync(Guid tenantId, string term, int cap, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
