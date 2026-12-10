using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using Npgsql;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-04 (semilla inicial), §3.a y §7 puntos 4 a 9: prender <c>wms</c> en un tenant ya creado le siembra la bodega
/// principal (<c>PRINCIPAL</c>, nombre <c>Principal</c>) con las ubicaciones en español y <c>GENERAL</c>, por los dos caminos que
/// prenden módulos (consola del operador y concesión por invitación). Un fallo del gancho no tumba la activación: el primer evento
/// de inventario la siembra después.
/// </summary>
public sealed class WarehouseSeedOnActivationTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    // OwnTenancyHost y no el pool: esta fábrica fija operador y stub de auth, y cambia el aprovisionador de WMS por uno que falla a pedido.
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] OperatorConsolePermissions =
        ["operator.tenants.read", "operator.modules.manage", "operator.tenants.manage"];

    // Las ubicaciones de nacimiento (spec §3.b) más GENERAL, ordenadas.
    private static readonly string[] SeededCodes =
        ["AJUSTE", "CLIENTE", "EN-MANO", "GENERAL", "PROVEEDOR", "REC-01", "RECEPCION", "TRANSITO"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TurningOnWmsSeedsThePrincipalWarehouseWithItsLocations()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.Equal(0L, await WarehouseCountAsync(tenant));

        await ChangeModuleAsync(factory, tenant, "wms", "active");

        var warehouse = Assert.Single(await WarehousesAsync(tenant));
        Assert.Equal(("PRINCIPAL", "Principal", true, true), (warehouse.Code, warehouse.Name, warehouse.IsPrincipal, warehouse.IsActive));
        Assert.NotNull(warehouse.GeneralLocationId);
        Assert.Equal(SeededCodes, await LocationCodesAsync(warehouse.Id));
        Assert.Equal(
            "GENERAL",
            await ScalarAsync<string>("SELECT code FROM wms.locations WHERE id = @id", ("id", warehouse.GeneralLocationId!.Value)));
        Assert.Equal(1L, await ScalarAsync<long>(
            "SELECT count(*) FROM wms.owners WHERE tenant_id = @t AND kind = 'Self'", ("t", tenant)));
        Assert.Equal(
            $"{Guid.Empty}|System",
            await ScalarAsync<string>(
                """
                SELECT actor_id::text || '|' || actor_type FROM audit.entries
                WHERE tenant_id = @t AND action = 'wms.warehouse.created' AND resource_id = @id
                """,
                ("t", tenant),
                ("id", warehouse.Id.ToString())));
    }

    // Spec 2026-12-05 (país de la bodega), regla 7 y D-4: la principal sembrada toma el país del tenant.
    [Fact]
    public async Task TurningOnWmsSeedsThePrincipalWithTheTenantCountry()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        await ExecuteAsync("UPDATE tenancy.tenants SET country = 'ES' WHERE id = @t", ("t", tenant));

        await ChangeModuleAsync(factory, tenant, "wms", "active");

        Assert.Equal(
            "ES|true",
            await ScalarAsync<string>(
                "SELECT country || '|' || is_principal FROM wms.warehouses WHERE tenant_id = @t", ("t", tenant)));
        Assert.Equal(
            "ES",
            await ScalarAsync<string>(
                "SELECT changed_fields ->> 'country' FROM audit.entries WHERE tenant_id = @t AND action = 'wms.warehouse.created'",
                ("t", tenant)));
    }

    [Fact]
    public async Task TurningOnWmsMakesTheExistingActiveWarehousePrincipalWithoutCreatingAnother()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        var existing = await InsertWarehouseAsync(factory, tenant, "BOD");

        await ChangeModuleAsync(factory, tenant, "wms", "active");

        var warehouse = Assert.Single(await WarehousesAsync(tenant));
        Assert.Equal((existing, "BOD", true), (warehouse.Id, warehouse.Code, warehouse.IsPrincipal));
        Assert.NotNull(warehouse.GeneralLocationId);
    }

    [Fact]
    public async Task TurningWmsOffAndOnAgainDoesNotCreateASecondWarehouse()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "wms", "active");
        await ChangeModuleAsync(factory, tenant, "wms", "inactive");
        await ChangeModuleAsync(factory, tenant, "wms", "active");

        var warehouse = Assert.Single(await WarehousesAsync(tenant));
        Assert.True(warehouse.IsPrincipal);
        Assert.Equal(1L, await ScalarAsync<long>(
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'wms.warehouse.created'", ("t", tenant)));
    }

    // Spec 2026-12-07 (equipos de picking) §4.3: prender wms siembra los seis tipos de equipo con la marca del tenant.
    [Fact]
    public async Task TurningOnWmsSeedsTheEquipmentTypes()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.Equal(0L, await EquipmentTypeCountAsync(tenant));

        await ChangeModuleAsync(factory, tenant, "wms", "active");

        Assert.Equal(
            "Canastilla|Carro de picking|Contenedor|Estibador manual|Montacargas|Transpaleta eléctrica",
            await ScalarAsync<string>(
                "SELECT string_agg(name, '|' ORDER BY name COLLATE \"C\") FROM wms.equipment_types WHERE tenant_id = @t", ("t", tenant)));
        Assert.Equal(6L, await ScalarAsync<long>(
            "SELECT count(*) FROM wms.equipment_types WHERE tenant_id = @t AND is_seed AND version = 1", ("t", tenant)));
        Assert.Equal(1L, await ScalarAsync<long>(
            "SELECT count(*) FROM wms.equipment_type_seeds WHERE tenant_id = @t", ("t", tenant)));
    }

    [Fact]
    public async Task TurningWmsOffAndOnAgainDoesNotSeedTheTypesTwice()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "wms", "active");
        // Un tipo renombrado no reaparece con su nombre de nacimiento: la marca impide sembrar otra vez.
        await ExecuteAsync(
            "UPDATE wms.equipment_types SET name = 'Zorra' WHERE tenant_id = @t AND name = 'Canastilla'", ("t", tenant));
        await ChangeModuleAsync(factory, tenant, "wms", "inactive");
        await ChangeModuleAsync(factory, tenant, "wms", "active");

        Assert.Equal(6L, await EquipmentTypeCountAsync(tenant));
        Assert.Equal(0L, await ScalarAsync<long>(
            "SELECT count(*) FROM wms.equipment_types WHERE tenant_id = @t AND name = 'Canastilla'", ("t", tenant)));
    }

    [Fact]
    public async Task TurningOnAnotherModuleSeedsNoEquipmentTypes()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "pos", "active");

        Assert.Equal(0L, await EquipmentTypeCountAsync(tenant));
    }

    [Fact]
    public async Task TurningOnAnotherModuleSeedsNoWarehouse()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "pos", "active");

        Assert.Equal(0L, await WarehouseCountAsync(tenant));
    }

    [Fact]
    public async Task AFailedSeedKeepsTheModuleOnAndTheFirstInventoryEventSeedsThePrincipal()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        factory.Failures[tenant] = true;

        // La consola responde 200 (ChangeModuleAsync lo verifica) aunque el gancho falle.
        await ChangeModuleAsync(factory, tenant, "wms", "active");

        Assert.Equal("active", await ScalarAsync<string>(
            "SELECT status FROM tenancy.tenant_modules WHERE tenant_id = @t AND module_key = 'wms'", ("t", tenant)));
        Assert.Equal(0L, await WarehouseCountAsync(tenant));
        Assert.Contains(
            factory.Logs.Entries,
            entry => entry.Level == LogLevel.Error
                && entry.Message.Contains(tenant.ToString(), StringComparison.Ordinal)
                && entry.Message.Contains("principal warehouse", StringComparison.Ordinal));

        // La reparación: el aprovisionamiento perezoso del primer evento de inventario (una compra recibida sin líneas).
        factory.Failures.TryRemove(tenant, out _);
        await ApplyPurchaseReceivedAsync(factory, tenant);

        var warehouse = Assert.Single(await WarehousesAsync(tenant));
        Assert.Equal(("PRINCIPAL", "Principal", true), (warehouse.Code, warehouse.Name, warehouse.IsPrincipal));
        Assert.Equal(SeededCodes, await LocationCodesAsync(warehouse.Id));
    }

    // Punto 9: la aceptación de una invitación de mayorista no prende wms hoy (WholesaleModuleSets.LinkedDistributorRequired), así
    // que el camino se prueba en el servicio que la aceptación usa, resuelto del contenedor real.
    [Fact]
    public async Task GrantingWmsThroughTheModuleGrantServiceSeedsThePrincipal()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var enabled = await scope.ServiceProvider.GetRequiredService<ITenantModuleGrants>().EnsureActiveAsync(
                new TenantId(tenant), [TenantModuleKeys.Wms], Guid.CreateVersion7(), "Invitación de mayorista: prueba", Ct);
            Assert.Equal([TenantModuleKeys.Wms], enabled);
        }

        var warehouse = Assert.Single(await WarehousesAsync(tenant));
        Assert.Equal(("PRINCIPAL", "Principal", true), (warehouse.Code, warehouse.Name, warehouse.IsPrincipal));
        Assert.Equal(SeededCodes, await LocationCodesAsync(warehouse.Id));
    }

    // ---- helpers ----

    private SeedFactory Factory() => host.Factory(connectionString => new SeedFactory(connectionString));

    private static async Task<Guid> RegisterAsync(WebApplicationFactory<Program> factory)
    {
        using var bootstrap = StubClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.NewGuid():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Semilla Bodega Org",
                slug = $"sb-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Registered>(Ct))!.TenantId;
    }

    private static async Task ChangeModuleAsync(WebApplicationFactory<Program> factory, Guid tenant, string key, string status)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, OperatorConsolePermissions);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{OperatorTenantId}/operator/tenants/{tenant}/modules/changes",
            new
            {
                changes = new[] { new { key, status } },
                reason = status == "active" ? "contract" : "cancellation",
                note = (string?)null,
            },
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>Una bodega activa escrita por el repositorio de WMS, sin principal y sin pasar por la API (que exige el módulo).</summary>
    private static async Task<Guid> InsertWarehouseAsync(WebApplicationFactory<Program> factory, Guid tenant, string code)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var warehouse = Warehouse.Create(WarehouseId.New(), tenant, code, "Bodega existente", null, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IWarehouseRepository>().Add(warehouse);
        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        return warehouse.Id.Value;
    }

    /// <summary>Lo que hace el consumidor del inventario básico con un mensaje: una transacción, el aplicador y guardar.</summary>
    private static async Task ApplyPurchaseReceivedAsync(WebApplicationFactory<Program> factory, Guid tenant)
    {
        var at = DateTimeOffset.UtcNow;
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tenantId"] = tenant,
            ["purchaseOrderId"] = Guid.CreateVersion7(),
            ["version"] = 1,
            ["occurredAt"] = at,
            // La recepción manual de Compras: la única que el inventario básico asienta (DocumentStockMachine).
            ["origin"] = "Manual",
            ["lines"] = Array.Empty<object>(),
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<IInventoryEventApplier>().ApplyAsync(
            new InventoryMessage(Guid.CreateVersion7(), "purchases.order.received.v1", payload, at, 1), Ct);
        await unitOfWork.SaveChangesAsync(Ct);
    }

    private Task<long> EquipmentTypeCountAsync(Guid tenant) =>
        ScalarAsync<long>("SELECT count(*) FROM wms.equipment_types WHERE tenant_id = @t", ("t", tenant));

    private Task<long> WarehouseCountAsync(Guid tenant) =>
        ScalarAsync<long>("SELECT count(*) FROM wms.warehouses WHERE tenant_id = @t", ("t", tenant));

    private async Task<IReadOnlyList<WarehouseRow>> WarehousesAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id, code, name, is_principal, is_active, general_location_id FROM wms.warehouses WHERE tenant_id = @t", connection);
        command.Parameters.AddWithValue("t", tenant);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<WarehouseRow>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new WarehouseRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetBoolean(3),
                reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5)));
        }

        return rows;
    }

    private async Task<string[]> LocationCodesAsync(Guid warehouseId)
    {
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT code FROM wms.locations WHERE warehouse_id = @w ORDER BY code COLLATE \"C\"", connection);
        command.Parameters.AddWithValue("w", warehouseId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var codes = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            codes.Add(reader.GetString(0));
        }

        return [.. codes];
    }

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(host.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Ct);
        return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
    }

    private static HttpClient StubClient(
        WebApplicationFactory<Program> factory, Guid subjectId, Guid tenantId, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    private sealed record Registered(Guid TenantId, Guid OwnerUserId);

    private sealed record WarehouseRow(Guid Id, string Code, string Name, bool IsPrincipal, bool IsActive, Guid? GeneralLocationId);

    /// <summary>El aprovisionador real de WMS, salvo para los tenants marcados: ahí lanza, como una base caída.</summary>
    private sealed class FailingWmsProvisioner(IWmsProvisioner inner, ConcurrentDictionary<Guid, bool> failures) : IWmsProvisioner
    {
        public Task EnsureAsync(Guid tenantId, CancellationToken ct) =>
            failures.ContainsKey(tenantId)
                ? throw new InvalidOperationException("The WMS provisioner failed on purpose.")
                : inner.EnsureAsync(tenantId, ct);
    }

    internal sealed record LogEntry(LogLevel Level, string Message);

    internal sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyCollection<LogEntry> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Error)
                {
                    entries.Enqueue(new LogEntry(logLevel, formatter(state, exception)));
                }
            }
        }
    }

    private sealed class SeedFactory(string connectionString) : WebApplicationFactory<Program>
    {
        public ConcurrentDictionary<Guid, bool> Failures { get; } = new();

        public CapturingLoggerProvider Logs { get; } = new();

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
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");
            builder.UseSetting("Authentication:UseDevelopmentStub", "true");
            builder.UseSetting("Platform:OperatorTenantId", OperatorTenantId.ToString());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(Logs);
                var real = services.Single(descriptor => descriptor.ServiceType == typeof(IWmsProvisioner));
                services.Remove(real);
                services.AddScoped<IWmsProvisioner>(provider => new FailingWmsProvisioner(
                    (IWmsProvisioner)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), Failures));
            });
        }
    }
}
