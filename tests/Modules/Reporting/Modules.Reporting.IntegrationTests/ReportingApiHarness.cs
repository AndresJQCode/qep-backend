using Qep.Testing;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Customers.Application;
using Modules.Pos.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Reporting.Application;
using Modules.Storage.Application;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Modules.Reporting.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de integracion de Reporting. Una copia por modulo, no
/// por archivo: ajustar una configuracion en un solo lugar es justamente lo que hace que los
/// cuatro reportes se prueben contra el mismo host.
///
/// Reporting no escribe nada, asi que **todo lo que lee lo tiene que sembrar otro modulo**. Y
/// sembrarlo por SQL no alcanzaria: <c>advisorName</c> se resuelve
/// <c>Quotation.AdvisorId</c> → <c>Membership.UserId</c> → <c>User.Email</c>, y eso exige una
/// membresia <c>Active</c> de verdad. La unica forma de conseguirla sin la vuelta completa de
/// login de Google es <c>POST /api/v1/auth/register-tenant</c>, igual que hace el harness de
/// Quotations.
/// </summary>
internal static class ReportingApiHarness
{
    /// <summary>31 de diciembre de 2026 a las 23:00 en Bogotá, que en UTC ya es 2027: la frontera
    /// de la spec 2026-09-17. Todo lo que se siembra con este reloj cae en diciembre para el tenant y
    /// en enero para UTC.</summary>
    public static readonly DateTimeOffset NewYearsEveInBogota = new(2027, 1, 1, 4, 0, 0, TimeSpan.Zero);

