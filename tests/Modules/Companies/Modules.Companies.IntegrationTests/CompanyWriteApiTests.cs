using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Companies.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Companies.IntegrationTests.CompaniesApiHarness;

namespace Modules.Companies.IntegrationTests;

public sealed class CompanyWriteApiTests
{
    private static object CompanyBody(Guid cityId, string name) => new
    {
        name,
        bankAccounts = new[] { BankAccount("CTA-1") },
        taxId = "900.111.222-3",
        country = "CO",
        documentType = "NIT",
        cityId,
    };

    private static HttpRequestMessage PutRequest(Guid companyId, object body, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{CompaniesUrl()}/{companyId}") { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return request;
    }

    // Tarjeta gXTzsqKn, caso 3: el PUT de una empresa lleva la versión que la pantalla cargó; sin ella gana la última escritura.
    [Fact]
    public async Task PutWithoutIfMatchReturns428()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var company = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        var body = CompanyBody(await EnsureCityIdAsync(client), "Sin versión");
        using var request = PutRequest(company.Id, body, ifMatch: null);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_put_sin_if_match_devuelve_428.json", request, body, response);
        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Contains("precondition.if_match_required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PutWithAStaleVersionReturns412AndChangesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var company = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        var cityId = await EnsureCityIdAsync(client);
        // Otra persona guarda primero: la versión que esta pantalla cargó ya es vieja.
        Assert.Equal(HttpStatusCode.OK, (await PutCompanyAsync(client, company.Id, CompanyBody(cityId, "Guardada por otra persona"))).StatusCode);
        var body = CompanyBody(cityId, "Con la versión vieja");
        using var request = PutRequest(company.Id, body, $"\"{company.Version}\"");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_put_version_vieja_devuelve_412.json", request, body, response);
        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Contains("concurrency.conflict", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var reread = await client.GetFromJsonAsync<CompanyResponse>($"{CompaniesUrl()}/{company.Id}", TestContext.Current.CancellationToken);
        Assert.Equal("Guardada por otra persona", reread!.Name);
    }

    [Fact]
    public async Task PutWithTheCurrentVersionReturns200WithTheNewVersionAndETag()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var company = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        var body = CompanyBody(await EnsureCityIdAsync(client), "Con la versión vigente");
        using var request = PutRequest(company.Id, body, $"\"{company.Version}\"");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Companies_put_con_if_match_devuelve_200.json", request, body, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CompanyResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal("Con la versión vigente", updated.Name);
        Assert.True(updated.Version > company.Version);
        Assert.Equal($"\"{updated.Version}\"", response.Headers.ETag?.Tag);
    }

    [Fact]
    public async Task GetCompanyReturnsItsVersion()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var company = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        var detail = await client.GetFromJsonAsync<CompanyResponse>($"{CompaniesUrl()}/{company.Id}", TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.True(company.Version > 0);
        Assert.Equal(company.Version, detail.Version);
    }

