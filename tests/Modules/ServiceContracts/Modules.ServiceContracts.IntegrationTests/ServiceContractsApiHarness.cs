using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Authorization.Application;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Modules.ServiceContracts.Application;
using Modules.ServiceContracts.Infrastructure.Reminders;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Modules.ServiceContracts.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de integración del módulo. Copia el de Suppliers: un
/// tenant con fila (sin ella no hay máscara de módulos ni reloj del tenant) y
/// <c>configureServices</c> en la fábrica.
/// </summary>
internal static class ServiceContractsApiHarness
{
    public const string TenantId = "01900000-0000-7000-8000-000000000001";
    public const string SubjectId = "01900000-0000-7000-8000-000000000002";
    public const string OtherTenantId = "01900000-0000-7000-8000-0000000000ff";
    public const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    public static string ServiceContractsUrl(string tenantId = TenantId) =>
        $"/api/v1/tenants/{tenantId}/billing";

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

    /// <summary>Un Postgres sin migrar, para las pruebas que migran sólo este módulo hasta una versión vieja y siembran por SQL: la
    /// imagen migrada ya trae la última versión.</summary>
    public static async Task<PostgreSqlContainer> StartEmptyDatabaseAsync()
    {
        var database = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .Build();
        await database.StartWithCleanPoolAsync(TestContext.Current.CancellationToken);
        return database;
    }