    /// <summary>El huso con el que nacen los tenants de este harness (ver
    /// <see cref="RegisterTenantAsync"/>).</summary>
    public static readonly TimeZoneInfo BogotaTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    /// <summary>
    /// El "hoy" del tenant, que desde la spec 2026-09-17 es quien decide qué entra en un rango y en
    /// qué mes cae una fila. Derivarlo de <c>DateTime.UtcNow</c> no es lo mismo: Bogotá es UTC-5,
    /// así que entre las 19:00 locales y la medianoche la fecha UTC ya es la de mañana, y un rango
    /// que termina en "hoy" de UTC se sale del día del tenant. Las pruebas que fijan el reloj con
    /// <see cref="NewYearsEveInBogota"/> no necesitan esto: ya son deterministas.
    /// </summary>
    public static DateOnly TodayInBogota() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BogotaTimeZone).DateTime);

    public static string ReportsUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/reports";

    /// <summary>
    /// Todo lo que hace falta para sembrar (cliente, producto, cotizacion, pedido, cambio de
    /// precio) **y ademas** leer los cuatro reportes.
    ///
    /// El stub de desarrollo concede solo los permisos de tenancy por defecto, asi que cada uno
    /// de estos tiene que viajar en <c>X-Permissions</c> — si no, el 403 que devuelve una prueba
    /// viene del permiso de siembra que falta y no de lo que cree estar probando.
    /// </summary>
    public static readonly string[] ManagerPermissions =
    [
        QuotationsPermissions.QuotationRead,
        QuotationsPermissions.QuotationManage,
        OrdersPermissions.OrderRead,
        OrdersPermissions.OrderManage,
        CustomersPermissions.CustomerRead,
        CustomersPermissions.CustomerManage,
        CustomersPermissions.ClassificationRead,
        CustomersPermissions.ClassificationManage,
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        // Convertir en pedido exige cuenta de cobro, y la cuenta sale de una empresa: sembrar un
        // pedido pasa por la API de Companies.
        CompaniesPermissions.CompanyRead,
        CompaniesPermissions.CompanyManage,
        StoragePermissions.FileUpload,
        StoragePermissions.FileRead,
        ReportingPermissions.OrdersRead,
        ReportingPermissions.QuotationRead,
        ReportingPermissions.PriceChangeRead,
        ReportingPermissions.CustomerRead,
        // Quien administra ve a todos los asesores. Sin este, el handler acota los reportes de
        // pedidos y cotizaciones al asesor que llama (decisión 2026-09-24).
        ReportingPermissions.AllAdvisorsRead
    ];

    /// <summary>
    /// Lo que siembra y lee el reporte de margen (spec 2026-11-10): escribir el costo de las variantes,
    /// marcar pagado, desmarcar y anular un pedido, y leer el reporte.
    /// </summary>
    public static readonly string[] MarginPermissions =
    [
        .. ManagerPermissions,
        CatalogPermissions.ProductCostManage,
        ReportingPermissions.MarginRead,
        OrdersPermissions.OrderApprove,
        OrdersPermissions.OrderCancel,
    ];

    /// <summary>Los de <see cref="ManagerPermissions"/> menos
    /// <see cref="ReportingPermissions.AllAdvisorsRead"/>: una asesora que siembra y lee sus
    /// reportes, pero sólo ve lo suyo.</summary>
    public static readonly string[] OwnAdvisorPermissions =
        [.. ManagerPermissions.Where(permission => permission != ReportingPermissions.AllAdvisorsRead)];

    /// <summary>Los mismos permisos de siembra, sin **ninguno** de los de Reporting: es lo
    /// que necesita una prueba de 403 por permiso faltante para que el 403 venga del permiso que
    /// se esta probando.</summary>
    public static readonly string[] SeedOnlyPermissions =
        [.. ManagerPermissions.Where(permission =>
            !permission.StartsWith("reporting.", StringComparison.Ordinal))];

    public static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        return await MigratedPostgres.StartAsync(
            async connectionString =>
            {
                await using var factory = new QepApiFactory(connectionString);
                _ = factory.Services;
            },
            TestContext.Current.CancellationToken);
    }

    public static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    /// <summary>Registra un tenant nuevo para conseguir una Membership de dueño ya en Active, y
    /// devuelve un cliente autenticado como ese dueño. <c>OwnerEmail</c> vuelve porque es el
    /// valor que los reportes muestran en <c>advisorName</c>/<c>changedByName</c>: el nombre de la
    /// membresía llega al PDF y al listado de cotizaciones, no a los reportes (spec 2026-09-11,
    /// D1).</summary>
    public static async Task<RegisteredTenant> RegisterTenantAsync(
        QepApiFactory factory, params string[] permissions)
    {
        var email = $"owner-{Guid.CreateVersion7():N}@example.com";
        using var bootstrap = CreateClient(
            factory, Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString());
        bootstrap.DefaultRequestHeaders.Add("X-Email", email);
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");

        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Reporting Test Org",
                slug = $"org-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var registered = await response.Content.ReadFromJsonAsync<RegisterTenantResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);

        var client = CreateClient(
            factory, registered.OwnerUserId.ToString(), registered.TenantId.ToString(), permissions);
        return new RegisteredTenant(registered.TenantId, registered.OwnerUserId, email, client);
    }

    /// <summary>
    /// Una segunda asesora con membresía <c>Active</c> en el tenant: la invita el dueño y ella
    /// acepta el link, igual que en <c>InvitationApiTests</c>. Hace falta la vuelta completa y no
    /// un INSERT porque cotizar exige una membresía activa de verdad (la cotización graba su
    /// <c>MemberId</c> como asesor).
    ///
    /// El token plano no vive en ninguna tabla: se pesca del payload del evento de outbox, el único
    /// lugar por donde viaja rumbo al correo.
    /// </summary>
    private static readonly string[] AdvisorRole = ["advisor"];

    public static async Task<InvitedAdvisor> InviteActiveAdvisorAsync(
        QepApiFactory factory,
        PostgreSqlContainer database,
        RegisteredTenant tenant,
        params string[] permissions)
    {
        // Quien invita tiene que tener lo que concede (techo de privilegios): el dueño declara los permisos de admin.
        using var owner = CreateClient(
            factory, tenant.OwnerUserId.ToString(), tenant.TenantId.ToString(),
            [.. StubPermissions.Admin(factory.Services)]);
        var email = $"advisor-{Guid.CreateVersion7():N}@example.com";
        var invited = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/memberships",
            new { email, displayName = "Asesora Invitada", roles = AdvisorRole },
            TestContext.Current.CancellationToken);
        invited.EnsureSuccessStatusCode();
        var membership = await invited.Content.ReadFromJsonAsync<InvitedMembershipDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(membership);

        var token = await FindInvitationTokenAsync(database, membership.Id);
        using var accepting = CreateClient(
            factory, membership.UserId.ToString(), tenant.TenantId.ToString());
        var accepted = await accepting.PostAsync(
            $"/api/v1/invitations/{token}/accept",
            content: null,
            TestContext.Current.CancellationToken);
        accepted.EnsureSuccessStatusCode();

        var client = CreateClient(
            factory, membership.UserId.ToString(), tenant.TenantId.ToString(), permissions);
        return new InvitedAdvisor(membership.Id, membership.UserId, email, client);
    }

    private static async Task<string> FindInvitationTokenAsync(
        PostgreSqlContainer database, Guid membershipId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT payload::text FROM platform.outbox_messages
            WHERE event_name = 'tenancy.membership-invited.v1'
              AND payload::text LIKE '%' || @membershipId || '%'
            ORDER BY occurred_at DESC
            LIMIT 1
            """,
            connection);
        command.Parameters.AddWithValue("membershipId", membershipId.ToString());
        var payload = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
        Assert.NotNull(payload);

        using var document = JsonDocument.Parse(payload);
        var token = document.RootElement.GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token;
    }

    public static async Task<Guid> EnsureCityIdAsync(HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<GeographyDepartmentDto>>(
            "/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);
        Assert.NotEmpty(departments);

        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<GeographyCityDto>>(
                $"/api/v1/cities?departmentId={department.Id}",
                TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                return cities[0].Id;
            }
        }

        throw new InvalidOperationException(
            "No seeded DIVIPOLA department has at least one city.");
    }

    public sealed record CityInDepartment(Guid CityId, Guid DepartmentId);

    /// <summary>Dos ciudades de departamentos distintos, en el orden en que la API devuelve los
    /// departamentos: la primera es la misma que <see cref="EnsureCityIdAsync"/>, asi que un
    /// cliente creado con <see cref="CreateActiveCustomerAsync"/> vive en <c>First</c>.</summary>
    public static async Task<(CityInDepartment First, CityInDepartment Second)> EnsureCityIdsInTwoDepartmentsAsync(
        HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<GeographyDepartmentDto>>(
            "/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);

        var found = new List<CityInDepartment>();
        foreach (var department in departments)
        {
            if (found.Count == 2)
            {
                break;
            }

            var cities = await client.GetFromJsonAsync<List<GeographyCityDto>>(
                $"/api/v1/cities?departmentId={department.Id}",
                TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                found.Add(new CityInDepartment(cities[0].Id, department.Id));
            }
        }

        if (found.Count < 2)
        {
            throw new InvalidOperationException(
                "Fewer than two seeded DIVIPOLA departments have at least one city.");
        }

        return (found[0], found[1]);
    }

    /// <summary>Agrega una direccion de envio a la libreta del cliente y la marca principal
    /// (<c>POST /customers/{id}/addresses</c>). Devuelve el id de la fila nueva. Es la operacion
    /// que antes del spec 2026-09-18 movia el domicilio del cliente.</summary>
    public static async Task<Guid> AddPrincipalAddressAsync(
        HttpClient client,
        Guid tenantId,
        Guid customerId,
        Guid cityId,
        string address = "Carrera 7 # 71-21")
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers/{customerId}/addresses",
            new { name = "Oficina", address, cityId, isPrincipal = true },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return Assert.Single(customer.Addresses, item => item.IsPrincipal).Id;
    }

    public static async Task<Guid> CreateClassificationAsync(HttpClient client, Guid tenantId)
    {
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers/classifications",
            new { name = $"Mediano-{suffix}", prefix = $"C{suffix}" },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ClassificationResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    public static async Task<SeededCustomer> CreateActiveCustomerAsync(
        HttpClient client, Guid tenantId)
    {
        var cityId = await EnsureCityIdAsync(client);
        var classificationId = await CreateClassificationAsync(client, tenantId);

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers",
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber =
                    $"900.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                // Desde ff107a7 el pais es obligatorio en el alta y en el PUT, que reemplaza el
                // recurso entero. CO porque el cityId de arriba es DIVIPOLA, que solo describe
                // Colombia: con otro pais la regla pediria cityName y no cityId.
                country = "CO",
                cityId,
                classificationId,
                withRetention = false
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CustomerResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return new SeededCustomer(body.Id, body.Cuc, classificationId, cityId);
    }

    public static async Task<Guid> CreateProductAsync(
        HttpClient client, Guid tenantId, decimal baseCop = 100_000m,
        IReadOnlyDictionary<string, decimal>? prices = null,
        IReadOnlyDictionary<string, decimal>? costs = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            // Variantes (Catalog, Tarea 5): un producto sin opciones lleva su código y su precio en
            // su única variante.
            new
            {
                name = "Vela de soja",
                variants = new[]
                {
                    new
                    {
                        code = $"VS-{Guid.NewGuid():N}"[..12],
                        // Spec 2026-11-10: null keeps the variant without cost, and sending a map
                        // needs catalog.product_cost.manage (only MarginPermissions carries it).
                        costs,
                        pricing = new
                        {
                            // A given map wins over the COP shorthand, so tests can price in any currency.
                            prices = prices ?? new Dictionary<string, decimal> { ["COP"] = baseCop },
                            scales = new object[]
                            {
                                new
                                {
                                    fromUnit = 1, toUnit = 999_999, discount = 0m,
                                    restriction = "multiple", multiple = 1
                                }
                            }
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ProductResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>Cambia el precio base en COP de un producto, que es lo que deja una fila en
    /// <c>catalog.product_price_changes</c> — el unico origen del reporte de cambios de
    /// precio.</summary>
    public static async Task ChangeProductBaseCopAsync(
        HttpClient client, Guid tenantId, Guid productId, decimal newBaseCop,
        IReadOnlyDictionary<string, decimal>? prices = null)
    {
        var current = await client.GetFromJsonAsync<ProductDetailResponseDto>(
            $"/api/v1/tenants/{tenantId}/catalog/products/{productId}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(current);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products/{productId}",
            // El PUT de Catalog pide la versión leída y la variante por su id (Tarea 5).
            new
            {
                expectedVersion = current.Version,
                name = current.Name,
                variants = new[]
                {
                    new
                    {
                        id = Assert.Single(current.Variants).Id,
                        code = Assert.Single(current.Variants).Code,
                        pricing = new
                        {
                            prices = prices ?? new Dictionary<string, decimal> { ["COP"] = newBaseCop },
                            scales = new object[]
                            {
                                new
                                {
                                    fromUnit = 1, toUnit = 999_999, discount = 0m,
                                    restriction = "multiple", multiple = 1
                                }
                            }
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static readonly string[] SizeValues = ["M", "L"];

    /// <summary>
    /// Un producto con la opción «Talla camiseta» y dos variantes, M y L, en ese orden de
    /// presentación (spec 2026-10-20 §3.3). Es la siembra del reporte de cambios de precio por
    /// variante: <see cref="CreateProductAsync"/> sólo arma productos sin opciones.
    ///
    /// Los códigos llevan un sufijo aleatorio porque son únicos por tenant entre todas las
    /// variantes, y el nombre visible de cada una es «Camiseta – M» / «Camiseta – L».
    /// </summary>
    public static async Task<SeededSizedProduct> CreateSizedProductAsync(
        HttpClient client, Guid tenantId, decimal baseCop = 100_000m)
    {
        var optionResponse = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/options",
            new { name = "Talla camiseta", values = SizeValues },
            TestContext.Current.CancellationToken);
        optionResponse.EnsureSuccessStatusCode();
        var option = await optionResponse.Content.ReadFromJsonAsync<OptionResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(option);
        var mediumValueId = option.Values.Single(value => value.Name == "M").Id;
        var largeValueId = option.Values.Single(value => value.Name == "L").Id;

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var mediumCode = $"CM-M-{suffix}";
        var largeCode = $"CM-L-{suffix}";
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name = "Camiseta",
                optionIds = new[] { option.Id },
                variants = new object[]
                {
                    new
                    {
                        code = mediumCode,
                        optionValueIds = new[] { mediumValueId },
                        pricing = CopPricing(baseCop)
                    },
                    new
                    {
                        code = largeCode,
                        optionValueIds = new[] { largeValueId },
                        pricing = CopPricing(baseCop)
                    }
                }
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var product = await response.Content.ReadFromJsonAsync<ProductDetailResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(product);

        return new SeededSizedProduct(
            product.Id,
            option.Id,
            new SeededVariant(product.Variants.Single(variant => variant.Code == mediumCode).Id, mediumCode, mediumValueId),
            new SeededVariant(product.Variants.Single(variant => variant.Code == largeCode).Id, largeCode, largeValueId));
    }

    /// <summary>
    /// Fija el precio base en COP de **cada** variante del producto de
    /// <see cref="CreateSizedProductAsync"/> en un solo <c>PUT</c>. El <c>PUT</c> reemplaza el
    /// recurso entero, así que las dos variantes viajan siempre; las que mantienen su precio no
    /// dejan fila en <c>catalog.product_price_changes</c>, y cada una que lo cambia deja una, con
    /// su <c>variant_id</c>.
    /// </summary>
    public static async Task SetSizedProductPricesAsync(
        HttpClient client, Guid tenantId, SeededSizedProduct product,
        decimal mediumCop, decimal largeCop)
    {
        var current = await client.GetFromJsonAsync<ProductDetailResponseDto>(
            $"/api/v1/tenants/{tenantId}/catalog/products/{product.ProductId}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(current);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products/{product.ProductId}",
            new
            {
                expectedVersion = current.Version,
                name = current.Name,
                optionIds = new[] { product.OptionId },
                variants = new object[]
                {
                    new
                    {
                        id = product.Medium.Id,
                        code = product.Medium.Code,
                        optionValueIds = new[] { product.Medium.ValueId },
                        pricing = CopPricing(mediumCop)
                    },
                    new
                    {
                        id = product.Large.Id,
                        code = product.Large.Code,
                        optionValueIds = new[] { product.Large.ValueId },
                        pricing = CopPricing(largeCop)
                    }
                }
            },
            TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            $"Se esperaba 2xx y llegó {(int)response.StatusCode}: " +
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static object CopPricing(decimal cop) =>
        new
        {
            prices = new Dictionary<string, decimal> { ["COP"] = cop },
            scales = new object[]
            {
                new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 }
            }
        };

    /// <summary>
    /// Siembra una cotización enviada. La vigencia es obligatoria para enviar desde
    /// "feat(quotations): exigir vigencia antes de enviar una cotización": sin
    /// <c>ValidUntil</c>, <c>Quotation.Send</c> corta con 422
    /// <c>quotation.quotation.valid_until_required</c> y la siembra nunca llega al reporte.
    ///
    /// El default cae holgadamente dentro del tramo "más allá de 30 días", lejos de los cortes
    /// de 7 y 30: ninguna prueba de reportes afirma en qué tramo cae lo sembrado, y separarlo de
    /// los bordes evita que una corrida cerca de medianoche lo mueva de tramo. Quien necesite un
    /// tramo puntual lo pide por parámetro.
    /// </summary>
    public static async Task<QuotationResponse> CreateSentQuotationAsync(
        HttpClient client,
        QepApiFactory factory,
        Guid tenantId,
        Guid clientId,
        Guid productId,
        DateOnly? validUntil = null,
        string currency = "COP",
        ShippingRequest? shipping = null,
        decimal quantity = 1m)
    {
        // Sin cuenta de cobro la cotización se envía igual, pero convertirla en pedido devuelve 422
        // `quotation.billing.account_required`: toda prueba del reporte de pedidos se caería en
        // `ConvertToOrderAsync`, lejos de lo que mide.
        // The quotation takes the billing account's currency, so this is how a test quotes in EUR.
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId, currency);
        var created = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations",
            new CreateQuotationRequest(
                clientId,
                validUntil ?? TodayInBogota().AddDays(45),
                null,
                null,
                null,
                new QuotationBillingAccountRequest(
                    billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                shipping),
            TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var quotation = await created.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(quotation);

        var added = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations/{quotation.Id}/items",
            new AddQuotationItemRequest(productId, quantity),
            TestContext.Current.CancellationToken);
        added.EnsureSuccessStatusCode();

        var pdfFileId = await CreateAvailablePdfFileAsync(client, factory, tenantId);
        var sent = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations/{quotation.Id}/send",
            new SendQuotationRequest(pdfFileId),
            TestContext.Current.CancellationToken);
        sent.EnsureSuccessStatusCode();
        var body = await sent.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body;
    }

    /// <summary>
    /// Una empresa con una cuenta bancaria, que es de donde la cotización copia su cuenta de
    /// cobro: <c>QuotationBillingAccountRequest</c> la valida contra las cuentas de la empresa,
    /// así que no alcanza con inventar un banco. Mismo helper que el harness de Quotations.
    /// </summary>
    private static async Task<(Guid CompanyId, string BankName, string AccountNumber, string Currency)>
        CreateCompanyWithBankAccountAsync(HttpClient client, Guid tenantId, string currency)
    {
        var cityId = await EnsureCityIdAsync(client);
        const string bankName = "Bancolombia";
        var accountNumber = $"{Random.Shared.Next(100000000, 999999999)}";

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name = "QEP Comercial S.A.S.",
                bankAccounts = new[]
                {
                    new { bankName, accountNumber, currency },
                },
                taxId = $"901.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-2",
                country = "CO",
                documentType = "NIT",
                cityId,
                phone = "6015550000",
                email = "facturacion@qep.example.co",
                address = "Carrera 7 # 71-21",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CompanyResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return (body.Id, bankName, accountNumber, currency);
    }

    /// <summary>Los permisos extra que pide fijar la tasa del IVA del envío: crear la tasa en Catalog
    /// y guardarla en los ajustes del tenant.</summary>
    public static readonly string[] FreightSetupPermissions =
    [
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
        "tenancy.settings.read",
        "tenancy.settings.update",
    ];

    /// <summary>Fija el IVA del envío en 19 %, que es lo que hace falta para que un envío
    /// <c>Charged</c> en COP se parta en subtotal e IVA.</summary>
    public static async Task ConfigureFreightTaxAsync(HttpClient client, Guid tenantId)
    {
        var created = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates",
            new { name = "IVA 19", percentage = 19 },
            TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(
            await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var rateId = body.RootElement.GetProperty("id").GetGuid();
        var rate = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/carriers/freight-tax-rate",
            new { taxRateId = rateId },
            TestContext.Current.CancellationToken);
        rate.EnsureSuccessStatusCode();
    }

    public static async Task<OrderResponse> ConvertToOrderAsync(
        HttpClient client,
        QepApiFactory factory,
        Guid tenantId,
        QuotationResponse quotation)
    {
        // Spec 2026-11-10 §3.2: el pago sale calculado de los comprobantes; con uno por el total queda «Por verificar».
        var proofFileId = await CreateAvailablePdfFileAsync(client, factory, tenantId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations/{quotation.Id}/order",
            new ConvertQuotationToOrderRequest(
                "Pago verificado",
                [new OrderPaymentProofRequest(proofFileId, quotation.Total)]),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        // Spec 2026-10-15 §8: la conversión responde el detalle.
        var detail = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail.Order;
    }

    /// <summary>Spec 2026-11-16: mueve la fecha de un pedido abierto con el guardado de «Editar pedido», con las mismas
    /// líneas y la versión que tiene ahora.</summary>
    public static async Task MoveOrderDateAsync(HttpClient client, Guid tenantId, Guid orderId, DateOnly orderDate)
    {
        var url = $"/api/v1/tenants/{tenantId}/orders/{orderId}";
        var current = await client.GetFromJsonAsync<OrderDetailResponse>(url, TestContext.Current.CancellationToken);
        Assert.NotNull(current);
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new SaveOrderEditsRequest(
                [.. current.Items.Select(item => new OrderEditItemRequest(item.VariantId, item.Quantity))],
                null,
                current.Order.Notes,
                current.Order.GlobalScaleFloor,
                current.Order.IsRetail,
                OrderDate: orderDate)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{current.Order.Version}\"");
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            $"PUT order date: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }

    /// <summary>Spec 2026-10-15: un pedido manual, sin cotización, por <c>POST /orders</c>. Las
    /// partes salen del cliente; la cuenta de cobro, de una empresa con cuenta en COP.</summary>
    public static async Task<OrderResponse> CreateManualOrderAsync(HttpClient client, Guid tenantId)
    {
        var customer = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId, "COP");
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders",
            new CreateOrderRequest(
                customer.Id, null, null, false, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                [new OrderEditItemRequest(productId, 1m)], []),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var detail = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail.Order;
    }

    /// <summary>
    /// Lo que hace falta para vender en el POS y anular (spec 2026-10-23 §1): las ventas POS entran
    /// al reporte de pedidos, así que se siembran por la API del POS y no por SQL. Sin
    /// <c>pos.register.read</c> el cajero sólo ve sus ventas en el POS; con él, una prueba que lo
    /// quite mide el alcance del reporte y no el del POS.
    /// </summary>
    public static readonly string[] PosPermissions =
    [
        Modules.Pos.Application.PosPermissions.SaleRead,
        Modules.Pos.Application.PosPermissions.SaleCreate,
        Modules.Pos.Application.PosPermissions.SaleCustomer,
        Modules.Pos.Application.PosPermissions.SaleVoid,
        Modules.Pos.Application.PosPermissions.RegisterOperate,
        Modules.Pos.Application.PosPermissions.RegisterRead,
        CompaniesPermissions.CompanyRead,
        CompaniesPermissions.CompanyManage,
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
    ];

    /// <summary>Copia de <c>PosApiHarness.EnablePosAsync</c>: ni el signup ni ninguna configuración
    /// prenden <c>pos</c>, y sin la fila todo <c>/pos/*</c> da 403 aunque el header pida los
    /// permisos (CLAUDE.md, «Pos necesita la capacidad pos»).</summary>
    public static Task EnablePosAsync(PostgreSqlContainer database, Guid tenantId) =>
        EnableModuleAsync(database, tenantId, "pos");

    /// <summary>Lo mismo para <c>projects</c> (tarjeta 666): los cobros de un proyecto sólo se facturan por HTTP con el módulo prendido.</summary>
    public static Task EnableProjectsAsync(PostgreSqlContainer database, Guid tenantId) =>
        EnableModuleAsync(database, tenantId, "projects");

    private static async Task EnableModuleAsync(PostgreSqlContainer database, Guid tenantId, string moduleKey)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES (@tenantId, @moduleKey, now(), 'manual')
            ON CONFLICT (tenant_id, module_key) DO UPDATE SET status = 'active', status_changed_at = now()
            """,
            connection);
        command.Parameters.AddWithValue("tenantId", tenantId);
        command.Parameters.AddWithValue("moduleKey", moduleKey);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Quien factura, paga y anula los cobros de un proyecto: <b>sólo</b> <c>projects.billing.manage</c>, como en las pruebas de Proyectos.</summary>
    public static readonly string[] ProjectBillingPermissions = [Modules.Projects.Application.ProjectsPermissions.BillingManage];

    /// <summary>Un proyecto en blanco (sin cotización) guardado por el repositorio y la unidad de trabajo reales de Proyectos: no tiene hitos
    /// que marcar por HTTP. <paramref name="responsibleMemberId"/> es una membresía, que es lo que el informe de ventas cuenta como vendedor.</summary>
    public static async Task<Guid> SeedProjectAsync(
        QepApiFactory factory, Guid tenantId, Guid responsibleMemberId, Guid customerId, string customerName)
    {
        var project = Modules.Projects.Domain.Project.CreateBlank(
            tenantId, "Portal de pacientes", responsibleMemberId, customerId, customerName, DateTimeOffset.UtcNow);
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Modules.Projects.Application.IProjectRepository>().Add(project);
        await scope.ServiceProvider.GetRequiredService<Modules.Projects.Application.IProjectsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
        return project.Id;
    }

    /// <summary>Un cobro <c>Confirmed</c> de un hito (el de un id nuevo), con los montos congelados que dan <paramref name="amounts"/>. Se guarda
    /// con <c>ProjectCharge.Mark</c>: la fila es la que el sistema escribe, no un INSERT a mano.</summary>
    public static async Task<Guid> SeedChargeAsync(
        QepApiFactory factory,
        Guid tenantId,
        Guid projectId,
        long number,
        Modules.Projects.Domain.ProjectChargeAmounts amounts,
        string currency = "COP")
    {
        var charge = Modules.Projects.Domain.ProjectCharge.Mark(
            tenantId, projectId, number, Modules.Projects.Domain.ProjectChargeKind.Milestone, "Anticipo", currency, amounts,
            Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Modules.Projects.Application.IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<Modules.Projects.Application.IProjectsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
        return charge.Id;
    }

    private static string ChargeUrl(Guid tenantId, Guid projectId, Guid chargeId, string action) =>
        $"/api/v1/tenants/{tenantId}/projects/{projectId}/charges/{chargeId}/{action}";

    /// <summary>La factura hecha por fuera (<c>PUT …/invoice</c>). Devuelve la versión nueva del cobro, que es el <c>If-Match</c> del siguiente paso.</summary>
    public static Task<long> InvoiceChargeAsync(
        HttpClient biller, Guid tenantId, Guid projectId, Guid chargeId, long version, string number, string issuedOn) =>
        SendChargeAsync(biller, HttpMethod.Put, ChargeUrl(tenantId, projectId, chargeId, "invoice"), version, new { number, issuedOn });

    /// <summary>El pago de un cobro facturado (<c>PUT …/payment</c>).</summary>
    public static Task<long> PayChargeAsync(
        HttpClient biller, Guid tenantId, Guid projectId, Guid chargeId, long version, string paidOn) =>
        SendChargeAsync(biller, HttpMethod.Put, ChargeUrl(tenantId, projectId, chargeId, "payment"), version, new { paidOn, note = "Transferencia" });

    /// <summary>Quita la factura (<c>DELETE …/invoice</c>, con su motivo): el cobro vuelve a <c>Confirmed</c>.</summary>
    public static Task<long> RemoveChargeInvoiceAsync(
        HttpClient biller, Guid tenantId, Guid projectId, Guid chargeId, long version) =>
        SendChargeAsync(
            biller, HttpMethod.Delete, ChargeUrl(tenantId, projectId, chargeId, "invoice"), version, new { reason = "Número mal digitado" });

    /// <summary>Quita el pago (<c>DELETE …/payment</c>): el cobro vuelve a <c>Invoiced</c>.</summary>
    public static Task<long> RemoveChargePaymentAsync(
        HttpClient biller, Guid tenantId, Guid projectId, Guid chargeId, long version) =>
        SendChargeAsync(biller, HttpMethod.Delete, ChargeUrl(tenantId, projectId, chargeId, "payment"), version, new { });

    /// <summary>Anula un cobro <c>Confirmed</c> (<c>POST …/void</c>).</summary>
    public static Task<long> VoidChargeAsync(
        HttpClient biller, Guid tenantId, Guid projectId, Guid chargeId, long version) =>
        SendChargeAsync(
            biller, HttpMethod.Post, ChargeUrl(tenantId, projectId, chargeId, "void"), version, new { reason = "Se marcó por error" });

    private static async Task<long> SendChargeAsync(HttpClient biller, HttpMethod method, string url, long version, object body)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var response = await biller.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{method} {url} → {(int)response.StatusCode}: {text}");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.GetProperty("version").GetInt64();
    }

    /// <summary>
    /// Abre una caja con base de 100 000 para quien llama. La empresa emisora se crea acá y viaja
    /// explícita: las pruebas de Reporting crean una empresa por cotización, y con más de una la
    /// apertura sin <c>companyId</c> responde <c>pos.session.company_required</c>.
    /// </summary>
    public static async Task<Guid> OpenPosSessionAsync(HttpClient client, Guid tenantId)
    {
        var company = await CreateCompanyWithBankAccountAsync(client, tenantId, "COP");
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/pos/sessions",
            new { companyId = company.CompanyId, openingFloat = 100_000m },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Una venta POS de una línea: cantidad 1, sin descuento, sin IVA y pagada en efectivo justo.
    /// <paramref name="variantId"/> de un producto sin opciones es el id del producto (CLAUDE.md,
    /// «La variante por defecto lleva el id del producto»). Sin <paramref name="customerId"/> es
    /// una venta a consumidor final.
    /// </summary>
    public static async Task<PosSaleResponse> CreatePosSaleAsync(
        HttpClient client,
        Guid tenantId,
        Guid sessionId,
        Guid variantId,
        decimal unitPrice,
        Guid? customerId = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/pos/sales",
            new
            {
                id = Guid.CreateVersion7(),
                cashSessionId = sessionId,
                lines = new[]
                {
                    new
                    {
                        variantId,
                        quantity = 1m,
                        discountPercentage = 0m,
                        expectedUnitPrice = unitPrice,
                        expectedTaxPercentage = 0,
                    },
                },
                payments = new[] { new { method = "Cash", tendered = unitPrice } },
                customerId,
            },
            TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var sale = await response.Content.ReadFromJsonAsync<PosSaleResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(sale);
        return sale;
    }

    public static async Task VoidPosSaleAsync(HttpClient client, Guid tenantId, Guid saleId)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/pos/sales/{saleId}/void",
            new { reason = "El cliente se arrepintió" },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> CreateAvailablePdfFileAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var payload = "%PDF-1.7\nreporting"u8.ToArray();
        var sessionResponse = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/files",
            new
            {
                ownerId = Guid.NewGuid(),
                ownerType = "User",
                name = "document.pdf",
                mimeType = "application/pdf",
                sizeBytes = payload.Length,
            },
            TestContext.Current.CancellationToken);
        sessionResponse.EnsureSuccessStatusCode();
        var session = await sessionResponse.Content.ReadFromJsonAsync<UploadSessionResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(session);

        factory.ObjectStorage.Upload(session.StorageKey, payload);

        var completeResponse = await client.PostAsync(
            $"/api/v1/tenants/{tenantId}/files/{session.FileResourceId}/complete",
            content: null,
            TestContext.Current.CancellationToken);
        completeResponse.EnsureSuccessStatusCode();

        return session.FileResourceId;
    }

    internal sealed record RegisteredTenant(
        Guid TenantId, Guid OwnerUserId, string OwnerEmail, HttpClient Client);

    internal sealed record SeededCustomer(
        Guid Id, string Cuc, Guid ClassificationId, Guid CityId);

    /// <summary><c>MembershipId</c> es el <c>advisorId</c> de los reportes: la cotización graba
    /// la membresía, no el usuario.</summary>
    internal sealed record InvitedAdvisor(
        Guid MembershipId, Guid UserId, string Email, HttpClient Client);

    private sealed record RegisterTenantResponseDto(Guid TenantId, Guid OwnerUserId);

    private sealed record InvitedMembershipDto(Guid Id, Guid UserId);

    private sealed record GeographyDepartmentDto(Guid Id, string DivipolaCode, string Name);

    private sealed record GeographyCityDto(
        Guid Id, string DivipolaCode, string Name, Guid DepartmentId);

    private sealed record ClassificationResponseDto(Guid Id, string Name, string Prefix);

    private sealed record CustomerResponseDto(Guid Id, string Cuc, bool IsActive);

    private sealed record ProductResponseDto(Guid Id);

    private sealed record CompanyResponseDto(Guid Id, string Name);

    internal sealed record ProductDetailResponseDto(
        Guid Id, string Name, long Version, IReadOnlyList<ProductVariantDetailDto> Variants);

    internal sealed record ProductVariantDetailDto(Guid Id, string Code);

    private sealed record OptionResponseDto(Guid Id, IReadOnlyList<OptionValueResponseDto> Values);

    private sealed record OptionValueResponseDto(Guid Id, string Name);

    /// <summary>Un producto sembrado por <see cref="CreateSizedProductAsync"/>: su opción y sus
    /// dos variantes, M y L.</summary>
    public sealed record SeededSizedProduct(
        Guid ProductId, Guid OptionId, SeededVariant Medium, SeededVariant Large);

    public sealed record SeededVariant(Guid Id, string Code, Guid ValueId);

    private sealed record UploadSessionResponseDto(
        Guid FileResourceId, string UploadUrl, string StorageKey);

    public sealed class QepApiFactory(string connectionString, DateTimeOffset? utcNow = null)
        : WebApplicationFactory<Program>
    {
        public InMemoryObjectStorage ObjectStorage { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijado, nunca heredado de appsettings.json: con "infobip" y las claves ausentes,
            // NotificationsOptionsValidator falla al arrancar y todas las pruebas de este archivo
            // mueren antes de llegar a su asercion. SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");

            builder.ConfigureServices(services =>
            {
                // `CreateSentQuotationAsync` envía por la conexión de Zenvia del tenant (plan 2026-10-21), y ninguna
                // prueba llama a Zenvia (spec 2026-10-21 D18): un canal fijo y un sender que no sale a la red,
                // igual que en el harness de Quotations.
                services.RemoveAll<IWhatsAppChannelDirectory>();
                services.AddSingleton<IWhatsAppChannelDirectory, SingleWhatsAppChannel>();
                services.RemoveAll<IWhatsAppSender>();
                services.AddSingleton<IWhatsAppSender, NoOpWhatsAppSender>();

                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(ObjectStorage);

                // Reloj fijo sólo para las pruebas que lo piden (spec 2026-09-17): el día y el mes del
                // tenant se prueban en la frontera. Scoped, igual que SystemClock.
                if (utcNow is { } fixedNow)
                {
                    services.RemoveAll<IClock>();
                    services.AddScoped<IClock>(_ => new FixedClock(fixedNow));
                }

                // Enviar genera el PDF y lo publica en el bucket público (desde edf3796). Sin
                // estos dos dobles, el renderer real le hace POST a `qcode-pdf` con la API key de
                // los user-secrets, y el storage real falla porque el bucket público no está
                // configurado: el envío responde 422 `quotation.send.failed (Publish)` y tumba
                // toda prueba que siembra una cotización enviada.
                services.RemoveAll<IQuotationPdfRenderer>();
                services.AddSingleton<IQuotationPdfRenderer, StubPdfRenderer>();
                services.RemoveAll<IQuotationPdfStorage>();
                services.AddSingleton<IQuotationPdfStorage, StubPdfStorage>();
            });
        }
    }

    /// <summary>El reloj de <see cref="QepApiFactory"/> cuando la prueba pide <c>utcNow</c>.</summary>
    public sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    /// <summary>Una cabecera de PDF y nada más: estas pruebas miden reportes, no el documento.
    /// El contenido del PDF lo cubre <c>QCodePdfRendererTests</c>.</summary>
    private sealed class StubPdfRenderer : IQuotationPdfRenderer
    {
        public Task<byte[]> RenderAsync(
            QuotationPdfDocument document, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]>([0x25, 0x50, 0x44, 0x46]);
    }

    private sealed class StubPdfStorage : IQuotationPdfStorage
    {
        public Task<string> PublishInvoiceAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> SaveAsync(
            Guid tenantId,
            QuotationId quotationId,
            byte[] content,
            CancellationToken cancellationToken) =>
            Task.FromResult($"quotations/tenants/{tenantId:N}/{Guid.CreateVersion7():N}.pdf");

        public Task<string> SaveOrderAsync(
            Guid tenantId,
            OrderId orderId,
            byte[] content,
            CancellationToken cancellationToken) =>
            Task.FromResult($"quotations/tenants/{tenantId:N}/orders/{Guid.CreateVersion7():N}.pdf");

        public Task<string> PublishAsync(string storageKey, CancellationToken cancellationToken) =>
            Task.FromResult($"https://assets.example.co/{storageKey}");

        public Task<string> CreateDownloadUrlAsync(
            string storageKey, string downloadFileName, CancellationToken cancellationToken) =>
            Task.FromResult($"https://r2.example.com/{storageKey}?X-Amz-Signature=stub");

        public Task DeleteAsync(string storageKey, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class InMemoryObjectStorage : IObjectStorage
    {
        private readonly Dictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

        public Task<Uri> CreatePresignedUploadUrlAsync(
            string key, string contentType, CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}"));

        public Task<Uri> CreatePresignedDownloadUrlAsync(
            string key, string? downloadFileName, CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}"));

        public Task<Uri> CreatePresignedDownloadUrlAsync(
            string key,
            TimeSpan expiry,
            string? downloadFileName,
            CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}"));

        public string ChecksumOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

        public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken)
        {
            if (!_objects.TryGetValue(key, out var content))
            {
                return Task.FromResult<StoredObject?>(null);
            }

            var checksum = Convert.ToHexStringLower(SHA256.HashData(content));
            return Task.FromResult<StoredObject?>(new StoredObject(content.LongLength, checksum));
        }

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            _objects.Remove(key);
            return Task.CompletedTask;
        }

        public Task PromoteAsync(
            string sourceKey,
            string destinationKey,
            string expectedChecksum,
            CancellationToken cancellationToken)
        {
            _objects[destinationKey] = _objects[sourceKey].ToArray();
            return Task.CompletedTask;
        }

        public Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(_objects[key].ToArray());

        public Task UploadAsync(
            string key, byte[] content, string contentType, CancellationToken cancellationToken)
        {
            _objects[key] = content.ToArray();
            return Task.CompletedTask;
        }

        public Task UploadAsync(
            string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Upload(string key, byte[] content) => _objects[key] = content.ToArray();
    }
}

/// <summary>Un canal de Zenvia fijo para las cotizaciones que siembra Reporting (plan 2026-10-21).</summary>
internal sealed class SingleWhatsAppChannel : IWhatsAppChannelDirectory
{
    private static readonly WhatsAppChannel Channel = new ZenviaWhatsAppChannel(
        Guid.CreateVersion7(), "Zenvia de prueba", "token-de-prueba", "570000000000", "d0e79149-ed61-4784-9883-d86807f46ce5", null);

    public Task<IReadOnlyList<WhatsAppChannel>> ListAvailableAsync(Guid tenantId, WhatsAppDocument document, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WhatsAppChannel>>([Channel]);
}

/// <summary>Reporting mira lo que el envío deja en la base, no lo que le llega al cliente.</summary>
internal sealed class NoOpWhatsAppSender : IWhatsAppSender
{
    public Task SendQuotationAsync(
        WhatsAppChannel channel, WhatsAppQuotationMessage message, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SendOrderAsync(
        WhatsAppChannel channel, WhatsAppOrderMessage message, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SendInvoiceAsync(
        WhatsAppChannel channel, WhatsAppInvoiceMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
}
