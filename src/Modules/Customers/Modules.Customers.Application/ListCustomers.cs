using BuildingBlocks.Application;
using FluentValidation;
using Modules.Customers.Domain;
using Modules.Tenancy.Application;

namespace Modules.Customers.Application;

/// <summary>
/// <c>Name</c>/<c>IdentificationNumber</c>/<c>Cuc</c> son las tres cajas separadas del listado
/// (CLI-FILTROS-01), cada una filtrando su propio campo con ILIKE — se combinan con AND cuando
/// se llena mas de una. <c>Search</c> es el criterio combinado de un solo termino (OR entre
/// nombre, identificacion, CUC y telefono; el telefono por sus digitos, desde seis): existe
/// porque el combobox de clientes de <c>quotes</c> (<c>useQuoteCustomerOptions</c>) necesita un
/// unico cuadro de texto libre, no tres. Los dos criterios son independientes y se
/// pueden combinar (Search Y ademas Name/IdentificationNumber/Cuc), aunque en la practica cada
/// consumidor usa solo uno de los dos.
///
/// <c>Phone</c> es una cuarta caja al nivel de esas tres (AND): solo los digitos del valor contra el
/// telefono normalizado, sin el minimo de seis de <c>Search</c> — quien llena el campo Telefono ya
/// dijo que busca un telefono. Sin ningun digito el filtro no aplica.
///
/// <c>Contacts</c> (spec 2026-11-10 §5) es <c>include</c> o <c>exclude</c>: sin el, los contactos de una empresa aparecen solo
/// cuando hay una busqueda (<see cref="CustomerContactsRule"/>). <c>Search</c> y <c>Name</c> tambien comparan la razon social.
/// </summary>
public sealed record ListCustomersQuery(
    Guid TenantId,
    string? Search,
    string? Name,
    string? IdentificationNumber,
    string? Cuc,
    IReadOnlyCollection<Guid>? DepartmentIds,
    IReadOnlyCollection<Guid>? CityIds,
    int Page,
    int PageSize,
    string? IsComplete = null,
    string? Phone = null,
    string? Contacts = null) : IQuery<CustomerPage>;

/// <summary>Spec 2026-10-10 §5.2 (P2): <c>isComplete</c> llega como texto para que un valor raro sea 422 con su
/// clave y no un 400 del binding.</summary>
public sealed class ListCustomersValidator : AbstractValidator<ListCustomersQuery>
{
    public ListCustomersValidator()
    {
        RuleFor(query => query.IsComplete)
            .Must(value => value is null || bool.TryParse(value, out _))
            .WithMessage("isComplete debe ser true o false.");

        RuleFor(query => query.Contacts)
            .Must(value => CustomerContactsRule.TryParse(value, out _))
            .WithMessage(CustomerContactsRule.Message);
    }
}

/// <summary>Una pagina de clientes con el total que la UI necesita para paginar.</summary>
public sealed record CustomerPage(
    IReadOnlyList<CustomerDto> Items,
    int Total,
    int Page,
    int PageSize);

public static class CustomerPaging
{
    public const int DefaultPageSize = 50;

    /// <summary>
    /// Tope duro. El tamano de pagina lo elige el cliente, asi que sin limite un
    /// <c>?pageSize=1000000</c> se traduce en traerse el tenant entero a memoria — un DoS que se
    /// escribe desde la barra de direcciones.
    ///
    /// Recortar en silencio y no fallar es deliberado: pedir mas de lo permitido no es un cuerpo
    /// mal escrito, es una expectativa que el servidor no puede cumplir, y devolver la pagina
    /// maxima es mas util que un 422. La respuesta lleva el <c>PageSize</c> real, asi que el
    /// llamador puede ver que se le recorto.
    /// </summary>
    public const int MaxPageSize = 200;

    /// <summary>La última página cuyo desplazamiento (<c>(page - 1) * pageSize</c>) cabe en un <c>int</c> con el tamaño máximo. Una mayor
    /// se recorta a ésta: sin el tope el producto se desborda y la consulta sale con un desplazamiento negativo.</summary>
    public const int MaxPage = int.MaxValue / MaxPageSize;

    public static int NormalizePage(int page) => Math.Clamp(page, 1, MaxPage);

    public static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => DefaultPageSize,
        > MaxPageSize => MaxPageSize,
        _ => pageSize
    };
}

