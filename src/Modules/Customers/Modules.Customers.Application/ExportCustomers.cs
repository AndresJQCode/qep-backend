using BuildingBlocks.Application;
using Modules.Customers.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Customers.Application;

/// <summary>
/// Exporta el padron de clientes del tenant a un Excel, lo deja en el almacenamiento de objetos y
/// encola el correo con el enlace a la pantalla de descarga.
///
/// Los filtros son los mismos que <see cref="ListCustomersQuery"/> a proposito: se exporta lo que
/// se esta viendo en la grilla. Sin ninguno, se exporta el tenant entero.
/// </summary>
public sealed record ExportCustomersCommand(
    Guid TenantId,
    string? Search,
    string? Name,
    string? IdentificationNumber,
    string? Cuc,
    string? Phone = null,
    string? Contacts = null) : ICommand<ExportCustomersResult>;

/// <summary>
/// Lo que el request devuelve. **No lleva ningun enlace**: el archivo se descarga por
/// <c>download-url</c> de Storage con el <c>FileId</c>, con la sesion de quien lo pide.
/// </summary>
public sealed record ExportCustomersResult(
    Guid FileId,
    string FileName,
    int CustomerCount,
    DateTimeOffset ExpiresAt);

public sealed class ExportCustomersHandler(
    ICustomerRepository repository,
    IClientClassificationRepository classificationRepository,
    ICustomerGeographyLookup geographyLookup,
    ICustomerTaxRateLookup taxRateLookup,
    ICustomerCompanyDirectory companyDirectory,
    ICustomerTagRepository tags,
    ICustomerExportBuilder exportBuilder,
    ICustomerExportStorage exportStorage,
    ICustomerExportEventPublisher exportEventPublisher,
    ICustomersAuditPublisher auditPublisher,
    ICustomersUnitOfWork unitOfWork,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    ITenantClock tenantClock)
    : ICommandHandler<ExportCustomersCommand, ExportCustomersResult>
{
    /// <summary>
    /// Cuantos clientes se traen por consulta. No es el tope de la exportacion: es el tamano del
    /// lote con el que se recorre, para no pedirle a PostgreSQL el tenant entero de una.
    /// </summary>
    private const int BatchSize = 500;

    /// <summary>
    /// Tope duro de filas. El workbook se arma completo en memoria antes de subirse, asi que sin
    /// limite un tenant grande tumba el proceso en vez de devolver un error. Cuando alguien lo
    /// alcance, la respuesta correcta no es subirlo sino acotar la exportacion con los filtros.
    /// </summary>
    private const int MaxExportRows = 50_000;

    public async Task<ExportCustomersResult> HandleAsync(
        ExportCustomersCommand command,
        CancellationToken cancellationToken)
    {
        CustomersAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, CustomersPermissions.CustomerRead);

        // Sin validador propio: el mismo 422 con la clave `contacts` que el listado, antes de leer nada.
        var contactsFilter = CustomerContactsRule.ParseOrThrow(command.Contacts);
        var includeContacts = CustomerContactsRule.IncludeContacts(
            contactsFilter, command.Search, command.Name, command.IdentificationNumber, command.Cuc, command.Phone);

        var customers = await ReadAllAsync(command, includeContacts, cancellationToken);
        if (customers.Count == 0)
        {
            // Mismo criterio que el export de filas fallidas: un archivo con solo la cabecera, o un
            // correo con un Excel vacio, es peor que decir que no habia nada para exportar.
            throw new CustomersDomainException(
                "customers.export.empty",
                "There are no customers matching the export criteria.");
        }

        // El archivo se nombra y se llena en la hora del tenant (spec 2026-09-17, punto 8a); la
        // auditoría y el evento siguen con el instante UTC.
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var occurredAt = calendar.UtcNow;
        // Las fechas de texto van en el formato de fecha del tenant (spec 2026-10-23, D-R7).
        var settings = await tenantDirectory.GetRegionalSettingsAsync(
            new TenantId(command.TenantId), cancellationToken);
        var dateTimePattern = RegionalDateFormat.WithTime(settings?.DateFormat);
        var items = await ToDtosAsync(command.TenantId, customers, cancellationToken);
        var companyNumbers = await CompanyNumbersAsync(command.TenantId, customers, cancellationToken);
        var tagNames = await TagNamesAsync(command.TenantId, customers, cancellationToken);
        var file = exportBuilder.Build(items, companyNumbers, tagNames, calendar, dateTimePattern, cancellationToken);

        // El fileId se decide antes de subir: es el nombre del objeto, el id del FileResource y lo que viaja en el evento.
        var fileId = Guid.CreateVersion7();

        // Antes de commitear: si la subida falla, la excepcion sube y no queda ni el evento ni la
        // entrada de auditoria. No hay exportacion a medias ni correo con un enlace que no resuelve.
        var upload = await exportStorage.UploadAsync(
            command.TenantId, fileId, file.FileName, file.Content, cancellationToken);

        exportEventPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            fileId,
            file.FileName,
            items.Count,
            upload.ExpiresAt,
            occurredAt);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "customers.customer.exported",
            file.FileName,
            $"success:{items.Count}",
            occurredAt);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new ExportCustomersResult(fileId, file.FileName, items.Count, upload.ExpiresAt);
    }

    // Por lotes y no de una: SearchAsync pagina con un tope de 200 (CustomerPaging.MaxPageSize) que
    // existe para proteger la respuesta HTTP, y este camino no devuelve las filas por HTTP.
    private async Task<IReadOnlyList<Customer>> ReadAllAsync(
        ExportCustomersCommand command,
        bool includeContacts,
        CancellationToken cancellationToken)
    {
        var all = new List<Customer>();
        while (true)
        {
            var batch = await repository.ListForExportAsync(
                command.TenantId,
                command.Search,
                command.Name,
                command.IdentificationNumber,
                command.Cuc,
                command.Phone,
                all.Count,
                BatchSize,
                includeContacts,
                cancellationToken);

            all.AddRange(batch);

            if (all.Count > MaxExportRows)
            {
                throw new CustomersDomainException(
                    "customers.export.too_many_rows",
                    $"The export cannot exceed {MaxExportRows} customers. Narrow it with filters.");
            }

            if (batch.Count < BatchSize)
            {
                return all;
            }
        }
    }

    // El documento de la empresa de cada contacto, en una sola consulta para todo el archivo (la que ya trae la empresa del
    // contacto con su número, ruling P5) y no una por fila. Los contactos que salen son los mismos que la lista, porque
    // `customers` ya viene filtrado por CustomerContactsRule. Una empresa sin documento no aporta valor.
    private async Task<IReadOnlyDictionary<Guid, string>> CompanyNumbersAsync(
        Guid tenantId,
        IReadOnlyList<Customer> customers,
        CancellationToken cancellationToken)
    {
        var contactIds = customers
            .Where(customer => customer.CompanyId is not null)
            .Select(customer => customer.Id.Value)
            .ToArray();
        if (contactIds.Length == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var companies = await companyDirectory.FindCompaniesAsync(tenantId, contactIds, cancellationToken);
        return companies
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value.IdentificationNumber))
            .ToDictionary(pair => pair.Key, pair => pair.Value.IdentificationNumber!);
    }

    // Las etiquetas de todos en una consulta, por nombre, como las lista la bandeja (spec 2026-11-17).
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> TagNamesAsync(
        Guid tenantId,
        IReadOnlyList<Customer> customers,
        CancellationToken cancellationToken)
    {
        var rows = await tags.ListForCustomersAsync(tenantId, [.. customers.Select(customer => customer.Id)], cancellationToken);
        return rows
            .GroupBy(row => row.Customer.Value)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)[.. group.Select(row => row.Tag.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase)]);
    }

    // La misma resolucion en lote que ListCustomersHandler, y aca importa mas: a escala de tenant
    // completo, una consulta por cliente serian decenas de miles de round-trips.
    private async Task<IReadOnlyList<CustomerDto>> ToDtosAsync(
        Guid tenantId,
        IReadOnlyList<Customer> customers,
        CancellationToken cancellationToken)
    {
        // La ciudad del domicilio y las de la libreta, de una vez: el domicilio arma los campos
        // planos y el resto acompaña a cada direccion de envio del DTO. Un cliente de afuera no
        // aporta ciudad de domicilio — ver CustomerCityIds.
        var cityIds = customers
            .SelectMany(customer => CustomerCityIds.OfAddresses(customer)
                .Concat(CustomerCityIds.OfDomicile(customer)))
            .Distinct()
            .ToArray();
        // Spec 2026-10-10 §6.2: un incompleto no tiene clasificación; el Where garantiza el valor.
        var classificationIds = customers
            .Where(customer => customer.ClassificationId is not null)
            .Select(customer => customer.ClassificationId!.Value)
            .Distinct()
            .ToArray();

        var citiesById = await geographyLookup.FindCitiesAsync(cityIds, cancellationToken);
        var classifications = await classificationRepository.ListByIdsAsync(
            tenantId, classificationIds, cancellationToken);
        var classificationsById = classifications.ToDictionary(
            classification => classification.Id);

        // Una sola consulta al catálogo para toda la página, no una por cliente.
        var taxRatesById = await CustomerMapping.FindTaxRatesAsync(
            taxRateLookup, tenantId, customers, cancellationToken);

        var items = new List<CustomerDto>(customers.Count);
        foreach (var customer in customers)
        {
            var city = CustomerCityIds.ResolveDomicile(customer, citiesById);
            ClientClassification? classification = null;
            if (customer.ClassificationId is { } classificationId)
            {
                classification = classificationsById.TryGetValue(classificationId, out var classificationValue)
                    ? classificationValue
                    : throw new InvalidOperationException(
                        $"Classification '{classificationId}' referenced by customer " +
                        $"'{customer.Id}' was not found.");
            }

            items.Add(customer.ToDto(city, classification, citiesById, [], taxRatesById));
        }

        return items;
    }
}
