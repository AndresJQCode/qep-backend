using Microsoft.EntityFrameworkCore;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Npgsql;

namespace Modules.Customers.Infrastructure.Persistence;

internal sealed class CustomerRepository(CustomersDbContext dbContext) : ICustomerRepository
{
    private const string LikeEscapeCharacter = "\\";

    // La barra va primero: escaparla despues convertiria en literal la barra que acaban de agregar
    // los otros dos reemplazos.
    private static string EscapeLikeWildcards(string term) => term
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    // `null` para un filtro vacio/ausente, para que el llamador sepa si tiene que agregar el
    // `Where` o no — un patron `"%%"` matchearia todo, que no es lo mismo que "no filtrar".
    private static string? LikePattern(string? term)
    {
        var trimmed = term?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : $"%{EscapeLikeWildcards(trimmed)}%";
    }

    // Menos digitos que esto aparecen en casi cualquier numero: el telefono dejaria de filtrar y el
    // listado se llenaria de coincidencias que nadie busco.
    private const int MinPhoneSearchDigits = 6;

    // El telefono se compara solo por sus digitos: quien busca pega el numero como lo ve en un chat
    // o una tarjeta (`+57 (300) 123-4567`), y `phone_e164` lo guarda sin formato (`+573001234567`).
    // Unico lugar que extrae los digitos, para que `search` y `phone` no diverjan en que cuenta como
    // telefono. Sin escapar en el patron: los digitos no son comodines de LIKE.
    private static string PhoneDigits(string? term) =>
        new((term ?? string.Empty).Where(char.IsAsciiDigit).ToArray());

    // Para el criterio combinado `search`. `null` por debajo del minimo, para que el llamador no
    // agregue el criterio.
    private static string? PhoneDigitsPattern(string? term)
    {
        var digits = PhoneDigits(term);
        return digits.Length >= MinPhoneSearchDigits ? $"%{digits}%" : null;
    }

    // Para la caja `phone`, sin el minimo de `search`: quien la llena ya dijo que busca un telefono,
    // asi que un fragmento corto (los ultimos cuatro digitos) es intencional y no ruido. `null` si no
    // queda ningun digito (`abc`, vacio): no hay telefono que buscar y el filtro no aplica.
    private static string? PhoneFilterPattern(string? phone)
    {
        var digits = PhoneDigits(phone);
        return digits.Length > 0 ? $"%{digits}%" : null;
    }