public sealed class ListCustomersHandler(
    ICustomerRepository repository,
    IClientClassificationRepository classificationRepository,
    ICustomerGeographyLookup geographyLookup,
    ICustomerTaxRateLookup taxRateLookup,
    ICustomerCompanyDirectory companyDirectory,
    IExecutionContext executionContext,
    IValidator<ListCustomersQuery> validator)
    : IQueryHandler<ListCustomersQuery, CustomerPage>
{
    public async Task<CustomerPage> HandleAsync(
        ListCustomersQuery query,
        CancellationToken cancellationToken)
    {
        CustomersAuthorization.EnsureAuthorized(
            executionContext, query.TenantId, CustomersPermissions.CustomerRead);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        bool? isComplete = query.IsComplete is null ? null : bool.Parse(query.IsComplete);

        var contactsFilter = CustomerContactsRule.ParseOrThrow(query.Contacts);
        var includeContacts = CustomerContactsRule.IncludeContacts(
            contactsFilter, query.Search, query.Name, query.IdentificationNumber, query.Cuc, query.Phone);

        var page = CustomerPaging.NormalizePage(query.Page);
        var pageSize = CustomerPaging.NormalizePageSize(query.PageSize);
        var cityIds = await ResolveCityIdsAsync(query.DepartmentIds, query.CityIds, cancellationToken);

        var (customers, total) = await repository.SearchAsync(
            query.TenantId,
            query.Search,
            query.Name,
            query.IdentificationNumber,
            query.Cuc,
            query.Phone,
            cityIds,
            isComplete,
            page,
            pageSize,
            includeContacts,
            cancellationToken);

        var items = await ToDtosAsync(query.TenantId, customers, cancellationToken);

        return new CustomerPage(items, total, page, pageSize);
    }

    // `null` significa "sin filtro de ciudad"; una coleccion (incluso vacia) significa "filtrar
    // por estos ids exactos". Departamento y Ciudad son dos filtros independientes que se
    // combinan con AND: si vienen los dos, el resultado es la interseccion (la ciudad tiene que
    // estar en el departamento elegido Y en la lista de ciudades elegida). `Customer` solo
    // guarda `CityId`, nunca el departamento, asi que Departamento se resuelve aca a los ids de
    // ciudad que realmente representa antes de llegar al repositorio.
    private async Task<IReadOnlyCollection<Guid>?> ResolveCityIdsAsync(
        IReadOnlyCollection<Guid>? departmentIds,
        IReadOnlyCollection<Guid>? cityIds,
        CancellationToken cancellationToken)
    {
        if (departmentIds is not { Count: > 0 })
        {
            return cityIds is { Count: > 0 } ? cityIds : null;
        }

        var cityIdsInDepartments = await geographyLookup.ListCityIdsByDepartmentsAsync(
            departmentIds, cancellationToken);

        return cityIds is { Count: > 0 }
            ? cityIds.Intersect(cityIdsInDepartments).ToArray()
            : cityIdsInDepartments;
    }

    // Resuelve las ciudades y las clasificaciones distintas de la pagina con una sola consulta en
    // lote cada una, en vez de una por cliente: hasta 200 clientes por pagina
    // (CustomerPaging.MaxPageSize) son hasta 200 consultas de mas si esto fuera un FindAsync por
    // fila, y ese N+1 es exactamente lo que ICustomerGeographyLookup.FindCitiesAsync y
    // IClientClassificationRepository.ListByIdsAsync existen para evitar.
    private async Task<IReadOnlyList<CustomerDto>> ToDtosAsync(
        Guid tenantId,
        IReadOnlyList<Customer> customers,
        CancellationToken cancellationToken)
    {
        if (customers.Count == 0)
        {
            return [];
        }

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

        // Spec 2026-11-10 §4.1: la empresa de cada contacto y los contactos de cada empresa, una consulta en lote cada una para
        // toda la pagina (nunca una por fila).
        var pageIds = customers.Select(customer => customer.Id.Value).ToArray();
        var companies = await companyDirectory.FindCompaniesAsync(tenantId, pageIds, cancellationToken);
        var contactCounts = await companyDirectory.CountContactsAsync(tenantId, pageIds, cancellationToken);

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

            var company = companies.TryGetValue(customer.Id.Value, out var companyRef)
                ? new CustomerCompanyDto(companyRef.Id, companyRef.Name, companyRef.IsComplete, companyRef.IsActive)
                : null;
            items.Add(customer.ToDto(
                city, classification, citiesById, [], taxRatesById, company, contactCounts.GetValueOrDefault(customer.Id.Value)));
        }

        return items;
    }
}