    /// <summary>
    /// Siembra la fila del tenant, sus roles de fábrica y sus módulos. Inserta únicamente las claves que faltan, por lo
    /// que se puede llamar dos veces sobre el mismo tenant.
    /// </summary>
    public static async Task SeedTenantAsync(
        QepApiFactory factory,
        string tenantId = TenantId,
        IEnumerable<TenantModuleKey>? modules = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId));
        var now = DateTimeOffset.UtcNow;
        var existing = await tenancy.Tenants.FindAsync(
            [id], TestContext.Current.CancellationToken);
        if (existing is null)
        {
            tenancy.Tenants.Add(Tenant.Create(
                id,
                // El slug es único en la base: un segundo tenant necesita el suyo.
                tenantId == TenantId ? "billing-api-tests" : $"billing-api-{tenantId[^2..]}",
                "Billing API Tests",
                "es-CO",
                "America/Bogota",
                "yyyy-MM-dd",
                MembershipId.New(),
                now));
            await tenancy.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // El tenant se inserta directo y después del arranque, así que nace sin los roles que el alta le sembraría.
        await using var seeding = factory.Services.CreateAsyncScope();
        await seeding.ServiceProvider.GetRequiredService<ITenantRoleSeeder>()
            .SeedAsync(id.Value, TestContext.Current.CancellationToken);

        foreach (var key in modules ?? TenantModuleKeys.All)
        {
            await tenancy.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES ({id.Value}, {key.Value}, {now}, {TenantModuleSources.Seed})
                ON CONFLICT (tenant_id, module_key) DO NOTHING
                """,
                TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Inserta en <c>customers.customers</c> lo mínimo para que el cliente exista; ServiceContracts lo
    /// referencia por id suelto, así que las pruebas no necesitan pasar por el módulo Customers.
    /// </summary>
    public static async Task<Guid> SeedCustomerAsync(
        QepApiFactory factory,
        Guid tenantId,
        string name,
        string? phoneE164 = null,
        string? email = null,
        string? businessName = null)
    {
        var id = Guid.CreateVersion7();
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO customers.customers (id, tenant_id, name, business_name, is_active, phone_e164, email, completeness, whatsapp_user_id, with_retention, vat_surplus, version, created_at, updated_at)
            VALUES (@id, @tenantId, @name, @businessName, true, @phone, @email, 'Incomplete', @whatsAppUserId, false, false, 1, now(), now())
            """,
            connection);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("tenantId", tenantId);
        insert.Parameters.AddWithValue("name", name);
        // 'Incomplete' porque CK_customers_complete_fields (CustomersDbContext.CompleteFieldsCheck) exige CUC, documento,
        // y país a una ficha 'Complete'; ServiceContracts sólo necesita nombre, teléfono y correo.
        // Único por llamada: Customers puede exigir un whatsapp_user_id distinto por cliente.
        insert.Parameters.AddWithValue("whatsAppUserId", $"CO.{id:N}");
        insert.Parameters.AddWithValue("phone", (object?)phoneE164 ?? DBNull.Value);
        insert.Parameters.AddWithValue("email", (object?)email ?? DBNull.Value);
        insert.Parameters.AddWithValue("businessName", (object?)businessName ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Deja al cliente inactivo: ServiceContracts no le crea servicios nuevos (<c>billing.customer.inactive</c>).</summary>
    public static async Task DeactivateCustomerAsync(QepApiFactory factory, Guid customerId)
    {
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var update = new NpgsqlCommand(
            "UPDATE customers.customers SET is_active = false WHERE id = @id", connection);
        update.Parameters.AddWithValue("id", customerId);
        Assert.Equal(1, await update.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Siembra una membresía del tenant (con su usuario) con un rol de fábrica: <c>admin</c> y <c>billing</c> conceden
    /// <c>billing.service.manage</c>, <c>advisor</c> no. <paramref name="removed"/> la deja quitada.
    /// </summary>
    public static async Task<Guid> SeedMemberAsync(
        QepApiFactory factory,
        string email,
        string? displayName,
        string role,
        bool removed = false,
        string tenantId = TenantId,
        bool withUser = true)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var ct = TestContext.Current.CancellationToken;
        var tenant = await tenancy.Tenants.FindAsync([new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId))], ct);
        var now = DateTimeOffset.UtcNow;

        // withUser: false is a membership whose user row does not exist, so IUserDirectory.GetEmailAsync answers null (no email).
        var userId = UserId.New();
        if (withUser)
        {
            identity.Users.Add(User.CreateInvited(userId, email, now));
        }

        var membership = Membership.CreateActive(
            MembershipId.New(), userId.Value, tenant!.Id, [role], "test", now);
        if (displayName is not null)
        {
            membership.UpdateProfile(displayName, null, now);
        }

        if (removed)
        {
            membership.Remove(tenant, now);
        }

        tenancy.Memberships.Add(membership);
        await identity.SaveChangesAsync(ct);
        await tenancy.SaveChangesAsync(ct);
        return membership.Id.Value;
    }

    /// <summary>
    /// La membresía activa de quien llama (<see cref="SubjectId"/>) en el tenant: la que marca un cobro como pagado y la que
    /// resuelve <c>assignee=me</c>. Sin ella el stub sólo trae permisos y el handler responde 403.
    /// </summary>
    public static async Task<Guid> SeedCallerMembershipAsync(
        QepApiFactory factory, string displayName, string role = "admin", string tenantId = TenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;

        var user = User.CreateInvited(UserId.Parse(SubjectId), $"caller-{tenantId[^2..]}@example.com", now);
        identity.Users.Add(user);
        var membership = Membership.CreateActive(
            MembershipId.New(), user.Id.Value, new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId)), [role], "test", now);
        membership.UpdateProfile(displayName, null, now);
        tenancy.Memberships.Add(membership);
        await identity.SaveChangesAsync(ct);
        await tenancy.SaveChangesAsync(ct);
        return membership.Id.Value;
    }

    /// <summary>La cantidad de filas de <c>audit.entries</c> de una acción sobre un recurso: la auditoría atómica no tiene API de lectura acá.</summary>
    public static async Task<int> CountAuditEntriesAsync(QepApiFactory factory, string action, string resourceId)
    {
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM audit.entries WHERE action = @action AND resource_id = @resourceId",
            connection);
        count.Parameters.AddWithValue("action", action);
        count.Parameters.AddWithValue("resourceId", resourceId);
        return (int)(long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    // El stub concede sólo los defaults de tenancy cuando X-Permissions no está, así que el permiso
    // de billing se pide explícito: cada 403 queda atribuible al permiso o al tenant.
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

    public static HttpClient CreateManager(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ServiceContractsPermissions.Read, ServiceContractsPermissions.Manage);

    public static HttpClient CreateReader(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ServiceContractsPermissions.Read);

    /// <summary>Abre base, fábrica y tenant sembrado: el arranque que repiten todas las pruebas.</summary>
    public static async Task<(PostgreSqlContainer Database, QepApiFactory Factory)> OpenAsync(
        IEnumerable<TenantModuleKey>? modules = null)
    {
        var database = await StartDatabaseAsync();
        var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, modules: modules);
        return (database, factory);
    }

    public static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    /// <param name="configureServices">
    /// Sustituciones de servicios para la prueba; corre después del registro de la aplicación.
    /// </param>
    /// <param name="runReminderWorker">
    /// El worker diario de cobros apagado por defecto: las pruebas llaman al procesador directo y un tick propio competiría con
    /// ellas. Mismo interruptor que <c>runDeliveryWorkers</c> en <c>NotificationsApiFactory</c>.
    /// </param>
    public sealed class QepApiFactory(
        string connectionString, Action<IServiceCollection>? configureServices = null, bool runReminderWorker = false)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijado, nunca heredado de appsettings.json: con "infobip" y las claves ausentes el
            // validador de Notifications falla al arrancar. SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            // Fijado: los user-secrets del developer pueden traer Seed:Enabled=true y sembrar datos
            // en el tenant de pruebas. El harness no depende del entorno del shell.
            builder.UseSetting("Seed:Enabled", "false");

            if (!runReminderWorker)
            {
                builder.ConfigureServices(services =>
                {
                    foreach (var descriptor in services
                        .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                            && descriptor.ImplementationType == typeof(ServiceContractsReminderWorker))
                        .ToList())
                    {
                        services.Remove(descriptor);
                    }
                });
            }

            if (configureServices is not null)
            {
                builder.ConfigureServices(configureServices);
            }
        }
    }
}