    // Los filtros del listado, aplicados una sola vez para los dos caminos que los usan
    // (la pagina del listado y el recorrido de la exportacion). Los bloques van repetidos y no
    // detras de un helper generico sobre un selector de propiedad: EF Core no traduce
    // `EF.Functions.ILike` detras de una expresion invocada de forma generica, y forzarlo
    // terminaria evaluando el filtro en memoria en vez de en la base.
    private IQueryable<Customer> FilteredQuery(
        Guid tenantId,
        CustomerListCriteria criteria,
        bool matchBusinessName)
    {
        var searchPattern = LikePattern(criteria.Search);
        var phoneSearchPattern = PhoneDigitsPattern(criteria.Search);
        var namePattern = LikePattern(criteria.Name);
        var identificationPattern = LikePattern(criteria.IdentificationNumber);
        var cucPattern = LikePattern(criteria.Cuc);
        var phonePattern = PhoneFilterPattern(criteria.Phone);

        var query = dbContext.Customers
            .AsNoTracking()
            .Include(customer => customer.Addresses)
            // Un fusionado ya es otra ficha (spec 2026-10-24 §3.3): no se lista, ni se busca, ni se exporta, ni se elige en POS.
            .Where(customer => customer.TenantId == tenantId && customer.MergedIntoId == null);

        // Spec 2026-11-10 §5: un contacto es una persona de una empresa, no un cliente más del padrón. Sin una búsqueda que lo
        // pida, la grilla muestra a la empresa y no a cada una de sus personas (y el total coincide con las filas).
        if (!criteria.IncludeContacts)
        {
            query = query.Where(customer => customer.CompanyId == null);
        }

        // El criterio combinado original: un solo termino, OR entre nombre, documento, CUC y
        // telefono. Sigue vivo para el combobox de clientes de quotes, que necesita un unico
        // cuadro de texto.
        if (searchPattern is not null)
        {
            // Un incompleto no tiene CUC, pero desde el alta rápida del POS (POSC-05) sí puede tener documento:
            // el filtro por número tiene que seguir alcanzándolo.
            query = query.Where(customer =>
                EF.Functions.ILike(customer.Name, searchPattern, LikeEscapeCharacter) ||
                // La razón social también nombra a la empresa (A4), pero sólo para el listado y la exportación: el POS sigue
                // buscando por `Name` como siempre (G4), de ahí el parámetro.
                (matchBusinessName && customer.BusinessName != null &&
                    EF.Functions.ILike(customer.BusinessName, searchPattern, LikeEscapeCharacter)) ||
                // Sólo `phone_e164`: es el teléfono propio del cliente ya normalizado. Los de las direcciones son
                // de quien recibe, y la columna `phone` cruda conserva el formato con el que se escribió.
                (phoneSearchPattern != null && customer.PhoneE164 != null &&
                    EF.Functions.ILike(customer.PhoneE164, phoneSearchPattern, LikeEscapeCharacter)) ||
                (customer.IdentificationNumber != null && EF.Functions.ILike(
                    customer.IdentificationNumber, searchPattern, LikeEscapeCharacter)) ||
                (customer.Cuc != null && EF.Functions.ILike(customer.Cuc, searchPattern, LikeEscapeCharacter)) ||
                // El CUC impreso de un fusionado sigue resolviendo hacia el que quedó (spec 2026-10-24 §3.3, ruling C2). Sólo el
                // CUC: su nombre y su documento ya no son de nadie que se liste.
                dbContext.Customers.Any(merged =>
                    merged.TenantId == tenantId && merged.MergedIntoId == customer.Id && merged.Cuc != null &&
                    EF.Functions.ILike(merged.Cuc, searchPattern, LikeEscapeCharacter)));
        }

        // Cajas separadas en el listado (CLI-FILTROS-01: nombre, documento y CUC; despues telefono),
        // cada una filtra su propia columna y se combinan con AND cuando el llamador manda mas de una.
        if (namePattern is not null)
        {
            query = query.Where(customer =>
                EF.Functions.ILike(customer.Name, namePattern, LikeEscapeCharacter) ||
                (matchBusinessName && customer.BusinessName != null &&
                    EF.Functions.ILike(customer.BusinessName, namePattern, LikeEscapeCharacter)));
        }

        if (identificationPattern is not null)
        {
            query = query.Where(customer =>
                customer.IdentificationNumber != null && EF.Functions.ILike(
                    customer.IdentificationNumber, identificationPattern, LikeEscapeCharacter));
        }

        if (cucPattern is not null)
        {
            // Como en el criterio combinado: el CUC de un fusionado trae al que quedó (ruling C2).
            query = query.Where(customer =>
                (customer.Cuc != null && EF.Functions.ILike(customer.Cuc, cucPattern, LikeEscapeCharacter)) ||
                dbContext.Customers.Any(merged =>
                    merged.TenantId == tenantId && merged.MergedIntoId == customer.Id && merged.Cuc != null &&
                    EF.Functions.ILike(merged.Cuc, cucPattern, LikeEscapeCharacter)));
        }

        if (phonePattern is not null)
        {
            // Solo `phone_e164`, como en el criterio combinado: los telefonos de las direcciones son de
            // quien recibe, y la columna `phone` cruda conserva el formato con el que se escribio.
            query = query.Where(customer =>
                customer.PhoneE164 != null &&
                EF.Functions.ILike(customer.PhoneE164, phonePattern, LikeEscapeCharacter));
        }

        // `null` es "sin filtro"; una coleccion (incluso vacia) filtra por esos ids exactos —
        // Departamento ya se tradujo a ids de ciudad en CustomerListing, asi que aca no hay
        // nada que resolver, solo aplicar el IN. Filtra por la ciudad del **domicilio** del cliente
        // (spec 2026-09-18), no por sus direcciones de envio: es la misma ciudad que la fila
        // muestra, y filtrar por una columna y mostrar otra deja filas que no parecen coincidir.
        if (criteria.CityIds is { } cityIds)
        {
            // `customer.CityId.Value` detras del HasValue: un cliente de afuera no tiene ciudad
            // DIVIPOLA, asi que nunca coincide con un filtro de ciudad — lo correcto, porque el
            // filtro se arma desde el catalogo de departamentos y ciudades colombianas.
            query = query.Where(customer =>
                customer.CityId.HasValue && cityIds.Contains(customer.CityId.Value));
        }

        // Spec 2026-10-10 §5.2: el filtro usa IX_customers_tenant_incomplete.
        if (criteria.IsComplete is { } complete)
        {
            var completeness = complete ? CustomerCompleteness.Complete : CustomerCompleteness.Incomplete;
            query = query.Where(customer => customer.Completeness == completeness);
        }

        // Al menos una de las etiquetas, con EXISTS y no con un join para no repetir al que tiene dos. El tenant de la
        // asignación deja sin resultados a la etiqueta de otro, y borrar una etiqueta borra sus asignaciones (CASCADE).
        if (criteria.TagIds is { } tagIds)
        {
            var tags = tagIds.Select(id => new TagId(id)).ToArray();
            query = query.Where(customer => dbContext.CustomerTagAssignments.Any(assignment =>
                assignment.TenantId == tenantId && assignment.CustomerId == customer.Id && tags.Contains(assignment.TagId)));
        }

        return query;
    }

