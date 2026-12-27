using FluentValidation;

namespace Modules.Customers.Application;

/// <summary>
/// Los filtros del listado de clientes tal como llegan por query string; los comparten la lista y la exportación, para que se
/// exporte lo que se está viendo en la grilla. No tiene valores por defecto a propósito: un filtro nuevo no compila hasta que la
/// lista, la exportación y el copiloto decidan qué mandan.
///
/// <c>Name</c>/<c>IdentificationNumber</c>/<c>Cuc</c> son las tres cajas separadas del listado (CLI-FILTROS-01), cada una
/// filtrando su propio campo con ILIKE — se combinan con AND cuando se llena mas de una. <c>Search</c> es el criterio combinado de
/// un solo termino (OR entre nombre, identificacion, CUC y telefono; el telefono por sus digitos, desde seis): existe porque el
/// combobox de clientes de <c>quotes</c> (<c>useQuoteCustomerOptions</c>) necesita un unico cuadro de texto libre, no tres. Los dos
/// criterios son independientes y se pueden combinar (Search Y ademas Name/IdentificationNumber/Cuc), aunque en la practica cada
/// consumidor usa solo uno de los dos.
///
/// <c>Phone</c> es una cuarta caja al nivel de esas tres (AND): solo los digitos del valor contra el telefono normalizado, sin el
/// minimo de seis de <c>Search</c> — quien llena el campo Telefono ya dijo que busca un telefono. Sin ningun digito el filtro no
/// aplica.
///
/// <c>Contacts</c> (spec 2026-11-10 §5) es <c>include</c> o <c>exclude</c>: sin el, los contactos de una empresa aparecen solo
/// cuando hay una busqueda (<see cref="CustomerContactsRule"/>). <c>Search</c> y <c>Name</c> tambien comparan la razon social.
///
/// <c>IsComplete</c> llega como texto para que un valor raro sea 422 con su clave y no un 400 del binding (spec 2026-10-10 §5.2).
///
/// <c>TagIds</c> trae los clientes con al menos una de esas etiquetas, en AND con los demás filtros.
/// </summary>
public sealed record CustomerListFilter(
    string? Search,
    string? Name,
    string? IdentificationNumber,
    string? Cuc,
    string? Phone,
    IReadOnlyCollection<Guid>? DepartmentIds,
    IReadOnlyCollection<Guid>? CityIds,
    string? IsComplete,
    string? Contacts,
    IReadOnlyCollection<Guid>? TagIds);

/// <summary>Se valida el filtro y no la query que lo lleva: así la clave del 422 es <c>isComplete</c> o <c>contacts</c>, sin
/// prefijo.</summary>
public sealed class CustomerListFilterValidator : AbstractValidator<CustomerListFilter>
{
    public CustomerListFilterValidator()
    {
        RuleFor(filter => filter.IsComplete)
            .Must(value => value is null || bool.TryParse(value, out _))
            .WithMessage("isComplete debe ser true o false.");

        RuleFor(filter => filter.Contacts)
            .Must(value => CustomerContactsRule.TryParse(value, out _))
            .WithMessage(CustomerContactsRule.Message);
    }
}

/// <summary>
/// Los mismos filtros ya resueltos, que es lo que ve el repositorio. <c>CityIds</c>: <c>null</c> no filtra y una colección vacía no
/// encuentra a nadie (departamento y ciudad sin intersección). <c>TagIds</c>: <c>null</c> no filtra.
/// </summary>
public sealed record CustomerListCriteria(
    string? Search,
    string? Name,
    string? IdentificationNumber,
    string? Cuc,
    string? Phone,
    IReadOnlyCollection<Guid>? CityIds,
    bool? IsComplete,
    IReadOnlyCollection<Guid>? TagIds,
    bool IncludeContacts);

/// <summary>El único traductor de filtro a criterio, para la lista y la exportación.</summary>
internal static class CustomerListing
{
    public static async Task<CustomerListCriteria> ResolveAsync(
        CustomerListFilter filter,
        ICustomerGeographyLookup geographyLookup,
        CancellationToken cancellationToken)
    {
        var contacts = CustomerContactsRule.ParseOrThrow(filter.Contacts);
        var cityIds = await ResolveCityIdsAsync(filter, geographyLookup, cancellationToken);

        return new CustomerListCriteria(
            Search: filter.Search,
            Name: filter.Name,
            IdentificationNumber: filter.IdentificationNumber,
            Cuc: filter.Cuc,
            Phone: filter.Phone,
            CityIds: cityIds,
            IsComplete: filter.IsComplete is null ? null : bool.Parse(filter.IsComplete),
            TagIds: filter.TagIds is { Count: > 0 } ? filter.TagIds : null,
            IncludeContacts: CustomerContactsRule.IncludeContacts(contacts, filter));
    }

    // `null` significa "sin filtro de ciudad"; una coleccion (incluso vacia) significa "filtrar
    // por estos ids exactos". Departamento y Ciudad son dos filtros independientes que se
    // combinan con AND: si vienen los dos, el resultado es la interseccion (la ciudad tiene que
    // estar en el departamento elegido Y en la lista de ciudades elegida). `Customer` solo
    // guarda `CityId`, nunca el departamento, asi que Departamento se resuelve aca a los ids de
    // ciudad que realmente representa antes de llegar al repositorio.
    private static async Task<IReadOnlyCollection<Guid>?> ResolveCityIdsAsync(
        CustomerListFilter filter,
        ICustomerGeographyLookup geographyLookup,
        CancellationToken cancellationToken)
    {
        if (filter.DepartmentIds is not { Count: > 0 })
        {
            return filter.CityIds is { Count: > 0 } ? filter.CityIds : null;
        }

        var cityIdsInDepartments = await geographyLookup.ListCityIdsByDepartmentsAsync(
            filter.DepartmentIds, cancellationToken);

        return filter.CityIds is { Count: > 0 }
            ? filter.CityIds.Intersect(cityIdsInDepartments).ToArray()
            : cityIdsInDepartments;
    }
}
