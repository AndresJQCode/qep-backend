using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Customers.Application;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

public sealed class CustomerWriteApiTests(SharedCustomersHost sharedHost) : IClassFixture<SharedCustomersHost>
{
    [Fact]
    public async Task CreateReturnsCreatedWithTheLocationOfTheNewCustomer()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "Compras@VerdeEsencial.CO",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = true
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.True(customer.IsActive);
        // El campo del cuerpo se ignora (spec impuestos por tipo §9.2): la retención se deriva de las tasas asignadas.
        Assert.False(customer.WithRetention);
        Assert.Equal(classification.Id, customer.Classification?.Id);
        // `City`/`Department` son nulos para un cliente de afuera (ver los tests de pais al final
        // de este archivo). Este es colombiano, asi que tenerlos resueltos es parte de lo que se
        // afirma: si llegaran nulos, la asercion falla, que es lo correcto.
        Assert.NotNull(customer.City);
        Assert.NotNull(customer.Department);
        Assert.Equal(city.CityId, customer.City.Id);
        Assert.Equal(city.DepartmentDivipolaCode, customer.Department.DivipolaCode);
        // Normalizado por el dominio: el correo baja a minusculas.
        Assert.Equal("compras@verdeesencial.co", customer.Email);
        Assert.Equal(
            $"{CustomersUrl()}/{customer.Id}",
            response.Headers.Location?.ToString());
    }

    /// <summary>
    /// El CUC lo emite el backend, no viaja en el request, y el consecutivo avanza por tenant.
    ///
    /// El formato es <c>{prefijo}{depto}{consecutivo}</c> (Fase 4): el prefijo de la clasificacion
    /// del cliente, el codigo DIVIPOLA del departamento de su ciudad y un consecutivo de seis
    /// digitos. Ciudad y clasificacion se mantienen fijas entre las dos altas para que el
    /// prefijo/departamento no varien y la asercion se concentre en el consecutivo.
    /// </summary>
    [Fact]
    public async Task CreateEmitsASequentialCucPerTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client, "Mediano", "CLI");

        var first = await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial", "900.111.111-1");
        var second = await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Naturaleza Viva", "830.222.222-2");

        var expectedPrefix = $"CLI{city.DepartmentDivipolaCode}";
        Assert.Equal($"{expectedPrefix}000001", first.Cuc);
        Assert.Equal($"{expectedPrefix}000002", second.Cuc);
    }

    // La clasificacion es opcional: sin ella el cliente nace igual y su CUC no lleva prefijo,
    // solo departamento y consecutivo.
    [Fact]
    public async Task CreateWithoutClassificationEmitsACucWithoutPrefix()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);

        var customer = await CreateCustomerAsync(client, city.CityId, classificationId: null);

        Assert.Null(customer.Classification);
        Assert.True(customer.IsComplete);
        Assert.Equal($"{city.DepartmentDivipolaCode}000001", customer.Cuc);
    }

    // Quitarla en un PUT le quita el prefijo al CUC; volver a ponerla lo antepone. Los ocho
    // caracteres estables no se mueven en ningun paso.
    [Fact]
    public async Task UpdateCanRemoveAndAssignTheClassification()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client, "Mediano", "CLI");
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        var suffix = $"{city.DepartmentDivipolaCode}000001";
        Assert.Equal($"CLI{suffix}", created.Cuc);

        var removed = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(city.CityId, classificationId: null, name: created.Name),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var withoutClassification = await removed.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(withoutClassification);
        Assert.Null(withoutClassification.Classification);
        Assert.Equal(suffix, withoutClassification.Cuc);

        var assigned = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(city.CityId, classification.Id, name: created.Name),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var withClassification = await assigned.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(withClassification);
        Assert.Equal(classification.Id, withClassification.Classification?.Id);
        Assert.Equal($"CLI{suffix}", withClassification.Cuc);
    }

    // El consecutivo es un unico contador por tenant, no uno por clasificacion: dos clientes del
    // mismo tenant con clasificaciones (y por lo tanto prefijos) distintas siguen compartiendo el
    // mismo numero de secuencia, aunque el CUC final se vea distinto por el prefijo.
    [Fact]
    public async Task TheCucSequenceIsSharedAcrossDifferentClassificationsOfTheSameTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var retail = await CreateClassificationAsync(client, "Minorista", "MIN");
        var wholesale = await CreateClassificationAsync(client, "Mayorista", "MAY");

        var first = await CreateCustomerAsync(
            client, city.CityId, retail.Id, "Verde Esencial", "900.111.111-1");
        var second = await CreateCustomerAsync(
            client, city.CityId, wholesale.Id, "Naturaleza Viva", "830.222.222-2");

        Assert.Equal($"MIN{city.DepartmentDivipolaCode}000001", first.Cuc);
        Assert.Equal($"MAY{city.DepartmentDivipolaCode}000002", second.Cuc);
    }

    // Cada tenant tiene su propio consecutivo. Uno compartido le dejaria ver a un tenant cuantos
    // clientes cargo el otro con solo mirar el codigo que le toco — una fuga por un canal lateral,
    // sin una sola consulta cruzada.
    [Fact]
    public async Task TheCucSequenceIsIsolatedPerTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var mine = CreateManager(factory);
        using var theirs = CreateClient(
            factory,
            OtherSubjectId,
            OtherTenantId,
            CustomersPermissions.CustomerRead,
            CustomersPermissions.CustomerManage,
            CustomersPermissions.ClassificationRead,
            CustomersPermissions.ClassificationManage);
        var myCity = await EnsureCityAsync(mine);
        var myClassification = await CreateClassificationAsync(mine, "Mediano", "CLI");
        var theirCity = await EnsureCityAsync(theirs);
        var theirClassification = await CreateClassificationAsync(
            theirs, "Mediano", "CLI", OtherTenantId);

        await CreateCustomerAsync(
            mine, myCity.CityId, myClassification.Id, "Verde Esencial", "900.111.111-1");
        var theirFirst = await CreateCustomerAsync(
            theirs,
            theirCity.CityId,
            theirClassification.Id,
            "Otro Cliente",
            "830.222.222-2",
            OtherTenantId);

        Assert.Equal($"CLI{theirCity.DepartmentDivipolaCode}000001", theirFirst.Cuc);
    }

    // Referenciar una ciudad o una clasificacion que no existe (o que existe pero en otro tenant)
    // sale como 422 con su propio codigo de dominio, no como un 500: es exactamente el mismo
    // criterio que Catalog ya usa para Product.TaxRateId.
    [Fact]
    public async Task CreateWithAnUnknownCityIsRejectedWithItsDomainCode()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(Guid.CreateVersion7(), classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.city_not_found", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateWithAnUnknownClassificationIsRejectedWithItsDomainCode()
    {
        var factory = sharedHost.Factory;
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, Guid.CreateVersion7()),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains(
            "customers.customer.classification_not_found", body, StringComparison.Ordinal);
    }

    // Una clasificacion de otro tenant no es "no encontrada por casualidad": el repositorio filtra
    // por tenant, asi que referenciarla desde este tenant tiene que fallar igual que si no
    // existiera en absoluto — nunca prestada entre tenants.
    [Fact]
    public async Task CreateWithAnotherTenantsClassificationIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var mine = CreateManager(factory);
        using var theirs = CreateClient(
            factory,
            OtherSubjectId,
            OtherTenantId,
            CustomersPermissions.ClassificationRead,
            CustomersPermissions.ClassificationManage);
        var city = await EnsureCityAsync(mine);
        var theirClassification = await CreateClassificationAsync(
            theirs, "Ajena", "AJE", OtherTenantId);

        var response = await mine.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, theirClassification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    // La violacion de IX_customers_tenant_identification tiene que salir como 422 con su codigo, no
    // como un 500: es el unico arbitro real de la unicidad, y traducirla es de Infrastructure.
    [Fact]
    public async Task CreateRejectsADuplicateIdentification()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial", "900.123.456-1");

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(
                city.CityId,
                classification.Id,
                name: "Otro Cliente",
                identificationNumber: "900.123.456-1"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Contains(
            "customers.customer.identification_taken", body, StringComparison.Ordinal);
    }

    // El numero se recorta antes de comparar: el indice unico trata " 900-1" y "900-1" como
    // distintos, cosa que nadie leyendo la lista haria.
    [Fact]
    public async Task CreateRejectsADuplicateThatOnlyDiffersInSurroundingWhitespace()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial", "900.123.456-1");

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(
                city.CityId,
                classification.Id,
                name: "Otro Cliente",
                identificationNumber: "  900.123.456-1  "),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    // El mismo numero con otro tipo de documento **no** es un duplicado: la clave es el par, y un
    // NIT 900-1 y una cedula 900-1 son dos personas distintas.
    [Fact]
    public async Task CreateAllowsTheSameNumberWithAnotherIdentificationType()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial", "900.123.456-1");

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Persona Natural",
                identificationType = "CC",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "persona@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>
    /// El 422 de validacion tiene que traer el mapa <c>errors</c> con los nombres en PascalCase.
    /// Es el unico 422 que el formulario sabe leer: <c>customerFieldErrors</c> descarta el resto, y
    /// sin el mapa el input queda sin marcar. Es la trampa de <c>register-tenant</c>.
    /// </summary>
    [Fact]
    public async Task CreateWithInvalidFieldsReturnsThePerFieldErrorMap()
    {
        var factory = sharedHost.Factory;
        using var client = CreateManager(factory);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "",
                identificationType = "DNI",
                identificationNumber = "",
                email = "no-es-un-correo",
                country = "",
                cityId = Guid.Empty,
                classificationId = Guid.Empty,
                withRetention = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("Name", fields);
        Assert.Contains("IdentificationType", fields);
        Assert.Contains("Email", fields);
        Assert.Contains("Phone", fields);
        Assert.Contains("Country", fields);
        Assert.Contains("CityId", fields);
        Assert.Contains("ClassificationId", fields);
    }

    // La direccion es opcional. Sin ella el cliente es completo, guarda null (no '': esto pasa por
    // CK_customers_complete_fields de verdad) y nace sin libreta, cuya fila si exige la calle.
    [Fact]
    public async Task CreateWithoutAnAddressIsACompleteCustomerWithAnEmptyBook()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(created);
        var reread = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl()}/{created.Id}", TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.Null(reread.Address);
        Assert.Empty(reread.Addresses);
        Assert.True(reread.IsComplete);
    }

    // El largo sigue limitado, y el rechazo llega como validation.failed con el mapa errors: es el
    // unico 422 que el formulario sabe leer para marcar el input.
    [Fact]
    public async Task CreateWithAnAddressTooLongMarksTheAddressField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, classification.Id, address: new string('d', 201)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("Address", await ValidationFieldsAsync(response));
    }

    // El telefono es obligatorio y el correo no. El formulario manda "" cuando el usuario borra el
    // input: el telefono vacio tiene que volver como validation.failed con el mapa errors --el
    // unico 422 que el formulario sabe leer para marcar el input--, no como el codigo pelado del
    // dominio; el correo vacio no se marca.
    [Fact]
    public async Task CreateWithoutPhoneMarksOnlyThePhone()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "",
                email = "",
                address = "Calle 10 # 45-12",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("Phone", fields);
        Assert.DoesNotContain("Email", fields);
        Assert.Empty((await ListAsync(client, string.Empty)).Items);
    }

    [Fact]
    public async Task CreateWithoutTheManagePermissionIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var manager = CreateManager(factory);
        var city = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);
        using var client = CreateClient(
            factory, SubjectId, TenantId, CustomersPermissions.CustomerRead);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// El handler autoriza **antes** de validar. Este llamador tiene el permiso pero para otro
    /// tenant, y manda un cuerpo invalido: si el orden estuviera al reves se llevaria el mapa de
    /// errores por campo —la forma del contrato— antes de que nadie le diga que no. Lo encontro la
    /// revision de riesgo de CAT-02.
    /// </summary>
    [Fact]
    public async Task CreateForAnotherTenantIsForbiddenBeforeTheBodyIsValidated()
    {
        var factory = sharedHost.Factory;
        using var client = CreateClient(
            factory, OtherSubjectId, OtherTenantId, CustomersPermissions.CustomerManage);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "",
                identificationType = "",
                identificationNumber = "",
                cityId = Guid.Empty,
                classificationId = Guid.Empty,
                withRetention = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.DoesNotContain("errors", body, StringComparison.Ordinal);
    }

    // El PUT reemplaza el recurso entero, pero el telefono es obligatorio: llegar vacio no lo
    // limpia, se rechaza con el mapa errors. El correo es opcional: vacio lo limpia. Con valores,
    // los reemplaza.
    [Fact]
    public async Task UpdateRejectsABlankPhoneClearsABlankEmailAndReplacesThemWhenGiven()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = true
            },
            TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var customer = await created.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);

        var rejected = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}",
            NewCustomerBody(city.CityId, classification.Id, phone: "", email: ""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var fields = await ValidationFieldsAsync(rejected);
        Assert.Contains("Phone", fields);
        Assert.DoesNotContain("Email", fields);

        var cleared = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}",
            NewCustomerBody(city.CityId, classification.Id, phone: "310 935 2187", email: ""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var withoutEmail = await cleared.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(withoutEmail);
        Assert.Null(withoutEmail.Email);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}",
            NewCustomerBody(
                city.CityId, classification.Id, phone: "604 444 5566", email: "Ventas@Verde.CO"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal("604 444 5566", updated.Phone);
        Assert.Equal("ventas@verde.co", updated.Email);
        Assert.Equal("Calle 10 # 45-12", updated.Address);
        Assert.False(updated.WithRetention);
    }

    // Mismo criterio que withRetention: viaja en el POST/PUT, se guarda y se devuelve tal cual.
    [Fact]
    public async Task CreateAndUpdateRoundTripVatSurplus()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var created = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, classification.Id, vatSurplus: true),
            TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var customer = await created.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.True(customer.VatSurplus);

        var updated = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}",
            NewCustomerBody(city.CityId, classification.Id, vatSurplus: false),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var result = await updated.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.False(result.VatSurplus);
    }

    // El CUC no viaja en el request y el PUT no lo puede pisar con un valor propio ("cuc":
    // "CUC-999999" aca no tiene efecto). Sin cambio de clasificacion, tampoco cambia por si solo.
    [Fact]
    public async Task UpdateKeepsTheCucWhenTheClassificationDoesNotChange()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            new
            {
                name = "Verde Esencial S.A.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                cuc = "CUC-999999",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal(created.Cuc, updated.Cuc);
    }

    [Fact]
    public async Task UpdateAnUnknownCustomerIsNotFound()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{Guid.CreateVersion7()}",
            NewCustomerBody(city.CityId, classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // La otra cara de la unicidad: guardar sin tocar el documento no puede chocar consigo mismo.
    // Una comprobacion escrita con un SELECT ingenuo falla justo aca.
    [Fact]
    public async Task UpdateKeepingItsOwnIdentificationIsAllowed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(city.CityId, classification.Id, name: "Verde Esencial S.A."),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.Equal("Verde Esencial S.A.", customer.Name);
    }

    // La ciudad y la clasificacion se pueden reemplazar en un PUT: un cliente se puede mudar de
    // ciudad o cambiar de categoria. Regla de negocio confirmada: cambiar la clasificacion (el
    // "tamano" del cliente) reescribe unicamente el prefijo del CUC — el departamento y el
    // consecutivo, sus ultimos ocho caracteres, se conservan intactos.
    [Fact]
    public async Task UpdateCanChangeTheCityAndTheClassification()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client, "Mediano", "CLI");
        var newClassification = await CreateClassificationAsync(client, "Grande", "GRA");
        var created = await CreateCustomerAsync(client, cities[0].CityId, classification.Id);
        Assert.NotNull(created.Cuc);
        var originalSuffix = created.Cuc[3..];

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(cities[1].CityId, newClassification.Id, name: created.Name),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal(newClassification.Id, updated.Classification?.Id);
        // La ciudad nueva es la del domicilio; el CUC conserva el departamento de alta.
        Assert.NotNull(updated.City);
        Assert.Equal(cities[1].CityId, updated.City.Id);
        Assert.Equal($"GRA{originalSuffix}", updated.Cuc);
    }

    // El bug que motivo el spec 2026-09-18: marcar otra direccion de la libreta como principal
    // movia el domicilio del cliente. Los campos planos (address/city/department) describen el
    // domicilio y tienen que quedar iguales, en la respuesta y en un GET posterior; addresses[]
    // si cambia de principal.
    [Fact]
    public async Task MakingAnotherAddressPrincipalKeepsTheCustomerAddressAndCity()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, cities[0].CityId, classification.Id);
        var withTwo = await AddAddressAsync(client, created.Id, cities[1].CityId);
        var warehouse = Assert.Single(withTwo.Addresses, address => !address.IsPrincipal);

        var response = await MakeAddressPrincipalAsync(client, created.Id, warehouse.Id);
        var after = await GetAsync(client, created.Id);

        foreach (var customer in new[] { response, after })
        {
            Assert.Equal(created.Address, customer.Address);
            Assert.NotNull(created.City);
            Assert.NotNull(created.Department);
            Assert.NotNull(customer.City);
            Assert.NotNull(customer.Department);
            Assert.Equal(created.City.Id, customer.City.Id);
            Assert.Equal(created.Department.Id, customer.Department.Id);
            Assert.Equal(2, customer.Addresses.Count);
            Assert.Equal(warehouse.Id, customer.Addresses.First().Id);
            Assert.True(customer.Addresses.First().IsPrincipal);
        }
    }

    // Decision 4 del spec: el PUT escribe solo el contacto. La fila principal conserva su calle y
    // su ciudad aunque el domicilio nuevo tenga otras.
    [Fact]
    public async Task UpdateChangesTheCustomerAddressWithoutTouchingTheAddressBook()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cities = await EnsureCitiesAsync(client, 2);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, cities[0].CityId, classification.Id);
        var principal = Assert.Single(created.Addresses);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(cities[1].CityId, classification.Id, address: "Carrera 7 # 71-21"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal("Carrera 7 # 71-21", updated.Address);
        Assert.NotNull(updated.City);
        Assert.NotNull(updated.Department);
        Assert.Equal(cities[1].CityId, updated.City.Id);
        Assert.Equal(cities[1].DepartmentId, updated.Department.Id);
        var stillPrincipal = Assert.Single(updated.Addresses);
        Assert.Equal(principal.Id, stillPrincipal.Id);
        Assert.Equal("Calle 10 # 45-12", stillPrincipal.Address);
        Assert.Equal(cities[0].CityId, stillPrincipal.CityId);
        Assert.True(stillPrincipal.IsPrincipal);
    }

    // Limpiar el domicilio guarda null y no toca la libreta: son dos datos desde el alta.
    [Fact]
    public async Task UpdateClearingTheAddressKeepsTheAddressBook()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);
        var principal = Assert.Single(created.Addresses);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(city.CityId, classification.Id, address: ""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reread = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl()}/{created.Id}", TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.Null(reread.Address);
        var stillPrincipal = Assert.Single(reread.Addresses);
        Assert.Equal(principal.Id, stillPrincipal.Id);
        Assert.Equal("Calle 10 # 45-12", stillPrincipal.Address);
        Assert.True(stillPrincipal.IsPrincipal);
    }

    // El id de otro tenant no se alcanza ni con el permiso puesto: la autorizacion corta antes de
    // consultar el repositorio, asi que responde 403 y no 404 — un 404 confirmaria que existe.
    [Fact]
    public async Task UpdateACustomerOfAnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var mine = CreateManager(factory);
        using var theirs = CreateClient(
            factory, OtherSubjectId, OtherTenantId, CustomersPermissions.CustomerManage);
        var city = await EnsureCityAsync(mine);
        var classification = await CreateClassificationAsync(mine);
        var created = await CreateCustomerAsync(mine, city.CityId, classification.Id);

        var response = await theirs.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewCustomerBody(city.CityId, classification.Id, name: "Robado"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---- Pais ---------------------------------------------------------------------------------
    //
    // El pais decide como se ubica al cliente: con Colombia la ciudad DIVIPOLA (city_id, FK a
    // geography.cities), con cualquier otro la ciudad escrita a mano. DIVIPOLA es el estandar
    // colombiano y no describe ninguna ciudad de afuera.

    [Fact]
    public async Task CreateAForeignCustomerStoresTheHandwrittenCityAndNoDivipolaCity()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        // La ciudad existe igual: el punto es que un cliente de afuera no la usa.
        await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewForeignCustomerBody(classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.Equal("ES", customer.Country);
        Assert.Equal("Madrid", customer.CityName);
        Assert.Null(customer.City);
        Assert.Null(customer.Department);
    }

    [Fact]
    public async Task ASpanishNifRoundTripsThroughPostGetAndPut()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var body = NewForeignCustomerBody(classification.Id, identificationNumber: "12345678Z");

        var created = await client.PostAsJsonAsync(CustomersUrl(), body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        var read = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl()}/{customer.Id}", TestContext.Current.CancellationToken);
        Assert.Equal("NIF", read?.IdentificationType);

        var updated = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}", body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var saved = await updated.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.Equal("NIF", saved?.IdentificationType);
    }

    // Spec 2026-11-28: Costa Rica tiene sus propios documentos; un cliente de allá guarda CED_FIS y lo devuelve igual.
    [Fact]
    public async Task ACostaRicanCedFisRoundTripsThroughPostAndGet()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var body = NewForeignCustomerBody(
            classification.Id, country: "CR", cityName: "San José", name: "Verde Esencial S.A.",
            identificationType: "CED_FIS", identificationNumber: "102340567", address: "Avenida Central 100",
            phone: "+506 2222 3333", email: "compras@verde.cr");

        var created = await client.PostAsJsonAsync(CustomersUrl(), body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        var read = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl()}/{customer.Id}", TestContext.Current.CancellationToken);
        Assert.Equal("CED_FIS", read?.IdentificationType);
        Assert.Equal("CR", read?.Country);
    }

    [Fact]
    public async Task ATaxIdForACostaRicanCustomerIsA422OnIdentificationType()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var body = NewForeignCustomerBody(
            classification.Id, country: "CR", cityName: "San José", identificationType: "TAX_ID",
            identificationNumber: "102340567", phone: "+506 2222 3333");

        var response = await client.PostAsJsonAsync(CustomersUrl(), body, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task AColombianTypeForASpanishCustomerIsA422OnIdentificationType()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewForeignCustomerBody(classification.Id, identificationType: "CC", identificationNumber: "12345678"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(["IdentificationType"], await ValidationFieldsAsync(response));
        Assert.Equal("validation.failed", await ProblemCodeAsync(response));
    }

    // Una fila guardada antes de la regla se sigue leyendo, y la regla sólo le exige corregirse al guardar.
    [Fact]
    public async Task ANonConformingStoredCustomerStillReadsAndIsFixedOnItsNextSave()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var customer = await CreateCustomerAsync(client, city.CityId, classification.Id);
        await ForceIdentificationAsync(connectionString, customer.Id, "ES", "Madrid", "Cc");

        var read = await client.GetAsync($"{CustomersUrl()}/{customer.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var stored = await read.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.Equal("CC", stored?.IdentificationType);

        var rejected = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}",
            NewForeignCustomerBody(classification.Id, identificationType: "CC", identificationNumber: "12345678"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(["IdentificationType"], await ValidationFieldsAsync(rejected));

        var fixedUp = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customer.Id}", NewForeignCustomerBody(classification.Id), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, fixedUp.StatusCode);
    }

    // NIT, CC y CE solo admiten dígitos y separadores: el rechazo llega como validation.failed con la clave del campo.
    [Fact]
    public async Task CreatingACustomerWithALetteredNitIsRejectedOnTheNumber()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, classification.Id, identificationNumber: "ACME SAS"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await ProblemCodeAsync(response));
        Assert.Contains("IdentificationNumber", await ValidationFieldsAsync(response));
    }

    // Una fila guardada antes de la regla se sigue leyendo: la regla solo bloquea al escribir.
    [Fact]
    public async Task AStoredLetteredNitIsStillReadable()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var customer = await CreateCustomerAsync(client, city.CityId, classification.Id);
        await using (var connection = new Npgsql.NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE customers.customers SET identification_number = 'ACME SAS' WHERE id = @id";
            command.Parameters.AddWithValue("id", customer.Id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        }

        var read = await client.GetAsync($"{CustomersUrl()}/{customer.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var stored = await read.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.Equal("ACME SAS", stored?.IdentificationNumber);
    }

    /// <summary>
    /// El CUC es <c>{prefijo}{depto}{consecutivo}</c> y un cliente de afuera no tiene departamento
    /// DIVIPOLA. Van <c>00</c> en ese lugar y **no** se omiten: los ultimos ocho caracteres son la
    /// parte estable con la que <c>Customer.Update</c> reescribe el prefijo al cambiar la
    /// clasificacion y con la que la importacion masiva matchea un cliente existente. Un CUC mas
    /// corto haria que esos ocho se comieran parte del prefijo.
    /// </summary>
    [Fact]
    public async Task AForeignCustomerGetsAZeroedDepartmentInItsCuc()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewForeignCustomerBody(classification.Id),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.Equal($"{classification.Prefix}00000001", customer.Cuc);
    }

    /// <summary>
    /// La libreta de envios es DIVIPOLA (<c>CustomerAddress.CityId</c> es una FK a
    /// <c>geography.cities</c>), asi que un cliente de afuera nace sin fila. No es una perdida
    /// silenciosa: no hay ciudad colombiana que ponerle, y una inventada seria peor.
    /// </summary>
    [Fact]
    public async Task AForeignCustomerIsCreatedWithoutAnAddressBookRow()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewForeignCustomerBody(classification.Id),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        Assert.Empty(customer.Addresses);
    }

    /// <summary>
    /// El 422 tiene que marcar **el campo que esta en pantalla**: el formulario muestra el
    /// combobox de Ciudad o el input de texto segun el pais, y un error apuntado al otro no lo ve
    /// nadie. Es lo unico que <c>customerFieldErrors</c> sabe leer para marcar un input.
    /// </summary>
    [Fact]
    public async Task AForeignCustomerWithoutACityNameMarksThatField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewForeignCustomerBody(classification.Id, cityName: null),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        // La ciudad la exige la politica del tenant (por defecto, al guardar), no el validador.
        Assert.Equal("customers.customer.city_name_required", await ProblemCodeAsync(response));
        // El carril que no aplica no se reclama: pedirle un `cityId` a un cliente de Madrid
        // seria pedirle un dato que no existe.
        Assert.Equal(["CityName"], await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task AColombianCustomerWithoutACityIdMarksThatField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                classificationId = classification.Id,
                withRetention = false,
                vatSurplus = false
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("customers.customer.city_required", await ProblemCodeAsync(response));
        Assert.Equal(["CityId"], await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task ACountryThatIsNotTwoLettersIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewForeignCustomerBody(classification.Id, country: "ESP"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("Country", await ValidationFieldsAsync(response));
    }

    /// <summary>
    /// Los dos carriles son excluyentes y el agregado limpia el que no aplica
    /// (<c>Customer.EnsureValidLocation</c>). Un cuerpo que manda los dos no guarda los dos: eso
    /// dejaria dos respuestas a "donde esta el cliente" sin nada que diga cual gana al pintar la
    /// ficha.
    /// </summary>
    [Fact]
    public async Task UpdateMovingACustomerAbroadDropsItsDivipolaCity()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var created = await CreateCustomerAsync(client, city.CityId, classification.Id);

        var response = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{created.Id}",
            NewForeignCustomerBody(classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal("ES", updated.Country);
        Assert.Equal("Madrid", updated.CityName);
        Assert.Null(updated.City);
        // El CUC no se rehace en un Update: conserva el departamento con el que nacio.
        Assert.Equal(created.Cuc, updated.Cuc);
    }

    /// <summary>Spec 2026-10-26: el tipo de persona viaja en el alta, se lee igual en la ficha y un PUT sin el lo borra.</summary>
    [Fact]
    public async Task PersonTypeRoundTripsThroughPostGetAndPut()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var created = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = false,
                vatSurplus = false,
                personType = "Juridica"
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("Juridica", body.PersonType);
        Assert.Equal("Juridica", (await GetAsync(client, body.Id)).PersonType);

        // El PUT reemplaza el recurso entero: sin personType, queda en null.
        var updated = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{body.Id}",
            NewCustomerBody(city.CityId, classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Null((await GetAsync(client, body.Id)).PersonType);
    }

    [Fact]
    public async Task JuridicaWithCcIsA422OnIdentificationType()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Laura Perez",
                identificationType = "CC",
                identificationNumber = "1020304050",
                phone = "310 935 2187",
                email = "laura@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                classificationId = classification.Id,
                withRetention = false,
                vatSurplus = false,
                personType = "Juridica"
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.person_type_requires_nit", text);
        Assert.Contains("IdentificationType", await ValidationFieldsAsync(response));
    }

    // Spec 2026-10-26, Tarea 8: el ajuste del tenant (en base) llega hasta el 422 del POST, con el mapa por campo.
    [Fact]
    public async Task OnCustomerSaveIsA422OnPersonType()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        await SetTenantPersonTypeRequirementAsync(factory, "OnCustomerSave");

        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            NewCustomerBody(city.CityId, classification.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.person_type_required", text);
        Assert.Contains("PersonType", await ValidationFieldsAsync(response));
    }

    private static object BodyWithoutDocument(
        Guid? cityId, Guid classificationId, string? type = null, string? number = null, string name = "Sin Documento S.A.S.") =>
        new
        {
            name,
            identificationType = type,
            identificationNumber = number,
            phone = "310 935 2187",
            email = "compras@verde.co",
            address = "Calle 10 # 45-12",
            country = "CO",
            cityId,
            classificationId,
            withRetention = false,
            vatSurplus = false
        };

    [Fact]
    public async Task ACustomerWithoutDocumentGetsACucWhenThePolicyAllowsIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        Assert.True(body.GetProperty("isComplete").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("cuc").GetString()));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("identificationType").ValueKind);
    }

    [Fact]
    public async Task TwoCustomersWithoutDocumentCoexist()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var first = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id, name: "Uno"), TestContext.Current.CancellationToken);
        var second = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id, name: "Dos"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    // Ruling P2: un tipo sin numero conserva el codigo que ya daba el dominio.
    [Fact]
    public async Task ATypeWithoutNumberIsA422OnTheNumber()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id, type: "NIT"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("customers.customer.identification_number_required", await ProblemCodeAsync(response));
        Assert.Equal(["IdentificationNumber"], await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task TheDefaultPolicyStillRequiresTheDocument()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("customers.customer.identification_required", await ProblemCodeAsync(response));
        Assert.Equal(
            ["IdentificationNumber", "IdentificationType"],
            (await ValidationFieldsAsync(response)).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task ReenablingThePolicyDoesNotBlockEditingAnOldCustomer()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        await SetTenantCustomerFieldPolicyAsync(factory, false, true, false, true);
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var old = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(null, classification.Id, name: "Antiguo"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, old.StatusCode);
        var oldId = (await old.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
        var withCity = await client.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id, name: "Con ciudad"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, withCity.StatusCode);
        var withCityId = (await withCity.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();

        await SetTenantCustomerFieldPolicyAsync(factory, true, true, true, true);

        var rename = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{oldId}", BodyWithoutDocument(null, classification.Id, name: "Antiguo renombrado"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        // Ruling P4: el cliente que SI tenia ciudad. Borrarla es un cambio, asi que la opcion B la exige.
        var clearCity = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{withCityId}", BodyWithoutDocument(null, classification.Id, name: "Con ciudad"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, clearCity.StatusCode);
        Assert.Equal("customers.customer.city_required", await ProblemCodeAsync(clearCity));
    }

    // ---- Region (provincia guardada, spec 2026-11-23) -----------------------------------------
    //
    // Toda lectura de `region` sale del JSON de la respuesta HTTP, no del DTO: el Response mapea a mano y
    // se come en silencio un campo nuevo.

    private static object ForeignBodyWithRegion(Guid classificationId, Guid? regionId, string country = "ES", string identificationType = "NIF") =>
        new
        {
            name = "Verde Esencial S.L.",
            identificationType,
            identificationNumber = "B-12345678",
            phone = "+34 910 000 000",
            email = "compras@verde.es",
            address = "Calle Gran Via 28",
            country,
            cityName = "Madrid",
            regionId,
            classificationId,
            vatSurplus = false
        };

    [Fact]
    public async Task ForeignCustomerRoundTripsRegion()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var madrid = await MadridRegionIdAsync(client);

        var created = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegion(classification.Id, madrid), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customerId = (await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken))!.Id;
        var json = await client.GetFromJsonAsync<JsonElement>(
            $"{CustomersUrl()}/{customerId}", TestContext.Current.CancellationToken);
        var region = json.GetProperty("region");
        Assert.Equal(madrid, region.GetProperty("id").GetGuid());
        Assert.Equal("Madrid", region.GetProperty("name").GetString());
    }

    [Fact]
    public async Task UpdatingWithoutRegionClearsIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var madrid = await MadridRegionIdAsync(client);
        var created = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegion(classification.Id, madrid), TestContext.Current.CancellationToken);
        var customerId = (await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken))!.Id;

        var updated = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customerId}",
            ForeignBodyWithRegion(classification.Id, regionId: null),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var json = await client.GetFromJsonAsync<JsonElement>(
            $"{CustomersUrl()}/{customerId}", TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("region").ValueKind);
    }

    [Fact]
    public async Task ColombianCustomerWithRegionIs422()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);
        var madrid = await MadridRegionIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                regionId = madrid,
                classificationId = classification.Id
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("RegionId", await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task RegionOfAnotherCountryIs422()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var madrid = await MadridRegionIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegion(classification.Id, madrid, country: "FR", identificationType: "PASAPORTE"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.region_invalid", body, StringComparison.Ordinal);
        Assert.Contains("RegionId", body, StringComparison.Ordinal);
    }

    // ---- Region escrita (regionName, spec 2026-11-29) ------------------------------------------
    //
    // Como la region guardada: toda lectura sale del JSON de la respuesta HTTP, no del DTO.

    private static object ForeignBodyWithRegionName(
        Guid classificationId, string? regionName, string country = "FR", Guid? regionId = null) =>
        new
        {
            name = "Verde Esencial SARL",
            identificationType = "PASAPORTE",
            identificationNumber = "X1234567",
            phone = "+33 1 00 00 00 00",
            email = "compras@verde.fr",
            address = "Rue de Rivoli 1",
            country,
            cityName = "Paris",
            regionId,
            regionName,
            classificationId,
            vatSurplus = false
        };

    [Fact]
    public async Task RegionNameOfACountryWithoutCatalogRoundTripsTrimmed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var created = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegionName(classification.Id, "  Île-de-France "), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customerId = (await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken))!.Id;
        var json = await client.GetFromJsonAsync<JsonElement>(
            $"{CustomersUrl()}/{customerId}", TestContext.Current.CancellationToken);
        Assert.Equal("Île-de-France", json.GetProperty("regionName").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("region").ValueKind);

        var address = await client.PostAsJsonAsync(
            $"{CustomersUrl()}/{customerId}/addresses",
            new { name = "Sede", address = "Rue 2", country = "FR", cityName = "Lyon", regionName = "Auvergne", isPrincipal = false },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, address.StatusCode);
        var withAddress = await address.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Contains(
            withAddress.GetProperty("addresses").EnumerateArray(),
            entry => entry.GetProperty("regionName").ValueKind == JsonValueKind.String
                && entry.GetProperty("regionName").GetString() == "Auvergne");
    }

    [Fact]
    public async Task UpdatingWithoutRegionNameClearsIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var created = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegionName(classification.Id, "Bretagne"), TestContext.Current.CancellationToken);
        var customerId = (await created.Content.ReadFromJsonAsync<CustomerResponse>(TestContext.Current.CancellationToken))!.Id;

        var updated = await client.PutAsJsonAsync(
            $"{CustomersUrl()}/{customerId}", ForeignBodyWithRegionName(classification.Id, null), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var json = await client.GetFromJsonAsync<JsonElement>(
            $"{CustomersUrl()}/{customerId}", TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("regionName").ValueKind);
    }

    [Fact]
    public async Task RegionNameOfACountryWithCatalogIs422OnRegionName()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegionName(classification.Id, "Madrid", country: "ES"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.customer.region_name_not_allowed", body, StringComparison.Ordinal);
        Assert.Contains("RegionName", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RegionNameTogetherWithRegionIdIs422Ambiguous()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var classification = await CreateClassificationAsync(client);
        var madrid = await MadridRegionIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(), ForeignBodyWithRegionName(classification.Id, "Madrid", country: "ES", regionId: madrid), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("customers.region.ambiguous", body, StringComparison.Ordinal);
        Assert.Contains("RegionName", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ColombianCustomerWithRegionNameIs422OnRegionName()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client);

        var response = await client.PostAsJsonAsync(
            CustomersUrl(),
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = city.CityId,
                regionName = "Antioquia",
                classificationId = classification.Id
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("RegionName", await ValidationFieldsAsync(response));
    }
}
