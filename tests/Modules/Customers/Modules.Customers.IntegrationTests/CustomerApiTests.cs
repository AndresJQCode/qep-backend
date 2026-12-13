using System.Net;
using System.Net.Http.Json;
using Modules.Customers.Application;
using Qep.Testing;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

public sealed class CustomerApiTests(SharedCustomersHost sharedHost) : IClassFixture<SharedCustomersHost>
{
    private static HttpRequestMessage PutRequest(Guid customerId, object body, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{CustomersUrl()}/{customerId}") { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return request;
    }

    // Tarjeta gXTzsqKn, caso 3: el PUT de un cliente lleva la versión que la pantalla cargó; sin ella gana la última escritura.
    [Fact]
    public async Task PutWithoutIfMatchReturns428()
    {
        await using var lease = await RentAsync();
        using var client = CreateManager(lease.Factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        var body = NewCustomerBody(city.CityId, classification.Id, name: "Sin versión");
        using var request = PutRequest(created.Id, body, ifMatch: null);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Customers_put_sin_if_match_devuelve_428.json", request, body, response);
        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Contains("precondition.if_match_required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(created.Name, (await GetAsync(client, created.Id)).Name);
    }

    [Fact]
    public async Task PutWithAStaleVersionReturns412AndChangesNothing()
    {
        await using var lease = await RentAsync();
        using var client = CreateManager(lease.Factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        // Otra persona guarda primero: la versión que esta pantalla cargó ya es vieja.
        var firstSave = await PutCustomerAsync(client, created.Id, NewCustomerBody(city.CityId, classification.Id, name: "Guardado por otra persona"));
        Assert.Equal(HttpStatusCode.OK, firstSave.StatusCode);
        var body = NewCustomerBody(city.CityId, classification.Id, name: "Con la versión vieja");
        using var request = PutRequest(created.Id, body, $"\"{created.Version}\"");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Customers_put_version_vieja_devuelve_412.json", request, body, response);
        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Contains("concurrency.conflict", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal("Guardado por otra persona", (await GetAsync(client, created.Id)).Name);
    }

    [Fact]
    public async Task PutWithTheCurrentVersionReturns200WithTheNewVersionAndETag()
    {
        await using var lease = await RentAsync();
        using var client = CreateManager(lease.Factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        var body = NewCustomerBody(city.CityId, classification.Id, name: "Con la versión vigente");
        using var request = PutRequest(created.Id, body, $"\"{created.Version}\"");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Customers_put_con_if_match_devuelve_200.json", request, body, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal("Con la versión vigente", updated.Name);
        Assert.True(updated.Version > created.Version);
        Assert.Equal($"\"{updated.Version}\"", response.Headers.ETag?.Tag);
    }

    [Fact]
    public async Task GetCustomerReturnsItsVersion()
    {
        await using var lease = await RentAsync();
        using var client = CreateManager(lease.Factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var detail = await GetAsync(client, created.Id);

        Assert.True(created.Version > 0);
        Assert.Equal(created.Version, detail.Version);
    }

    [Fact]
    public async Task ListReturnsTheEnvelopeWithItemsAndTotal()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1");
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2");

        var page = await ListAsync(client, string.Empty);

        Assert.Equal(2, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(1, page.Page);
    }

    // Sin filtro de texto, el listado muestra primero al cliente creado mas recientemente — el
    // orden util para operar, no el alfabetico.
    [Fact]
    public async Task ListWithNoFilterOrdersByCreationDateDescending()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Primero Creado", "900.111.111-1");
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Segundo Creado", "900.222.222-2");
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Tercero Creado", "900.333.333-3");

        var page = await ListAsync(client, string.Empty);

        Assert.Equal(
            ["Tercero Creado", "Segundo Creado", "Primero Creado"],
            page.Items.Select(item => item.Name));
    }

    // La ciudad y la clasificacion viajan resueltas en cada fila del listado (Fase 3), no solo en
    // el detalle: la grilla las pinta sin pedir un GET por cliente.
    [Fact]
    public async Task ListResolvesTheCityAndTheClassificationOfEachItem()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client, "Mediano", "CLI");
        await CreateCustomerAsync(client, city.CityId, classification.Id);

        var page = await ListAsync(client, string.Empty);

        var item = Assert.Single(page.Items);
        // Resuelta porque el cliente es colombiano; uno de afuera la trae nula y su ciudad en
        // `CityName` (ver los tests de pais en CustomerWriteApiTests).
        Assert.NotNull(item.City);
        Assert.Equal(city.CityId, item.City.Id);
        Assert.Equal(classification.Id, item.Classification?.Id);
        Assert.Equal(classification.Prefix, item.Classification?.Prefix);
    }

    // El departamento viaja resuelto en cada fila para el filtro multiple de
    // Departamento/Ciudad de la grilla: sin el, elegir un departamento no tiene con que columna
    // mostrarse.
    [Fact]
    public async Task ListResolvesTheDepartmentOfEachItem()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(client, city.CityId, classification.Id);

        var page = await ListAsync(client, string.Empty);

        var item = Assert.Single(page.Items);
        Assert.NotNull(item.Department);
        Assert.Equal(city.DepartmentId, item.Department.Id);
        Assert.Equal(city.DepartmentName, item.Department.Name);
    }

    // Departamento y Ciudad son dos filtros independientes por id (no por texto): cada uno acota
    // el listado a los clientes de ese departamento/ciudad exactos.
    [Fact]
    public async Task ListFiltersByDepartmentIdsAndByCityIds()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, cities[0].CityId, classification.Id, "Verde Esencial", "900.111.111-1");
        await CreateCustomerAsync(
            client, cities[1].CityId, classification.Id, "Naturaleza Viva", "830.222.222-2");

        var byDepartment = await ListAsync(client, $"?departmentIds={cities[0].DepartmentId}");
        var byCity = await ListAsync(client, $"?cityIds={cities[1].CityId}");

        Assert.Equal("Verde Esencial", Assert.Single(byDepartment.Items).Name);
        Assert.Equal("Naturaleza Viva", Assert.Single(byCity.Items).Name);
    }

