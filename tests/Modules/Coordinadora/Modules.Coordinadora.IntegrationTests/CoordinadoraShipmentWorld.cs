using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Coordinadora.IntegrationTests.CoordinadoraApiHarness;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>
/// Un tenant listo para generar la guía de un pedido (spec 2026-11-21 §5.3 y §5.4), calcado de <c>SiigoInvoicingHarness</c>: módulo
/// prendido, conexión de Coordinadora, configuración guardada por el <c>PUT</c> real (remitente, cuenta, paquete por defecto, ciudad que
/// Coordinadora atiende) y un pedido con una línea física para un cliente con dirección, teléfono y ciudad atendida, creado por las APIs
/// de Customers, Catalog, Companies y Quotations. La red de Coordinadora es <see cref="FakeCoordinadoraApi"/>.
/// </summary>
internal sealed class CoordinadoraShipmentWorld : IAsyncDisposable
{
    private CoordinadoraShipmentWorld(
        TestDatabase database, QepApiFactory factory, RegisteredTenant tenant, HttpClient client, Guid connectionId, Guid orderId)
    {
        Database = database;
        Factory = factory;
        Tenant = tenant;
        Client = client;
        ConnectionId = connectionId;
        OrderId = orderId;
    }

    public TestDatabase Database { get; }

    public QepApiFactory Factory { get; }

    public FakeCoordinadoraApi Coordinadora => Factory.Coordinadora;

    public RegisteredTenant Tenant { get; }

    public Guid TenantId => Tenant.TenantId;

    public HttpClient Client { get; }

    public Guid ConnectionId { get; }

    public Guid OrderId { get; }

    public string ConnectionString => Database.GetConnectionString();

    public string ShipmentRoute => $"/api/v1/tenants/{TenantId}/orders/{OrderId}/coordinadora-shipment";

    public string SettingsRoute => $"/api/v1/tenants/{TenantId}/coordinadora/connections/{ConnectionId}/settings";

    /// <param name="configure">Sin configurar, el pedido sale <c>not_ready</c> por el remitente y el paquete por defecto.</param>
    /// <param name="collectOnDelivery">Prende el recaudo por el <c>PUT</c> real. Sólo las pruebas del bloqueo <c>collect_on_delivery_unsupported</c> lo prenden, en su propio mundo de prueba y nunca en un seed (regla del módulo: nace apagado).</param>
    /// <param name="cashOnDelivery">El pedido nace con <c>paymentMode = CashOnDelivery</c>.</param>
    public static async Task<CoordinadoraShipmentWorld> ArrangeAsync(bool configure = true, bool collectOnDelivery = false, bool cashOnDelivery = false)
    {
        var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var factory = new QepApiFactory(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnableCoordinadoraAsync(connectionString, tenant.TenantId);
        var connectionId = await LinkCoordinadoraConnectionAsync(factory, tenant.TenantId);
        var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagerPermissions);
        var cityId = await ServedCityIdAsync(connectionString);
        var orderId = await CreateOrderAsync(client, tenant.TenantId, cityId, cashOnDelivery);
        var world = new CoordinadoraShipmentWorld(database, factory, tenant, client, connectionId, orderId);
        if (configure)
        {
            var loaded = await client.GetAsync(world.SettingsRoute, TestContext.Current.CancellationToken);
            await EnsureSuccessAsync(loaded);
            using var put = new HttpRequestMessage(HttpMethod.Put, world.SettingsRoute) { Content = JsonContent.Create(SettingsBody(cityId, collectOnDelivery: collectOnDelivery)) };
            put.Headers.TryAddWithoutValidation("If-Match", loaded.Headers.ETag!.Tag);
            await EnsureSuccessAsync(await client.SendAsync(put, TestContext.Current.CancellationToken));
        }

        return world;
    }

    /// <summary>La configuración completa (§5.2): remitente en una ciudad atendida, cuenta, producto, nivel de servicio y paquete por defecto.</summary>
    public static object SettingsBody(
        Guid senderCityId,
        string senderName = "Bodega Origen",
        string? labelFormat = null,
        bool collectOnDelivery = false,
        string? productCode = "0",
        int packagingType = 0,
        int? serviceLevel = 1) =>
        new
        {
            senderName,
            senderAddress = "Cra 50 # 10-20",
            senderPhone = "6045551234",
            senderCityId,
            accountCode = "1",
            productCode,
            serviceLevel,
            div = (string?)null,
            defaultPackage = new { heightCm = 10, widthCm = 20, lengthCm = 30, weightKg = 1.5m, units = 1 },
            packagingType,
            declaredValueMinimum = 0m,
            collectOnDelivery,
            labelFormat,
        };

