using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Phones;
using static Modules.Customers.UnitTests.CustomerWriteDoubles;

namespace Modules.Customers.UnitTests;

/// <summary>El handler de la importación armado sin base, compartido por las pruebas de «Empresa» y las del teléfono. Recibe
/// filas ya leídas (el lector del Excel lo prueba <c>ClosedXmlCustomerImporter</c> aparte) y el doble del repositorio conoce a
/// los clientes que cada prueba arma.</summary>
internal sealed class ImportCustomersTestBed
{
    private static readonly EngagementTestBed.Context Importer =
        new(CustomerWriteDoubles.Tenant, EngagementTestBed.UserA, CustomersPermissions.CustomerImport);

    private readonly IPhoneNumberNormalizer phoneNormalizer;

    /// <summary>El normalizador real, para las pruebas donde el formato o el país de un teléfono importan.</summary>
    public static readonly LibPhoneNumberNormalizer Phones = new();

    public static Customer Stored(
        string cuc,
        string name = "Ana",
        string phone = "3001234567",
        string? number = "1010",
        IdentificationType type = IdentificationType.Cc,
        string? email = null,
        string? businessName = null,
        bool vatSurplus = false,
        string country = "CO",
        PersonType? personType = null) =>
        Customer.Create(
            CustomerId.New(), CustomerWriteDoubles.Tenant, cuc, name, businessName, null,
            number is null ? null : new CustomerIdentification { Type = type, Number = number }, personType,
            new CustomerContactInfo
            {
                Phone = phone,
                Email = email,
                Address = "Calle 1",
                Country = country,
                CityId = country == "CO" ? CustomerWriteDoubles.CityId : null,
                CityName = country == "CO" ? null : "Madrid",
            },
            new CustomerCommercialInfo { VatSurplus = vatSurplus }, CustomerWriteDoubles.Now, Phones);

    /// <summary>Por defecto, la fila mínima: nombre y teléfono.</summary>
    public static ExcelCustomerRow Row(
        int rowNumber,
        string name = "Ana",
        string phone = "3001234567",
        string? type = null,
        string? number = null,
        string? cuc = null,
        string? businessName = null,
        string? email = null,
        string? address = null,
        string? department = null,
        string? city = null,
        string? retefuente = null,
        string? vatSurplus = null,
        string? company = null,
        string? tags = null) =>
        new(rowNumber, cuc, name, businessName, type, number, phone, email, address, department, city, null, retefuente,
            vatSurplus, company, tags);

    /// <summary>La fila que trae lo que exige un alta: documento y ciudad.</summary>
    public static ExcelCustomerRow FullRow(int rowNumber, string name, string number) =>
        Row(rowNumber, name, type: "CC", number: number, department: "Atlantico", city: "Barranquilla");

    public static Tag SeedTag(ImportCustomersTestBed bed, Customer customer, string name)
    {
        var tag = Tag.Create(TagId.New(), CustomerWriteDoubles.Tenant, name, TagColor.Gray, CustomerWriteDoubles.Now);
        bed.Tags.Add(tag);
        bed.Tags.AddAssignment(CustomerTagAssignment.Create(
            customer.Id, tag.Id, CustomerWriteDoubles.Tenant, EngagementTestBed.UserA, CustomerWriteDoubles.Now));
        return tag;
    }

    public static IEnumerable<string> TagsOf(ImportCustomersTestBed bed, Customer customer) =>
        bed.Tags.Assignments.Where(assignment => assignment.CustomerId == customer.Id)
            .Select(assignment => bed.Tags.Tags.Single(tag => tag.Id == assignment.TagId).Name)
            .Order(StringComparer.Ordinal);

    public static ImportRowError ErrorOf(ImportCustomersResponse response, int rowNumber) =>
        Assert.Single(response.Errors, error => error.RowNumber == rowNumber);

    public ImportCustomersTestBed(params Customer[] existing)
        : this(new PlusNormalizer(), existing)
    {
    }