    // Los dos filtros se combinan con AND: una ciudad de un departamento distinto al elegido no
    // matchea, aunque esa ciudad si este en la lista de `cityIds`.
    [Fact]
    public async Task ListCombinesDepartmentAndCityFiltersWithAnd()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, cities[0].CityId, classification.Id, "Verde Esencial", "900.111.111-1");
        await CreateCustomerAsync(
            client, cities[1].CityId, classification.Id, "Naturaleza Viva", "830.222.222-2");

        var page = await ListAsync(
            client, $"?departmentIds={cities[0].DepartmentId}&cityIds={cities[1].CityId}");

        Assert.Empty(page.Items);
    }

    // El filtro admite mas de un id a la vez: es "multiple departamento y ciudades", no un unico
    // valor.
    [Fact]
    public async Task ListFiltersByMultipleDepartmentIdsAtOnce()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, cities[0].CityId, classification.Id, "Verde Esencial", "900.111.111-1");
        await CreateCustomerAsync(
            client, cities[1].CityId, classification.Id, "Naturaleza Viva", "830.222.222-2");

        var page = await ListAsync(
            client,
            $"?departmentIds={cities[0].DepartmentId}&departmentIds={cities[1].DepartmentId}");

        Assert.Equal(2, page.Items.Count);
    }

    // La ciudad de la fila y la del filtro son la misma: la del domicilio del cliente (spec
    // 2026-09-18). Una principal en otra ciudad no lo mueve de fila ni lo hace aparecer al
    // filtrar por esa otra ciudad — mostrar una columna y filtrar por otra deja al usuario con
    // filas que no parecen coincidir.
    [Fact]
    public async Task ListShowsAndFiltersByTheCustomerCityNotByThePrincipalAddress()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, cities[0].CityId, classification.Id);
        await AddAddressAsync(client, created.Id, cities[1].CityId, isPrincipal: true);

        var page = await ListAsync(client, string.Empty);
        var byContactCity = await ListAsync(client, $"?cityIds={cities[0].CityId}");
        var byPrincipalCity = await ListAsync(client, $"?cityIds={cities[1].CityId}");

        var item = Assert.Single(page.Items);
        Assert.NotNull(item.City);
        Assert.NotNull(item.Department);
        Assert.Equal(cities[0].CityId, item.City.Id);
        Assert.Equal(cities[0].DepartmentId, item.Department.Id);
        Assert.Equal(created.Id, Assert.Single(byContactCity.Items).Id);
        Assert.Empty(byPrincipalCity.Items);
    }

    // Con clientes en ciudades y clasificaciones distintas, el listado tiene que resolver cada uno
    // sin un N+1: esta prueba no lo mide directamente (esa es la responsabilidad de
    // ListCustomersHandler.ToDtosAsync, en lote), pero si confirma que cada fila trae los datos
    // correctos de SU cliente y no los del ultimo resuelto.
    [Fact]
    public async Task ListResolvesDifferentCitiesAndClassificationsCorrectlyPerItem()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var retail = await CreateClassificationAsync(client, "Minorista", "MIN");
        var wholesale = await CreateClassificationAsync(client, "Mayorista", "MAY");
        await CreateCustomerAsync(
            client, city.CityId, retail.Id, "Verde Esencial", "900.111.111-1");
        await CreateCustomerAsync(
            client, city.CityId, wholesale.Id, "Naturaleza Viva", "830.222.222-2");

        var page = await ListAsync(client, string.Empty);

        var verde = Assert.Single(page.Items, item => item.Name == "Verde Esencial");
        var naturaleza = Assert.Single(page.Items, item => item.Name == "Naturaleza Viva");
        Assert.Equal(retail.Id, verde.Classification?.Id);
        Assert.Equal(wholesale.Id, naturaleza.Classification?.Id);
    }

    // El listado tiene tres cajas separadas (CLI-FILTROS-01): nombre, numero de identificacion y
    // CUC, cada una filtrando su propia columna.
    [Fact]
    public async Task ListMatchesByNameIdentificationAndCuc()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var first = await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1");
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2");

        var byName = await ListAsync(client, "?name=esencial");
        var byIdentification = await ListAsync(client, "?identificationNumber=830.222");
        var byCuc = await ListAsync(client, $"?cuc={first.Cuc}");

        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(byName.Items).Name);
        Assert.Equal("Naturaleza Viva Ltda.", Assert.Single(byIdentification.Items).Name);
        Assert.Equal(first.Cuc, Assert.Single(byCuc.Items).Cuc);
    }

    // El criterio combinado original (`search`) sigue vivo para el combobox de clientes de
    // quotes, que necesita un unico cuadro de texto en vez de tres cajas separadas — sigue
    // siendo OR entre nombre, identificacion y CUC.
    [Fact]
    public async Task ListStillSupportsTheCombinedSearchParameter()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1");
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2");

        var byName = await ListAsync(client, "?search=esencial");
        var byIdentification = await ListAsync(client, "?search=830.222");

        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(byName.Items).Name);
        Assert.Equal("Naturaleza Viva Ltda.", Assert.Single(byIdentification.Items).Name);
    }

    // `search` tambien encuentra por el telefono, escrito como sea: quien busca copia el numero de un
    // chat o de una tarjeta, con espacios, `+57` y parentesis, y `phone_e164` lo guarda sin formato.
    // Por eso se comparan solo los digitos del termino.
    [Fact]
    public async Task TheCombinedSearchMatchesThePhoneIgnoringItsFormat()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1", "3001234567");
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2", "3109352187");

        var spaced = await ListAsync(client, $"?search={Uri.EscapeDataString("300 123 4567")}");
        var international = await ListAsync(client, $"?search={Uri.EscapeDataString("+57 (300) 123-4567")}");
        var fragment = await ListAsync(client, "?search=1234567");

        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(spaced.Items).Name);
        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(international.Items).Name);
        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(fragment.Items).Name);
    }

    // Con menos de seis digitos el telefono no entra al criterio: un fragmento corto aparece en
    // casi cualquier numero y el listado dejaria de filtrar. El nombre sigue buscando igual.
    // Desde seis ya entra (owner, 2026-11-23): lo que se teclea para encontrar a un cliente por su numero.
    [Fact]
    public async Task TheCombinedSearchIgnoresThePhoneBelowSixDigits()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1", "3001234567");
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2", "3109352187");

        var shortDigits = await ListAsync(client, "?search=34567");
        var sixDigits = await ListAsync(client, "?search=234567");
        var byName = await ListAsync(client, "?search=naturaleza");

        Assert.DoesNotContain(shortDigits.Items, item => item.Name == "Verde Esencial S.A.S.");
        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(sixDigits.Items).Name);
        Assert.Equal("Naturaleza Viva Ltda.", Assert.Single(byName.Items).Name);
    }

    // `phone` es la caja propia del telefono, al nivel de nombre, documento y CUC. Compara solo los
    // digitos contra `phone_e164`, sin el minimo de seis de `search`: quien llena el campo Telefono
    // ya dijo que busca un telefono, asi que un fragmento corto (los ultimos cuatro) es intencional.
    // Sin ningun digito (`abc`) no hay telefono que buscar y el filtro no aplica.
    [Fact]
    public async Task ThePhoneFilterMatchesTheDigitsOfThePhoneInAnyFormat()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1", "3001234567");
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2", "3109352187");

        var spaced = await ListAsync(client, $"?phone={Uri.EscapeDataString("300 123 4567")}");
        var international = await ListAsync(client, $"?phone={Uri.EscapeDataString("+57 (300) 123-4567")}");
        var shortFragment = await ListAsync(client, "?phone=4567");
        var noDigits = await ListAsync(client, "?phone=abc");

        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(spaced.Items).Name);
        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(international.Items).Name);
        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(shortFragment.Items).Name);
        Assert.Equal(2, noDigits.Total);
    }

    // Como las otras cajas, `phone` se combina con AND: un nombre que no es el del dueno del
    // telefono no devuelve nada, aunque el telefono coincida.
    [Fact]
    public async Task ThePhoneFilterCombinesWithTheNameFilter()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1", "3001234567");
        await CreateCustomerWithPhoneAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva Ltda.", "830.222.222-2", "3109352187");

        var mismatched = await ListAsync(client, "?phone=3001234567&name=naturaleza");
        var matched = await ListAsync(client, "?phone=3001234567&name=verde");

        Assert.Empty(mismatched.Items);
        Assert.Equal(0, mismatched.Total);
        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(matched.Items).Name);
    }

    private static async Task CreateCustomerWithPhoneAsync(
        HttpClient client, Guid cityId, Guid classificationId, string name, string identificationNumber, string phone)
    {
        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(cityId, classificationId, name: name, identificationNumber: identificationNumber, phone: phone),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    // Las tres cajas se combinan con AND cuando se llenan mas de una: filtrar por nombre Y
    // documento a la vez es mas preciso que el viejo campo unico, que las unia con OR.
    [Fact]
    public async Task ListCombinesTheThreeFiltersWithAnd()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1");
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Natural Ltda.", "830.222.222-2");

        var both = await ListAsync(client, "?name=verde&identificationNumber=900.111");
        var neither = await ListAsync(client, "?name=verde&identificationNumber=830.222.222-2&cuc=nope");

        Assert.Equal("Verde Esencial S.A.S.", Assert.Single(both.Items).Name);
        Assert.Empty(neither.Items);
    }

    // `%` y `_` son comodines de LIKE: sin escaparlos, `?name=_` devuelve el listado entero
    // —coincide con cualquier caracter—, que es lo contrario de filtrar. Es el defecto que la
    // revision de fiabilidad de CAT-02 encontro en este mismo codigo.
    [Fact]
    public async Task ListEscapesTheLikeWildcards()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.111.111-1");

        var underscore = await ListAsync(client, "?name=_");
        var percent = await ListAsync(client, "?name=%25");

        Assert.Empty(underscore.Items);
        Assert.Empty(percent.Items);
    }

    /// <summary>
    /// El total cuenta las coincidencias, no la pagina.
    ///
    /// Contarlo despues del <c>Skip</c> devolveria como mucho <c>pageSize</c> y la UI dibujaria
    /// una sola pagina siempre — el listado se veria completo con la mitad de los clientes
    /// escondidos.
    /// </summary>
    [Fact]
    public async Task ListPaginatesAndCountsEveryMatch()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        for (var index = 1; index <= 5; index++)
        {
            await CreateCustomerAsync(
                client, city.CityId, classification.Id, $"Cliente {index:D2}", $"900.000.00{index}-1");
        }

        var first = await ListAsync(client, "?page=1&pageSize=2");
        var third = await ListAsync(client, "?page=3&pageSize=2");

        // Sin filtro de texto el orden es por fecha de creacion descendente (mas nuevo primero),
        // no alfabetico — "Cliente 05" se creo ultimo.
        Assert.Equal(5, first.Total);
        Assert.Equal(2, first.Items.Count);
        Assert.Equal("Cliente 05", first.Items.First().Name);
        Assert.Equal(5, third.Total);
        Assert.Equal("Cliente 01", Assert.Single(third.Items).Name);
    }

    // Un pageSize desmedido se recorta al tope en vez de fallar, y la respuesta lleva el valor real
    // para que el llamador lo vea. Sin tope, `?pageSize=1000000` se traduce en traerse el tenant
    // entero a memoria: un DoS que se escribe desde la barra de direcciones.
    [Fact]
    public async Task ListClampsAnOversizedPageSize()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(client, city.CityId, classification.Id);

        var page = await ListAsync(client, "?pageSize=1000000");

        Assert.Equal(CustomerPaging.MaxPageSize, page.PageSize);
    }

    [Fact]
    public async Task ListWithoutTheReadPermissionIsForbidden()
    {
        var factory = sharedHost.Factory;
        using var client = CreateClient(factory, SubjectId, TenantId);

        var response = await client.GetAsync(
            CustomersUrl(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // El listado de otro tenant no se alcanza ni con el permiso puesto.
    [Fact]
    public async Task ListForAnotherTenantIsForbidden()
    {
        var factory = sharedHost.Factory;
        using var client = CreateClient(
            factory, SubjectId, TenantId, CustomersPermissions.CustomerRead);

        var response = await client.GetAsync(
            CustomersUrl(OtherTenantId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetReturnsTheDetail()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var customer = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl()}/{created.Id}",
            TestContext.Current.CancellationToken);

        Assert.NotNull(customer);
        Assert.Equal(created.Id, customer.Id);
        Assert.Equal("NIT", customer.IdentificationType);
        Assert.Equal("900.123.456-1", customer.IdentificationNumber);
    }

    // El detalle trae la ciudad, el departamento y la clasificacion resueltos — no solo sus ids.
    [Fact]
    public async Task GetResolvesTheCityDepartmentAndClassification()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client, "Mediano", "CLI");
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var customer = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl()}/{created.Id}",
            TestContext.Current.CancellationToken);

        Assert.NotNull(customer);
        Assert.NotNull(customer.City);
        Assert.NotNull(customer.Department);
        Assert.Equal(city.CityId, customer.City.Id);
        Assert.Equal(city.DepartmentDivipolaCode, customer.Department.DivipolaCode);
        Assert.Equal(classification.Id, customer.Classification?.Id);
        Assert.Equal(classification.Name, customer.Classification?.Name);
        Assert.Equal(classification.Prefix, customer.Classification?.Prefix);
    }

    // El 404 lleva su codigo de dominio. Sin el, el consumidor tiene que adivinar por el status y
    // cualquier cambio de mensaje le rompe la pantalla en silencio.
    [Fact]
    public async Task GetAnUnknownCustomerIsNotFoundWithItsDomainCode()
    {
        var factory = sharedHost.Factory;
        using var client = CreateManager(factory);

        var response = await client.GetAsync(
            $"{CustomersUrl()}/{Guid.CreateVersion7()}",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.not_found", body, StringComparison.Ordinal);
    }
}