    [Fact]
    public async Task CreateReturnsCreatedWithTheLocationOfTheNewCompany()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
                phone = "310 555 1122",
                email = "Contacto@Andes.CO",
                address = "Calle 80 # 45-12, Bogota"
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.True(company.IsActive);
        // Normalizado por el dominio: el correo baja a minusculas, y la ruta del Location es la
        // tenant-scoped, no la especulativa que el consumidor llamaba antes.
        Assert.Equal("contacto@andes.co", company.Email);
        Assert.Equal(
            $"{CompaniesUrl()}/{company.Id}",
            response.Headers.Location?.ToString());
    }

    // La coleccion viaja completa de vuelta, en el orden en que se mando: es lo que el formulario
    // vuelve a pintar al editar, y un orden que no se conserva se lee como si el usuario hubiera
    // cargado otra cosa.
    [Fact]
    public async Task CreateStoresEveryAccountInOrder()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[]
                {
                    BankAccount("CTA-000123"),
                    BankAccount("CTA-000456", bankName: "Davivienda", currency: "usd")
                },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.Collection(
            company.BankAccounts,
            first =>
            {
                Assert.Equal("Bancolombia", first.BankName);
                Assert.Equal("CTA-000123", first.AccountNumber);
                Assert.Equal("COP", first.Currency);
            },
            second =>
            {
                Assert.Equal("Davivienda", second.BankName);
                Assert.Equal("CTA-000456", second.AccountNumber);
                // Normalizada a mayusculas por el dominio, como la moneda de catalogo.
                Assert.Equal("USD", second.Currency);
            });
    }

    /// <summary>
    /// Lo que reemplazo a <c>IX_companies_tenant_account_number</c>: el duplicado que se rechaza es
    /// el de **la misma empresa**, no el del tenant.
    ///
    /// Y sale con el mapa <c>errors</c>, no como codigo de dominio suelto. Si solo lo atajara el
    /// dominio, el formulario mostraria "revisa los datos marcados" sin marcar ninguna fila — que
    /// para una lista repetible es lo mismo que no decir nada.
    /// </summary>
    [Fact]
    public async Task CreateRejectsTheSameAccountTwiceInOneCompany()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[]
                {
                    BankAccount("CTA-000123"),
                    // Solo difiere en espacios y en la caja del banco. Comparar sin normalizar
                    // dejaria pasar las dos.
                    BankAccount("  CTA-000123  ", bankName: " bancolombia ")
                },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("BankAccounts", await ValidationFieldsAsync(response));
    }

    // La contracara, y el cambio de contrato de EMP-08: dos empresas del mismo tenant **si** pueden
    // compartir numero de cuenta. Antes esto era un 422; el indice unico que lo prohibia no salia
    // de RF-091, que solo pide registrar el numero.
    [Fact]
    public async Task CreateAllowsAnAccountNumberAnotherCompanyAlreadyUses()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);
        await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Otra Empresa S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "830.222.333-4",
                country = "CO",
                documentType = "NIT",
                cityId,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // El mismo numero en otro banco no es un duplicado: son dos cuentas reales. Que la clave sea la
    // terna y no el numero solo es lo que hace util a la pantalla.
    [Fact]
    public async Task CreateAllowsTheSameNumberInAnotherBank()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[]
                {
                    BankAccount("CTA-000123", bankName: "Bancolombia"),
                    BankAccount("CTA-000123", bankName: "Davivienda")
                },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.Equal(2, company.BankAccounts.Count);
    }

    // Spec 2026-11-17 §4.1 y §5.1: una empresa puede existir sin cuentas, y sin "chargesVat" en el
    // cuerpo cobra IVA, para que un frontend que todavía no manda el campo no lo apague.
    [Fact]
    public async Task CreatesACompanyWithoutBankAccountsThatChargesVatByDefault()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = Array.Empty<object>(),
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.True(company.ChargesVat);
        Assert.Empty(company.BankAccounts);
    }

    // Ausente en el PUT conserva lo guardado: un frontend viejo no puede prender el IVA que el
    // nuevo apagó (decisión del plan 2026-11-17).
    [Fact]
    public async Task UpdateWithoutChargesVatKeepsTheStoredValue()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);
        var created = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = Array.Empty<object>(),
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
                chargesVat = false,
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var company = await created.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.False(company.ChargesVat);

        var updated = await PutCompanyAsync(client, company.Id, new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = Array.Empty<object>(),
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var reread = await client.GetFromJsonAsync<CompanyResponse>(
            $"{CompaniesUrl()}/{company.Id}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.False(reread.ChargesVat);
    }

    [Fact]
    public async Task TheListReturnsChargesVat()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        var body = await client.GetStringAsync(CompaniesUrl(), TestContext.Current.CancellationToken);

        using var document = JsonDocument.Parse(body);
        var item = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        Assert.True(item.GetProperty("chargesVat").GetBoolean());
    }

    // La lista ausente del JSON llega como null y no como lista vacia. Sin la regla NotEmpty
    // llegaria al dominio como null y saldria como 500 en vez de 422.
    [Fact]
    public async Task CreateWithTheAccountListMissingIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new { name = "Andes Logistica S.A.S.", taxId = "900.111.222-3" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("BankAccounts", await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task CreateWithoutTheManagePermissionIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateClient(
            factory, SubjectId, TenantId, CompaniesPermissions.CompanyRead);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes",
                bankAccounts = new[] { BankAccount("CTA-1") },
                taxId = "900-1",
                country = "CO",
                documentType = "NIT",
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// El handler autoriza **antes** de validar. Este llamador tiene el permiso pero para otro
    /// tenant, y manda un cuerpo invalido: si el orden estuviera al reves se llevaria el mapa de
    /// errores por campo —la forma del contrato— antes de que nadie le diga que no. Lo encontro
    /// la revision de riesgo de CAT-02.
    /// </summary>
    [Fact]
    public async Task CreateForAnotherTenantIsForbiddenBeforeTheBodyIsValidated()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateClient(
            factory, OtherSubjectId, OtherTenantId, CompaniesPermissions.CompanyManage);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new { name = "", bankAccounts = Array.Empty<object>(), taxId = "" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.DoesNotContain("errors", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// El 422 de validacion tiene que traer el mapa <c>errors</c> con los nombres en PascalCase.
    /// Es el unico 422 que el formulario sabe leer: <c>companyFieldErrors</c> descarta el resto,
    /// y sin el mapa el input queda sin marcar. Es la trampa de <c>register-tenant</c>.
    /// </summary>
    [Fact]
    public async Task CreateWithInvalidFieldsReturnsThePerFieldErrorMap()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "",
                bankAccounts = new[] { BankAccount("CTA-1") },
                taxId = "",
                country = "CO",
                documentType = "NIT",
                email = "no-es-un-correo"
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("Name", fields);
        Assert.Contains("TaxId", fields);
        Assert.Contains("Email", fields);
    }

    /// <summary>
    /// El error de una fila llega **indexado**: <c>BankAccounts[1].Currency</c>, no
    /// <c>Currency</c>.
    ///
    /// Es lo que distingue marcar la fila correcta de marcar cualquiera. Con un nombre plano el
    /// formulario no tiene forma de saber cual de las cinco cuentas tiene la moneda mal, y pintar
    /// el error en la primera es peor que no pintarlo: manda a corregir un campo que esta bien.
    /// </summary>
    [Fact]
    public async Task CreateReportsTheFailingAccountByItsIndex()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[]
                {
                    BankAccount("CTA-000123"),
                    BankAccount("CTA-000456", currency: "PESOS"),
                    BankAccount("CTA-000789", bankName: "")
                },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("BankAccounts[1].Currency", fields);
        Assert.Contains("BankAccounts[2].BankName", fields);
    }

    // Spec D6: the account currency must be a catalogue code. EUR is in the catalogue, so it is
    // accepted now; MXN is a well-formed ISO code the catalogue lacks, and it fails on its own row.
    [Fact]
    public async Task CreateAcceptsABankAccountInAnotherCatalogueCurrency()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000123", currency: "eur") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.Equal("EUR", Assert.Single(company.BankAccounts).Currency);
    }

    [Fact]
    public async Task CreateRejectsABankAccountCurrencyOutsideTheCatalogue()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000123", currency: "MXN") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("BankAccounts[0].Currency", fields);
    }

    // Vacio es ausente para un campo opcional: el formulario manda "" cuando el usuario borra el
    // input, y rechazarlo bloquearia el alta de una empresa que legitimamente no tiene correo.
    [Fact]
    public async Task CreateAcceptsBlankOptionalFieldsAndStoresThemAsNull()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
                phone = "",
                email = "",
                address = ""
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.Null(company.Phone);
        Assert.Null(company.Email);
        Assert.Null(company.Address);
    }

    // El PUT reemplaza el recurso entero: un campo ausente se **limpia**. Una implementacion que
    // ignore los null "para no pisar" deja campos imborrables y pasa todas las demas pruebas.
    [Fact]
    public async Task UpdateClearsTheOptionalFieldsThatArriveNull()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);
        var created = await CreateCompanyAsync(
            client,
            "Andes Logistica S.A.S.",
            "CTA-000123",
            phone: "310 555 1122",
            email: "contacto@andes.co",
            address: "Calle 80 # 45-12");

        var response = await PutCompanyAsync(client, created.Id, new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.Null(company.Phone);
        Assert.Null(company.Email);
        Assert.Null(company.Address);
    }

    /// <summary>
    /// Quitar una cuenta es mandar el PUT sin ella. La coleccion se reemplaza entera, igual que los
    /// tres opcionales, y esta prueba es la que impide que alguien la implemente como "agregar lo
    /// que llega" — que pasaria todas las demas y dejaria cuentas imborrables.
    /// </summary>
    [Fact]
    public async Task UpdateReplacesTheWholeAccountCollection()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var created = await client.PostAsJsonAsync(
            CompaniesUrl(),
            new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[]
                {
                    BankAccount("CTA-000123"),
                    BankAccount("CTA-000456", bankName: "Davivienda"),
                    BankAccount("CTA-000789", bankName: "BBVA")
                },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            },
            TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var company = await created.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);

        var response = await PutCompanyAsync(client, company.Id, new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = new[] { BankAccount("CTA-000456", bankName: "Davivienda") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        var account = Assert.Single(updated.BankAccounts);
        Assert.Equal("CTA-000456", account.AccountNumber);

        // Y que persista, no solo que lo diga la respuesta del PUT: un GET posterior lee de la base
        // y no de la instancia que quedo en memoria.
        var reread = await client.GetFromJsonAsync<CompanyResponse>(
            $"{CompaniesUrl()}/{company.Id}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.Equal("CTA-000456", Assert.Single(reread.BankAccounts).AccountNumber);
    }

    [Fact]
    public async Task UpdateCanRemoveEveryAccount()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123", cityId: cityId);

        var response = await PutCompanyAsync(client, created.Id, new
            {
                name = "Andes Logistica S.A.S.",
                bankAccounts = Array.Empty<object>(),
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reread = await client.GetFromJsonAsync<CompanyResponse>(
            $"{CompaniesUrl()}/{created.Id}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.Empty(reread.BankAccounts);
    }

    [Fact]
    public async Task UpdateAnUnknownCompanyIsNotFound()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await PutCompanyAsync(
            client,
            Guid.CreateVersion7(),
            new
            {
                name = "Andes",
                bankAccounts = new[] { BankAccount("CTA-1") },
                taxId = "900-1",
                country = "CO",
                documentType = "NIT",
                cityId,
            });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Guardar sin tocar las cuentas no puede chocar consigo misma. Una comprobacion de unicidad
    // escrita con un SELECT ingenuo falla justo aca.
    [Fact]
    public async Task UpdateKeepingItsOwnAccountsIsAllowed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        var response = await PutCompanyAsync(client, created.Id, new
            {
                name = "Andes Logistica S.A.",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var company = await response.Content.ReadFromJsonAsync<CompanyResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(company);
        Assert.Equal("Andes Logistica S.A.", company.Name);
    }

    // El id de otro tenant no se alcanza ni con el permiso puesto: la autorizacion corta antes de
    // consultar el repositorio, asi que responde 403 y no 404 — un 404 confirmaria que existe.
    [Fact]
    public async Task UpdateACompanyOfAnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var mine = CreateManager(factory);
        using var theirs = CreateClient(
            factory, OtherSubjectId, OtherTenantId, CompaniesPermissions.CompanyManage);
        var created = await CreateCompanyAsync(mine, "Andes Logistica S.A.S.", "CTA-000123");

        var response = await PutCompanyAsync(theirs, created.Id, new
            {
                name = "Robada",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "900-1",
                country = "CO",
                documentType = "NIT",
            });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---- Pais y tipo de documento (spec 2026-11-07, §6) ----

    [Fact]
    public async Task PostSpanishCompanyWithNif()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, SpanishBody());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.Equal("ES", json.RootElement.GetProperty("country").GetString());
        Assert.Equal("NIF", json.RootElement.GetProperty("documentType").GetString());
        Assert.Equal("Madrid", json.RootElement.GetProperty("cityName").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("city").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("department").ValueKind);
    }

    // Spec 2026-11-28: CED_JUR pasa por CK_companies_document_type, que la migración amplió; sin ella la base rechaza el insert.
    [Theory]
    [InlineData("CED_JUR", "3101123456")]
    [InlineData("CED_FIS", "102340567")]
    [InlineData("DIMEX", "155812345678")]
    public async Task PostCostaRicanCompanyWithItsLocalDocument(string documentType, string taxId)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, new
        {
            name = "Distribuidora Tica S.A.",
            bankAccounts = new[] { BankAccount("CR-000123") },
            taxId,
            country = "CR",
            documentType,
            cityName = "San José"
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.Equal("CR", json.RootElement.GetProperty("country").GetString());
        Assert.Equal(documentType, json.RootElement.GetProperty("documentType").GetString());
    }

    [Fact]
    public async Task PostCostaRicanCompanyWithTaxIdIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, new
        {
            name = "Distribuidora Tica S.A.",
            bankAccounts = new[] { BankAccount("CR-000123") },
            taxId = "3101123456",
            country = "CR",
            documentType = "TAX_ID",
            cityName = "San José"
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("DocumentType", await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task PostColombiaWithoutCityId()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, new
        {
            name = "Andes S.A.S.",
            bankAccounts = new[] { BankAccount("CTA-000123") },
            taxId = "900.111.222-3",
            country = "CO",
            documentType = "NIT"
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("CityId", await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task PostSpainWithNit()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, new
        {
            name = "Iberia S.L.",
            bankAccounts = new[] { BankAccount("ES-000123") },
            taxId = "123456789",
            country = "ES",
            documentType = "NIT",
            cityName = "Madrid"
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("DocumentType", await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task PostUsWithoutCityName()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, new
        {
            name = "Acme Inc.",
            bankAccounts = new[] { BankAccount("US-000123") },
            taxId = "12-3456789",
            country = "US",
            documentType = "TAX_ID"
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("CityName", await ValidationFieldsAsync(response));
    }

    // La ventana del frontend viejo se cerró el 2026-11-08 (decisión del owner): un cuerpo sin
    // país ni tipo de documento ya no se resuelve a Colombia/NIT ni al país guardado, se rechaza
    // con el mapa de errores en los dos campos.
    [Fact]
    public async Task PostWithoutCountryOrDocumentTypeIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await PostRawAsync(client, new
        {
            name = "Andes S.A.S.",
            bankAccounts = new[] { BankAccount("CTA-000123") },
            taxId = "900.111.222-3",
            cityId
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("Country", fields);
        Assert.Contains("DocumentType", fields);
    }

    [Fact]
    public async Task PutWithoutCountryOrDocumentTypeIsRejectedAndLeavesTheCompanyUnchanged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateSpanishAsync(client);

        var response = await PutCompanyAsync(client, created, new
            {
                name = "Iberia Renombrada S.L.",
                bankAccounts = new[] { BankAccount("ES-000123") },
                taxId = "B12345678",
                cityName = "Madrid"
            });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var fields = await ValidationFieldsAsync(response);
        Assert.Contains("Country", fields);
        Assert.Contains("DocumentType", fields);

        var stored = await client.GetAsync(
            $"{CompaniesUrl()}/{created}", TestContext.Current.CancellationToken);
        using var json = await ReadJsonAsync(stored);
        Assert.Equal("Iberia S.L.", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("ES", json.RootElement.GetProperty("country").GetString());
        Assert.Equal("NIF", json.RootElement.GetProperty("documentType").GetString());
    }

    [Fact]
    public async Task PutColombiaToUsClearsCityIdInTheDatabase()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes S.A.S.", "CTA-000123");

        var response = await PutCompanyAsync(client, created.Id, new
            {
                name = "Andes Inc.",
                bankAccounts = new[] { BankAccount("CTA-000123") },
                taxId = "12-3456789",
                country = "US",
                documentType = "TAX_ID",
                cityName = "Miami"
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var select = new NpgsqlCommand(
            "SELECT city_id FROM companies.companies WHERE id = @id", connection);
        select.Parameters.AddWithValue("id", created.Id);
        var cityId = await select.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        Assert.True(cityId is null or DBNull);
    }

    [Fact]
    public async Task PutUsToColombiaWithoutCityId()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateUsAsync(client);

        var response = await PutCompanyAsync(client, created, new
            {
                name = "Acme Inc.",
                bankAccounts = new[] { BankAccount("US-000123") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT"
            });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("CityId", await ValidationFieldsAsync(response));
    }

    // El pais llega en cualquier caja o con espacios; el validador y el dominio lo normalizan, y la
    // busqueda de ciudad del handler tiene que coincidir con ellos.
    [Fact]
    public async Task PostLowerCaseColombiaWithUnknownCityIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await PostRawAsync(client, new
        {
            name = "Andes S.A.S.",
            bankAccounts = new[] { BankAccount("CTA-000123") },
            taxId = "900.111.222-3",
            country = "co",
            documentType = "NIT",
            cityId = Guid.CreateVersion7()
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "companies.company.city_not_found",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PostPaddedLowerCaseColombiaResolvesTheCity()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);

        var response = await PostRawAsync(client, new
        {
            name = "Andes S.A.S.",
            bankAccounts = new[] { BankAccount("CTA-000123") },
            taxId = "900.111.222-3",
            country = " co ",
            documentType = "NIT",
            cityId
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.Equal("CO", json.RootElement.GetProperty("country").GetString());
        Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("city").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("department").ValueKind);
    }

    // ---- Region (provincia guardada, spec 2026-11-23) ----
    //
    // Toda lectura de `region` sale del JSON de la respuesta HTTP, no del DTO: el Response mapea a mano y se come en
    // silencio un campo nuevo.

    private static object SpanishBodyWithRegion(Guid? regionId, string country = "ES", string documentType = "NIF") => new
    {
        name = "Iberia S.L.",
        bankAccounts = new[] { BankAccount("ES-000123") },
        taxId = "B12345678",
        country,
        documentType,
        cityName = "Madrid",
        regionId
    };

    [Fact]
    public async Task ForeignCompanyRoundTripsRegion()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var madrid = await MadridRegionIdAsync(client);

        var created = await PostRawAsync(client, SpanishBodyWithRegion(madrid));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await ReadJsonAsync(created);
        var companyId = createdJson.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(madrid, createdJson.RootElement.GetProperty("region").GetProperty("id").GetGuid());
        var json = await client.GetFromJsonAsync<JsonElement>(
            $"{CompaniesUrl()}/{companyId}", TestContext.Current.CancellationToken);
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
        var madrid = await MadridRegionIdAsync(client);
        var created = await PostRawAsync(client, SpanishBodyWithRegion(madrid));
        using var createdJson = await ReadJsonAsync(created);
        var companyId = createdJson.RootElement.GetProperty("id").GetGuid();

        var updated = await PutCompanyAsync(client, companyId, SpanishBodyWithRegion(regionId: null));

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var json = await client.GetFromJsonAsync<JsonElement>(
            $"{CompaniesUrl()}/{companyId}", TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("region").ValueKind);
    }

    [Fact]
    public async Task ColombianCompanyWithRegionIs422()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var cityId = await EnsureCityIdAsync(client);
        var madrid = await MadridRegionIdAsync(client);

        var response = await PostRawAsync(client, new
        {
            name = "Andes S.A.S.",
            bankAccounts = new[] { BankAccount("CTA-000123") },
            taxId = "900.111.222-3",
            country = "CO",
            documentType = "NIT",
            cityId,
            regionId = madrid
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("RegionId", await ValidationFieldsAsync(response));
    }

    [Fact]
    public async Task RegionOfAnotherCountryIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var madrid = await MadridRegionIdAsync(client);

        var response = await PostRawAsync(client, SpanishBodyWithRegion(madrid, country: "FR", documentType: "TAX_ID"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "companies.company.region_invalid",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal);
    }

    // GET /countries/CO/regions devuelve departamentos, asi que el frontend puede conservar uno al cambiar de pais.
    [Fact]
    public async Task DepartmentIdAsRegionIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var department = await ColombianDepartmentRegionIdAsync(client);

        var response = await PostRawAsync(client, SpanishBodyWithRegion(department));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "companies.company.region_invalid",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal);
    }

    private static object SpanishBody() => new
    {
        name = "Iberia S.L.",
        bankAccounts = new[] { BankAccount("ES-000123") },
        taxId = "B12345678",
        country = "ES",
        documentType = "NIF",
        cityName = "Madrid"
    };

    private static Task<HttpResponseMessage> PostRawAsync(HttpClient client, object body) =>
        client.PostAsJsonAsync(CompaniesUrl(), body, TestContext.Current.CancellationToken);

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken));

    private static async Task<Guid> CreateSpanishAsync(HttpClient client)
    {
        var response = await PostRawAsync(client, SpanishBody());
        response.EnsureSuccessStatusCode();
        using var json = await ReadJsonAsync(response);
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateUsAsync(HttpClient client)
    {
        var response = await PostRawAsync(client, new
        {
            name = "Acme Inc.",
            bankAccounts = new[] { BankAccount("US-000123") },
            taxId = "12-3456789",
            country = "US",
            documentType = "TAX_ID",
            cityName = "Miami"
        });
        response.EnsureSuccessStatusCode();
        using var json = await ReadJsonAsync(response);
        return json.RootElement.GetProperty("id").GetGuid();
    }
}
