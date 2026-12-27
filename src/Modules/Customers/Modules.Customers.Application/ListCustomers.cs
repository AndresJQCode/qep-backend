using BuildingBlocks.Application;
using FluentValidation;
using Modules.Customers.Domain;
using Modules.Tenancy.Application;

namespace Modules.Customers.Application;

/// <summary>Una página del listado con los filtros de <see cref="CustomerListFilter"/>.</summary>
public sealed record ListCustomersQuery(
    Guid TenantId,
    CustomerListFilter Filter,
    int Page,
    int PageSize) : IQuery<CustomerPage>;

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
    IValidator<CustomerListFilter> validator)
    : IQueryHandler<ListCustomersQuery, CustomerPage>
{
    public async Task<CustomerPage> HandleAsync(
        ListCustomersQuery query,
        CancellationToken cancellationToken)
    {
        CustomersAuthorization.EnsureAuthorized(
            executionContext, query.TenantId, CustomersPermissions.CustomerRead);
        await validator.ValidateAndThrowAsync(query.Filter, cancellationToken);
        var criteria = await CustomerListing.ResolveAsync(query.Filter, geographyLookup, cancellationToken);

        var page = CustomerPaging.NormalizePage(query.Page);
        var pageSize = CustomerPaging.NormalizePageSize(query.PageSize);

        var (customers, total) = await repository.SearchAsync(
            query.TenantId, criteria, page, pageSize, cancellationToken);

        var items = await ToDtosAsync(query.TenantId, customers, cancellationToken);

        return new CustomerPage(items, total, page, pageSize);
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