    /// <summary>Otra empresa en la misma base y el mismo host, lista como la del mundo (conexión, configuración y un pedido) y con la
    /// guía de su pedido ya creada: la testigo de las pruebas que miran que lo de una empresa no toque lo de otra.</summary>
    public async Task<Guid> AddAnotherTenantWithAGuideAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenant = await RegisterTenantAsync(Factory);
        await EnableCoordinadoraAsync(ConnectionString, tenant.TenantId);
        var connectionId = await LinkCoordinadoraConnectionAsync(Factory, tenant.TenantId);
        using var client = CreateClient(Factory, tenant.OwnerUserId, tenant.TenantId, ManagerPermissions);
        var cityId = await ServedCityIdAsync(ConnectionString);
        var orderId = await CreateOrderAsync(client, tenant.TenantId, cityId);
        var settingsRoute = $"/api/v1/tenants/{tenant.TenantId}/coordinadora/connections/{connectionId}/settings";
        var loaded = await client.GetAsync(settingsRoute, ct);
        await EnsureSuccessAsync(loaded);
        using var put = new HttpRequestMessage(HttpMethod.Put, settingsRoute) { Content = JsonContent.Create(SettingsBody(cityId)) };
        put.Headers.TryAddWithoutValidation("If-Match", loaded.Headers.ETag!.Tag);
        await EnsureSuccessAsync(await client.SendAsync(put, ct));
        await EnsureSuccessAsync(await client.PostAsync($"/api/v1/tenants/{tenant.TenantId}/orders/{orderId}/coordinadora-shipment", null, ct));
        return tenant.TenantId;
    }

    /// <summary>Guarda el <c>labelFormat</c> (el <c>id_rotulo</c>) de la configuración por el <c>PUT</c> real.</summary>
    public async Task SaveLabelFormatAsync(string labelFormat)
    {
        var ct = TestContext.Current.CancellationToken;
        var loaded = await Client.GetAsync(SettingsRoute, ct);
        await EnsureSuccessAsync(loaded);
        var cityId = await ServedCityIdAsync(ConnectionString);
        using var put = new HttpRequestMessage(HttpMethod.Put, SettingsRoute) { Content = JsonContent.Create(SettingsBody(cityId, labelFormat: labelFormat)) };
        put.Headers.TryAddWithoutValidation("If-Match", loaded.Headers.ETag!.Tag);
        await EnsureSuccessAsync(await Client.SendAsync(put, ct));
    }

    /// <summary>Las filas de la guía del pedido, como quedaron en la base (estado y número), de la más vieja a la más nueva.</summary>
    public async Task<IReadOnlyList<(string Status, string? GuideNumber)>> ShipmentRowsAsync()
    {
        await using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT status, guide_number FROM coordinadora.shipments WHERE tenant_id = @tenant AND order_id = @order ORDER BY created_at",
            connection);
        command.Parameters.AddWithValue("tenant", TenantId);
        command.Parameters.AddWithValue("order", OrderId);
        var rows = new List<(string, string?)>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        await Database.DisposeAsync();
    }

    private static async Task<Guid> CreateOrderAsync(HttpClient client, Guid tenantId, Guid cityId, bool cashOnDelivery = false)
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..6];

        var accountNumber = $"{Random.Shared.Next(100000000, 999999999)}";
        var company = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name = "Origen Botánico SAS",
                bankAccounts = new[] { new { bankName = "Bancolombia", accountNumber, currency = "COP" } },
                taxId = $"901.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-2",
                country = "CO",
                documentType = "NIT",
                cityId,
                phone = "6045551234",
                email = "ventas@origen.example.co",
                address = "Cra 50 # 10-20, Rionegro",
            },
            ct));
        var companyId = company.GetProperty("id").GetGuid();

        var vat = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates", new { name = "IVA 19%", percentage = 19m }, ct));
        var product = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name = "Aceite esencial",
                taxRateId = vat.GetProperty("id").GetGuid(),
                variants = new[]
                {
                    new
                    {
                        code = "SKU-100",
                        pricing = new
                        {
                            prices = new Dictionary<string, decimal> { ["COP"] = 11_900m },
                            scales = new object[] { new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 } },
                            packagingUnits = Array.Empty<int>(),
                        },
                    },
                },
            },
            ct));
        var variantId = product.GetProperty("id").GetGuid();

        var classification = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers/classifications", new { name = $"Mediano-{suffix}", prefix = $"C{suffix}" }, ct));
        var customer = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers",
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = $"900.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                personType = "Juridica",
                cityId,
                classificationId = classification.GetProperty("id").GetGuid(),
                withRetention = false,
                vatSurplus = false,
                withholdingTaxRateIds = Array.Empty<Guid>(),
            },
            ct));

        var created = await ReadAsync(await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders",
            new
            {
                clientId = customer.GetProperty("id").GetGuid(),
                paymentMethod = "Transferencia",
                paymentMode = cashOnDelivery ? "CashOnDelivery" : "Prepaid",
                notes = "Pedido de prueba",
                isRetail = false,
                billingAccount = new { companyId, bankName = "Bancolombia", accountNumber, currency = "COP" },
                items = new[] { new { variantId, quantity = 3m } },
                paymentProofs = Array.Empty<object>(),
            },
            ct));
        return created.GetProperty("order").GetProperty("id").GetGuid();
    }
}