    // Orden por CUC y no por relevancia como SearchAsync. Recorrer en lotes un orden que empata
    // puede saltear o repetir filas entre una consulta y la siguiente, y eso en un archivo
    // exportado no lo ve nadie. El CUC era unico y desempataba solo; un incompleto lo tiene nulo
    // (spec 2026-10-10 §6.2), asi que el id desempata (P18).
    public async Task<IReadOnlyList<Customer>> ListForExportAsync(
        Guid tenantId,
        CustomerListCriteria criteria,
        int skip,
        int take,
        CancellationToken cancellationToken) =>
        await FilteredQuery(tenantId, criteria, matchBusinessName: true)
            .OrderBy(customer => customer.Cuc)
            .ThenBy(customer => customer.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<Customer> Items, int Total)> SearchAsync(
        Guid tenantId,
        CustomerListCriteria criteria,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = FilteredQuery(tenantId, criteria, matchBusinessName: true);

        // El total se cuenta sobre la consulta **ya filtrada** y antes de paginar: es cuantos
        // clientes coinciden con la busqueda, no cuantos tiene el tenant. Contar despues del Skip
        // devolveria como mucho pageSize y la UI dibujaria una sola pagina siempre.
        var total = await query.CountAsync(cancellationToken);

        var orderedQuery = OrderByRelevance(
            query,
            criteria.Search, LikePattern(criteria.Search),
            criteria.Name, LikePattern(criteria.Name),
            criteria.IdentificationNumber, LikePattern(criteria.IdentificationNumber),
            criteria.Cuc, LikePattern(criteria.Cuc),
            matchBusinessName: true);

        var items = await orderedQuery
            .ThenBy(customer => customer.Name)
            .ThenBy(customer => customer.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    // El orden de relevancia de SearchAsync, compartido con SearchSelectableAsync para que la caja y el listado no
    // diverjan. Sigue siendo una sola expresion por rama (no un selector generico): EF tiene que ver
    // `EF.Functions.TrigramsSimilarity` directo sobre el parametro del lambda para traducirlo.
    private static IOrderedQueryable<Customer> OrderByRelevance(
        IQueryable<Customer> query,
        string? search,
        string? searchPattern,
        string? name,
        string? namePattern,
        string? identificationNumber,
        string? identificationPattern,
        string? cuc,
        string? cucPattern,
        bool matchBusinessName)
    {
        // Con algun filtro de texto activo, el resultado se ordena por relevancia — la fila que
        // mas se parece al termino buscado va primero, no la que gana alfabeticamente. `search`
        // (el combobox de quotes) usa un solo termino contra los tres campos; name/
        // identificationNumber/cuc (el listado) usan un termino independiente por campo.
        // `TrigramsSimilarity(columna, "")` da 0, asi que sumar los tres terminos funciona igual
        // aunque el llamador solo haya llenado uno.
        // Los `?.`/`??` tienen que resolverse ANTES del lambda: un operador null-propagating
        // dentro de un árbol de expresión (lo que EF Core traduce a SQL) no compila — CS8072 —
        // aunque el operando sea una variable capturada y no el parámetro del lambda.
        // El documento y el CUC van con `?? ""` (COALESCE): un incompleto los tiene nulos, y la
        // similitud de un NULL es NULL, que en un ORDER BY DESC de PostgreSQL va **primero**.
        var searchTerm = search?.Trim() ?? string.Empty;
        var nameTerm = name?.Trim() ?? string.Empty;
        var identificationTerm = identificationNumber?.Trim() ?? string.Empty;
        var cucTerm = cuc?.Trim() ?? string.Empty;

        // Sin filtro de texto, el mas nuevo va primero: es el orden que importa para operar (el
        // cliente que alguien acaba de cargar aparece arriba de entrada, sin tener que buscarlo),
        // no el alfabetico que solo ayuda a ubicar un nombre que ya se conoce.
        // La razón social suma a la relevancia sólo donde también filtra (listado y exportación); el POS no la toca (G4). Son dos
        // ramas y no un `matchBusinessName ? ... : 0` dentro del lambda, para que la consulta del POS siga siendo la de siempre.
        return searchPattern is not null
            ? matchBusinessName
                ? query.OrderByDescending(customer =>
                    EF.Functions.TrigramsSimilarity(customer.Name, searchTerm) +
                    EF.Functions.TrigramsSimilarity(customer.BusinessName ?? string.Empty, searchTerm) +
                    EF.Functions.TrigramsSimilarity(customer.IdentificationNumber ?? string.Empty, searchTerm) +
                    EF.Functions.TrigramsSimilarity(customer.Cuc ?? string.Empty, searchTerm))
                : query.OrderByDescending(customer =>
                    EF.Functions.TrigramsSimilarity(customer.Name, searchTerm) +
                    EF.Functions.TrigramsSimilarity(customer.IdentificationNumber ?? string.Empty, searchTerm) +
                    EF.Functions.TrigramsSimilarity(customer.Cuc ?? string.Empty, searchTerm))
            : namePattern is not null || identificationPattern is not null || cucPattern is not null
                ? matchBusinessName
                    ? query.OrderByDescending(customer =>
                        EF.Functions.TrigramsSimilarity(customer.Name, nameTerm) +
                        EF.Functions.TrigramsSimilarity(customer.BusinessName ?? string.Empty, nameTerm) +
                        EF.Functions.TrigramsSimilarity(customer.IdentificationNumber ?? string.Empty, identificationTerm) +
                        EF.Functions.TrigramsSimilarity(customer.Cuc ?? string.Empty, cucTerm))
                    : query.OrderByDescending(customer =>
                        EF.Functions.TrigramsSimilarity(customer.Name, nameTerm) +
                        EF.Functions.TrigramsSimilarity(customer.IdentificationNumber ?? string.Empty, identificationTerm) +
                        EF.Functions.TrigramsSimilarity(customer.Cuc ?? string.Empty, cucTerm))
                : query.OrderByDescending(customer => customer.CreatedAt);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Customer>> SearchSelectableAsync(
        Guid tenantId,
        string? search,
        int take,
        bool includeIncompleteWithoutDocument,
        CancellationToken cancellationToken)
    {
        var searchPattern = LikePattern(search);

        // Activo y, o con documento (numero Y tipo), o completo (spec 2026-11-09: un tenant que no exige el documento
        // tiene clientes completos sin el), en la consulta y no despues: los incompletos de WhatsApp sin documento son
        // los mas nuevos y, con el orden por fecha, llenarian el `Take` antes de llegar a un cliente que la caja si puede elegir.
        // El POS busca como siempre (G4): ve a los contactos y no mira la razón social.
        var criteria = new CustomerListCriteria(
            Search: search, Name: null, IdentificationNumber: null, Cuc: null, Phone: null,
            CityIds: null, IsComplete: null, TagIds: null, IncludeContacts: true);
        var query = FilteredQuery(tenantId, criteria, matchBusinessName: false)
            .Where(customer => customer.IsActive
                && ((customer.IdentificationNumber != null && customer.IdentificationType != null)
                    || customer.Completeness == CustomerCompleteness.Complete
                    // Un tenant que no exige el documento al facturar le vende tambien a un incompleto sin el (el alta
                    // rapida de la caja lo deja asi): si no se lista, cada visita es otra alta. El costo, aceptado, es que
                    // tambien aparecen los incompletos de WhatsApp o de la tienda.
                    || (includeIncompleteWithoutDocument && customer.IdentificationNumber == null)));

        // Sin `CountAsync`: la caja muestra una lista corta, no pagina.
        return await OrderByRelevance(query, search, searchPattern, null, null, null, null, null, null, matchBusinessName: false)
            .ThenBy(customer => customer.Name)
            .ThenBy(customer => customer.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    // Con tracking a proposito, a diferencia de SearchAsync: los llamadores de este mutan el
    // agregado y dependen de la unidad de trabajo para persistirlo.
    public Task<Customer?> FindAsync(
        Guid tenantId,
        CustomerId customerId,
        CancellationToken cancellationToken) =>
        dbContext.Customers
            // Con las direcciones: los llamadores editan la libreta (ManageCustomerAddresses) y
            // el DTO la devuelve entera, y sin las filas viejas en el change tracker un borrado no
            // se veria. Mismo criterio que QuotationRepository con Items.
            .Include(customer => customer.Addresses)
            // Y con los perfiles de facturación (spec 2026-11-24), que se editan y se leen igual; sólo se cargan acá, no en
            // el listado ni en las lecturas por lote.
            .Include(customer => customer.BillingProfiles)
            // Cuatro colecciones (direcciones, perfiles con sus tasas y las dos owned) en un solo viaje, a propósito: pocas
            // filas por cliente, y con Postgres en otro nodo cada consulta extra cuesta más que las repeticiones del JOIN.
            // Explícito para que EF no avise 20504 en cada /customers/{id}.
            .AsSingleQuery()
            .SingleOrDefaultAsync(
                customer => customer.TenantId == tenantId && customer.Id == customerId,
                cancellationToken);

    public Task<bool> AnyWithClassificationAsync(
        Guid tenantId,
        ClientClassificationId classificationId,
        CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .AnyAsync(
                customer =>
                    customer.TenantId == tenantId &&
                    customer.ClassificationId == classificationId,
                cancellationToken);

    // Las tablas de asignaciones tienen el índice (tenant_id, tax_rate_id) justo para esta pregunta. Cuentan las tasas del
    // cliente y las de sus perfiles de facturación (owner, 2026-11-25). Un fusionado no cuenta: ya no se edita ni se cotiza,
    // y la fusión no le quita sus tasas, así que contarlo dejaría la tasa «en uso» para siempre. Su ficha sigue pintándolas;
    // si la tasa se borra, la lectura ya omite las que no encuentra.
    public Task<bool> AnyWithTaxRateAsync(
        Guid tenantId,
        Guid taxRateId,
        CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .AnyAsync(
                customer =>
                    customer.TenantId == tenantId &&
                    customer.MergedIntoId == null &&
                    (EF.Property<List<CustomerTaxRate>>(customer, "_withholdingTaxRates")
                            .Any(rate => rate.TaxRateId == taxRateId)
                        || customer.BillingProfiles.Any(profile =>
                            EF.Property<List<CustomerBillingProfileTaxRate>>(profile, "_withholdingTaxRates")
                                .Any(rate => rate.TaxRateId == taxRateId))),
                cancellationToken);

    public async Task<IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId>>
        FindExistingIdentificationsAsync(
            Guid tenantId,
            IReadOnlyCollection<(IdentificationType Type, string Number)> identifications,
            CancellationToken cancellationToken)
    {
        if (identifications.Count == 0)
        {
            return new Dictionary<(IdentificationType, string), CustomerId>();
        }

        // Postgres/EF no traduce un `Contains` sobre una lista de tuplas (tipo, numero) a una sola
        // condicion SQL razonable, asi que el filtro se hace en dos pasos: un WHERE amplio en la
        // base (tipo IN (...) Y numero IN (...), que usa el indice) y la comparacion exacta del
        // par en memoria sobre ese conjunto ya chico. Sigue siendo **una** consulta, no una por
        // identificacion.
        var types = identifications.Select(identification => identification.Type).Distinct().ToArray();
        var numbers = identifications.Select(identification => identification.Number).Distinct().ToArray();

        var candidates = await dbContext.Customers
            .AsNoTracking()
            // Un incompleto también puede ser dueño de un documento (alta rápida del POS, POSC-05): no filtrar por
            // `Completeness == Complete`, el pre-chequeo de Pos depende de que estos aparezcan.
            // Un fusionado puede compartir documento con el que quedó (el índice es parcial): sin excluirlo, el
            // ToDictionary de abajo lanza con dos dueños del mismo par (spec 2026-10-24, F8).
            .Where(customer =>
                customer.TenantId == tenantId &&
                customer.MergedIntoId == null &&
                customer.IdentificationType != null &&
                customer.IdentificationNumber != null &&
                types.Contains(customer.IdentificationType.Value) &&
                numbers.Contains(customer.IdentificationNumber))
            // El Where de arriba garantiza los dos valores.
            .Select(customer => new
            {
                customer.Id,
                IdentificationType = customer.IdentificationType!.Value,
                IdentificationNumber = customer.IdentificationNumber!
            })
            .ToListAsync(cancellationToken);

        var ownerByIdentification = candidates.ToDictionary(
            candidate => (candidate.IdentificationType, candidate.IdentificationNumber),
            candidate => candidate.Id);

        return identifications
            .Where(ownerByIdentification.ContainsKey)
            .ToDictionary(identification => identification, identification => ownerByIdentification[identification]);
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerId>>> FindIdsByIdentificationNumberAsync(
        Guid tenantId,
        IReadOnlyCollection<string> numbers,
        CancellationToken cancellationToken)
    {
        if (numbers.Count == 0)
        {
            return new Dictionary<string, IReadOnlyList<CustomerId>>();
        }

        var wanted = numbers.Distinct().ToArray();
        // Un fusionado queda fuera: comparte documento con el que quedó (el índice es parcial) y contarlo daría «ambiguo» donde
        // hay una sola empresa. Un incompleto sí cuenta: también puede ser dueño de un documento (POSC-05).
        var owners = await dbContext.Customers
            .AsNoTracking()
            .Where(customer =>
                customer.TenantId == tenantId &&
                customer.MergedIntoId == null &&
                customer.IdentificationNumber != null &&
                wanted.Contains(customer.IdentificationNumber))
            .Select(customer => new { customer.Id, Number = customer.IdentificationNumber! })
            .ToListAsync(cancellationToken);

        return owners
            .GroupBy(owner => owner.Number)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<CustomerId>)group.Select(owner => owner.Id).ToArray());
    }

    public async Task<IReadOnlySet<Guid>> SearchIdsByIdentificationNumberAsync(
        Guid tenantId,
        string term,
        CancellationToken cancellationToken)
    {
        var pattern = LikePattern(term);
        if (pattern is null)
        {
            return new HashSet<Guid>();
        }

        var rows = await dbContext.Customers
            .AsNoTracking()
            .Where(customer =>
                customer.TenantId == tenantId &&
                customer.IdentificationNumber != null &&
                EF.Functions.ILike(customer.IdentificationNumber, pattern, LikeEscapeCharacter))
            .Select(customer => new { customer.Id, customer.MergedIntoId })
            .ToListAsync(cancellationToken);

        return WithSurvivors(rows.Select(row => (row.Id, row.MergedIntoId)));
    }

    public async Task<IReadOnlySet<Guid>> SearchIdsByCucAsync(
        Guid tenantId,
        string term,
        CancellationToken cancellationToken)
    {
        var pattern = LikePattern(term);
        // Postgres no puede guardar el carácter NUL: ningún CUC lo tiene y mandarlo como parámetro daría un 500.
        if (pattern is null || pattern.Contains('\0'))
        {
            return new HashSet<Guid>();
        }

        var rows = await dbContext.Customers
            .AsNoTracking()
            .Where(customer =>
                customer.TenantId == tenantId &&
                customer.Cuc != null &&
                EF.Functions.ILike(customer.Cuc, pattern, LikeEscapeCharacter))
            .Select(customer => new { customer.Id, customer.MergedIntoId })
            .ToListAsync(cancellationToken);

        return WithSurvivors(rows.Select(row => (row.Id, row.MergedIntoId)));
    }

    public async Task<IReadOnlySet<Guid>> SearchIdsByNameOrBusinessNameAsync(
        Guid tenantId,
        string term,
        CancellationToken cancellationToken)
    {
        var trimmed = term.Trim();
        // Postgres no puede guardar el carácter NUL: ningún nombre lo tiene y mandarlo como parámetro daría un 500.
        if (trimmed.Length == 0 || trimmed.Contains('\0'))
        {
            return new HashSet<Guid>();
        }

        var ids = await dbContext.Database
            .SqlQueryRaw<Guid>(CustomerNameSearchSql.MatchingIds, tenantId, trimmed)
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    // Spec 2026-10-24 §3.3 (desvío F7): el filtro de cotizaciones (por documento) y el de pedidos (por CUC) siguen trayendo lo
    // del fusionado, que ya se movió al que quedó, así que cada fusionado que coincide suma el id del que quedó. Un salto basta
    // (D-F2), y el que quedó es del mismo tenant: lo escribió la fusión.
    private static HashSet<Guid> WithSurvivors(IEnumerable<(CustomerId Id, CustomerId? MergedIntoId)> rows)
    {
        var ids = new HashSet<Guid>();
        foreach (var (id, mergedIntoId) in rows)
        {
            ids.Add(id.Value);
            if (mergedIntoId is { } survivor)
            {
                ids.Add(survivor.Value);
            }
        }

        return ids;
    }

    public async Task<IReadOnlyDictionary<string, CustomerId>> FindIdsByCucSuffixAsync(
        Guid tenantId,
        IReadOnlyCollection<string> suffixes,
        CancellationToken cancellationToken)
    {
        if (suffixes.Count == 0)
        {
            return new Dictionary<string, CustomerId>();
        }

        // Igual criterio que FindExistingIdentificationsAsync: un WHERE amplio en la base (solo
        // tenant, que ya usa indice) y el match exacto del sufijo en memoria — EF/Npgsql no
        // traduce bien un `Contains` sobre un substring calculado por fila, y el conjunto ya
        // filtrado por tenant es chico.
        var tenantCustomers = await dbContext.Customers
            .AsNoTracking()
            // Un incompleto no tiene CUC (spec 2026-10-10 §6.2): ninguna fila del Excel lo encuentra.
            .Where(customer => customer.TenantId == tenantId && customer.Cuc != null)
            // El Where de arriba garantiza el CUC.
            .Select(customer => new { customer.Id, Cuc = customer.Cuc! })
            .ToListAsync(cancellationToken);

        var suffixSet = suffixes.ToHashSet();
        var result = new Dictionary<string, CustomerId>();
        foreach (var customer in tenantCustomers)
        {
            var suffix = Customer.StableSuffixOf(customer.Cuc);
            if (suffixSet.Contains(suffix))
            {
                result[suffix] = customer.Id;
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<CustomerId, string>> FindNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<CustomerId> customerIds,
        CancellationToken cancellationToken)
    {
        if (customerIds.Count == 0)
        {
            return new Dictionary<CustomerId, string>();
        }

        var rows = await dbContext.Customers
            .AsNoTracking()
            .Where(customer =>
                customer.TenantId == tenantId && customerIds.Contains(customer.Id))
            .Select(customer => new { customer.Id, customer.Name })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(row => row.Id, row => row.Name);
    }

    // Con las direcciones: quien llama (IQuotationCustomerLookup.FindManyAsync) necesita resolver
    // la ciudad de cada una, igual que FindAsync con un solo cliente. AsNoTracking porque es
    // lectura de reporte.
    public async Task<IReadOnlyDictionary<CustomerId, Customer>> FindManyAsync(
        Guid tenantId,
        IReadOnlyCollection<CustomerId> customerIds,
        CancellationToken cancellationToken)
    {
        if (customerIds.Count == 0)
        {
            return new Dictionary<CustomerId, Customer>();
        }

        var ids = customerIds.ToArray();
        var customers = await dbContext.Customers
            .AsNoTracking()
            .Include(customer => customer.Addresses)
            .Where(customer => customer.TenantId == tenantId && ids.Contains(customer.Id))
            .ToListAsync(cancellationToken);

        return customers.ToDictionary(customer => customer.Id);
    }

    public Task LockForCompanyLinkAsync(Guid tenantId, IReadOnlyCollection<Guid> customerIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customerIds);
        return LockRowsAsync(tenantId, customerIds, [], cancellationToken);
    }

    public Task LockForMergeAsync(
        Guid tenantId, IReadOnlyCollection<Guid> customerIds, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customerIds);
        ArgumentNullException.ThrowIfNull(companyIds);
        return LockRowsAsync(tenantId, customerIds, companyIds, cancellationToken);
    }

    // Una sola sentencia, ORDER BY id: dos transacciones que compitan por filas comunes las toman en el mismo orden. Si aun así
    // Postgres corta un ciclo (40P01), CustomersWriteRaces lo vuelve el 412 del módulo y no un 500.
    private async Task LockRowsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> customerIds, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken)
    {
        if (customerIds.Count == 0)
        {
            return;
        }

        var ids = customerIds.Distinct().ToArray();
        var companies = companyIds.Distinct().ToArray();
        await CustomersWriteRaces.RunAsync(async () =>
        {
            // Sin componer: EF envolvería el FOR UPDATE en una subconsulta, y un FromSql de entidad exigiría todas las columnas.
            // SqlQuery<Guid> sólo lee el id.
            _ = await dbContext.Database
                .SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM customers.customers
                    WHERE tenant_id = {tenantId}
                      AND (id = ANY({ids}) OR (merged_into_id IS NULL AND company_id = ANY({companies})))
                    ORDER BY id
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);
        });
    }

    public void Add(Customer customer) => dbContext.Customers.Add(customer);

    // lower() de los dos lados y en SQL: la expresión exacta de IX_customers_tenant_email. Bajarlo en .NET con
    // ToLowerInvariant podría discrepar de la base con letras como «Ó» y además deja de usar el índice. Mismo criterio
    // que ResolutionReasonRepository. Sólo el id, así que no aplica la regla de listar todas las columnas del FromSql.
    // Los fusionados van al final, como en FindOldestByPhoneE164Async (spec 2026-10-24 §3.3): uno sólo sale si es el único con
    // ese correo, y el adaptador de Shopify lo cambia por el que quedó.
    public async Task<CustomerId?> FindIdByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        var trimmed = email.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var ids = await dbContext.Database
            .SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM customers.customers
                WHERE tenant_id = {tenantId} AND lower(email) = lower({trimmed})
                ORDER BY merged_into_id IS NOT NULL, created_at, id
                LIMIT 1
                """)
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? null : new CustomerId(ids[0]);
    }

    public Task<Customer?> FindByWhatsAppUserIdAsync(Guid tenantId, string whatsAppUserId, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(customer => customer.TenantId == tenantId && customer.WhatsAppUserId == whatsAppUserId, cancellationToken);

    public Task<Customer?> FindByInstagramUserIdAsync(Guid tenantId, string instagramUserId, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(customer => customer.TenantId == tenantId && customer.InstagramUserId == instagramUserId, cancellationToken);

    public Task<Customer?> FindOldestByPhoneE164Async(Guid tenantId, string phoneE164, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.PhoneE164 == phoneE164)
            // Spec 2026-10-24 §3.3: un fusionado nunca es «el más viejo» del número. Sólo sale si es el único, y el llamador lo
            // redirige al que quedó (CustomerWhatsAppDirectory, ShopifyCustomerDirectory).
            .OrderBy(customer => customer.MergedIntoId != null).ThenBy(customer => customer.CreatedAt).ThenBy(customer => customer.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Customer>> ListByPhoneE164Async(
        Guid tenantId, string phoneE164, int take, CancellationToken cancellationToken) =>
        await dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.PhoneE164 == phoneE164
                && customer.IsActive && customer.MergedIntoId == null)
            .OrderBy(customer => customer.CreatedAt).ThenBy(customer => customer.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>>> FindActiveOwnersByPhoneE164Async(
        Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken)
    {
        if (phonesE164.Count == 0)
        {
            return new Dictionary<string, IReadOnlyList<CustomerPhoneOwner>>();
        }

        var owners = await dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.PhoneE164 != null && phonesE164.Contains(customer.PhoneE164)
                && customer.IsActive && customer.MergedIntoId == null)
            .Select(customer => new
            {
                Phone = customer.PhoneE164!,
                customer.Id,
                customer.IdentificationType,
                customer.IdentificationNumber
            })
            .ToListAsync(cancellationToken);

        return owners
            .GroupBy(owner => owner.Phone)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<CustomerPhoneOwner>)group
                    .Select(owner => new CustomerPhoneOwner(owner.Id, owner.IdentificationType, owner.IdentificationNumber))
                    .ToArray());
    }

    public async Task<IReadOnlySet<string>> FindExistingPhonesE164Async(
        Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken)
    {
        if (phonesE164.Count == 0)
        {
            return new HashSet<string>();
        }

        var found = await dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.PhoneE164 != null && phonesE164.Contains(customer.PhoneE164)
                && customer.IsActive && customer.MergedIntoId == null)
            .Select(customer => customer.PhoneE164!)
            .Distinct()
            .ToListAsync(cancellationToken);
        return found.ToHashSet(StringComparer.Ordinal);
    }

    public Task<Customer?> FindOldestByUnnormalizedPhoneAsync(Guid tenantId, string phone, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.PhoneE164 == null && customer.Phone == phone)
            .OrderBy(customer => customer.MergedIntoId != null).ThenBy(customer => customer.CreatedAt).ThenBy(customer => customer.Id)
            .FirstOrDefaultAsync(cancellationToken);

    // Un UPDATE condicional y no el agregado + SaveChanges: el BSUID no sube la versión (P4), así que el chequeo de
    // concurrencia de EF no protege nada y dos vinculaciones simultáneas terminarían en «gana la última» (D-A6).
    public async Task<bool> TryAttachWhatsAppUserIdAsync(
        Guid tenantId, CustomerId customerId, string whatsAppUserId, CancellationToken cancellationToken)
    {
        var normalized = Customer.NormalizeWhatsAppUserId(whatsAppUserId);
        return await TranslateTakenAsync(() => dbContext.Customers
            .Where(customer => customer.TenantId == tenantId && customer.Id == customerId && customer.WhatsAppUserId == null &&
                customer.MergedIntoId == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(customer => customer.WhatsAppUserId, normalized), cancellationToken)) == 1;
    }

    public async Task<bool> TryReplaceWhatsAppUserIdAsync(
        Guid tenantId, string previous, string current, CancellationToken cancellationToken)
    {
        var normalized = Customer.NormalizeWhatsAppUserId(current);
        return await TranslateTakenAsync(() => dbContext.Customers
            .Where(customer => customer.TenantId == tenantId && customer.WhatsAppUserId == previous)
            .ExecuteUpdateAsync(setters => setters.SetProperty(customer => customer.WhatsAppUserId, normalized), cancellationToken)) == 1;
    }

    // ExecuteUpdate no pasa por SaveChanges, así que la traducción de CustomersUnitOfWork no lo cubre: se repite acá
    // por el mismo nombre de índice. La excepción puede llegar cruda o envuelta, según el camino del proveedor.
    private static async Task<int> TranslateTakenAsync(Func<Task<int>> update)
    {
        try
        {
            return await update();
        }
        catch (Exception exception) when (IsWhatsAppUserIdTaken(exception))
        {
            throw new WhatsAppUserIdTakenException(exception);
        }
    }

    private static bool IsWhatsAppUserIdTaken(Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException) is { } postgres &&
        postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
        string.Equals(postgres.ConstraintName, CustomersUnitOfWork.WhatsAppUserIdIndex, StringComparison.Ordinal);

    public async Task<IReadOnlyList<CustomerWhatsAppRef>> FindWhatsAppRefsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var wanted = ids.Select(id => new CustomerId(id)).ToArray();
        // El id viaja con su conversión: se arma el ref en memoria y no en la proyección SQL.
        var rows = await dbContext.Customers.AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && wanted.Contains(customer.Id))
            .Select(customer => new { customer.Id, customer.Name, customer.Completeness, customer.IsActive, customer.IdentificationType, customer.IdentificationNumber })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new CustomerWhatsAppRef(row.Id.Value, row.Name, row.Completeness == CustomerCompleteness.Complete, row.IsActive, row.IdentificationType?.ToWireValue(), row.IdentificationNumber)).ToArray();
    }

    public async Task<IReadOnlyList<Guid>> FindIdsByNameAsync(Guid tenantId, string term, int cap, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(term);
        var pattern = "%" + EscapeLikeWildcards(term) + "%";
        var ids = await dbContext.Customers.AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && EF.Functions.ILike(customer.Name, pattern, LikeEscapeCharacter))
            .OrderBy(customer => customer.Id)
            .Select(customer => customer.Id)
            .Take(cap)
            .ToListAsync(cancellationToken);
        return ids.Select(id => id.Value).ToArray();
    }
}