    public ImportCustomersTestBed(IPhoneNumberNormalizer phoneNormalizer, params Customer[] existing)
    {
        this.phoneNormalizer = phoneNormalizer;
        Repository.Known.AddRange(existing);
        Directory = new FakeCustomerCompanyDirectory(existing);
    }

    public FakeCustomerRepository Repository { get; } = new();

    public FakeCustomerCompanyDirectory Directory { get; }

    public TrackedUnitOfWork Work { get; } = new();

    public EngagementTestBed.FakeTags Tags { get; } = new();

    public RecordingAudit Audit { get; } = new();

    public SequentialCucs Cucs { get; } = new();

    public TenantDirectory Tenants { get; init; } = new();

    public CustomerWriteDoubles.TaxRates TaxRates { get; init; } = new();

    public CustomerImportLimits Limits { get; init; } = new(10_000);

    public IEnumerable<string> CompanyChanges =>
        Audit.Human.Where(entry => entry.Action == CustomerAuditActions.CompanyChanged).Select(entry => entry.ResourceId);

    public string ImportedResource =>
        Assert.Single(Audit.Human, entry => entry.Action == "customers.customer.imported").ResourceId;

    public Task<ImportCustomersResponse> ImportAsync(params ExcelCustomerRow[] rows) => ImportAsync("clientes.xlsx", rows);

    public async Task<ImportCustomersResponse> ImportAsync(string fileName, params ExcelCustomerRow[] rows)
    {
        var handler = new ImportCustomersHandler(
            Repository, Directory, Tags, new Classifications([]), new ColombiaGeography(), TaxRates, Cucs, new StubImporter(rows),
            Work, Audit, Importer, new FixedClock(), Tenants, phoneNormalizer, Limits);
        return await handler.HandleAsync(
            new ImportCustomersCommand(CustomerWriteDoubles.Tenant, fileName, 10, new MemoryStream([1])), CancellationToken.None);
    }

    private sealed class StubImporter(params ExcelCustomerRow[] rows) : IExcelCustomerImporter
    {
        public ExcelCustomerImportFile Parse(Stream content, int maxRows, CancellationToken cancellationToken) => new(true, rows);
    }

    private sealed class ColombiaGeography : ICustomerGeographyLookup
    {
        public Task<CustomerCityRef?> FindCityAsync(Guid cityId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public bool HasRegionCatalog(string country) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, CustomerRegionRef>> FindRegionsAsync(
            IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CustomerRegionRef>>(new Dictionary<Guid, CustomerRegionRef>());

        public Task<IReadOnlyDictionary<Guid, CustomerCityRef>> FindCitiesAsync(IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomerCityRef?> FindCityByNameAsync(string departmentName, string cityName, CancellationToken cancellationToken) =>
            Task.FromResult<CustomerCityRef?>(
                new CustomerCityRef(CustomerWriteDoubles.CityId, "08001", "Barranquilla", Guid.NewGuid(), "08", "Atlantico"));

        public Task<IReadOnlyList<CustomerDepartmentDto>> ListDepartmentsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentWithCitiesDto>> ListDepartmentsWithCitiesAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> ListCityIdsByDepartmentsAsync(IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Entrega los consecutivos desde 100 y avanza lo que se reserve, como el contador real.</summary>
    public sealed class SequentialCucs : ICucGenerator
    {
        private long next = 100;

        public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(next++);

        public Task<long> NextBatchAsync(Guid tenantId, int count, CancellationToken cancellationToken)
        {
            var first = next;
            next += count;
            return Task.FromResult(first);
        }
    }

    /// <summary>Una transacción que recuerda si se confirmó: lo que importa de ella es que el bloqueo viva hasta el final.</summary>
    public sealed class TrackedUnitOfWork : ICustomersUnitOfWork
    {
        public int Saves { get; private set; }

        public int Commits { get; private set; }

        public int Begins { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(1);
        }

        public Task<ICustomersTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            Begins++;
            return Task.FromResult<ICustomersTransaction>(new Transaction(this));
        }

        private sealed class Transaction(TrackedUnitOfWork owner) : ICustomersTransaction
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
