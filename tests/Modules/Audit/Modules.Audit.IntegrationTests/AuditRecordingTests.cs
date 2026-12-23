using Qep.Testing;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Audit.Infrastructure.Messaging;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Modules.Audit.IntegrationTests;

public sealed class AuditRecordingTests
{
    private const string SeededTenantId = "01900000-0000-7000-8000-000000000001";
    private const string AdminSubjectId = "01900000-0000-7000-8000-000000000002";
    private const string AuditEventName = "platform.audit.recorded.v1";
    private static readonly string[] DefaultRoles = ["advisor"];

    // Camino atómico (ADR 0019): una acción de Tenancy escribe su entrada de auditoría en la
    // tabla audit.entries (de Audit) de forma síncrona, en la misma transacción que el cambio.
    [Fact]
    public async Task InviteWritesAuditEntryAtomicallyToAuditStore()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateAdminClient(factory);
        await SeedTenantAsync(factory);
        var email = NewEmail();

        var response = await InviteAsync(client, email);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var membership = await response.Content.ReadFromJsonAsync<MembershipPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(membership);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        // La fila de auditoría está presente inmediatamente después del request (no es eventual).
        var row = await QueryRowAsync(
            connection,
            """
            SELECT actor_id::text, actor_type, outcome, source
            FROM audit.entries
            WHERE resource_id = @resourceId AND action = 'tenancy.membership.invited'
            """,
            ("resourceId", membership!.Id.ToString()));
        Assert.NotNull(row);
        Assert.Equal(AdminSubjectId, row![0]);
        Assert.Equal("Human", row[1]);
        Assert.Equal("success", row[2]);
        Assert.Equal("tenancy", row[3]);
    }

    // Camino operativo (ADR 0019): un evento de auditoría del Outbox de plataforma lo proyecta
    // el worker de fondo a audit.entries, exactamente una vez (idempotente por el inbox de Audit).
    [Fact]
    public async Task OperationalAuditEventIsProjectedExactlyOnce()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        // Construir el cliente de la factory arranca el host: corren las migraciones y el worker.
        using var client = factory.CreateClient();

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var resourceId = Guid.NewGuid().ToString();
        var occurredAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var payload = $$"""
            {"tenantId":"{{SeededTenantId}}","actorId":"{{AdminSubjectId}}","actorType":"System","action":"tenancy.tenant.decommissioned","resourceType":"tenant","resourceId":"{{resourceId}}","outcome":"success","changedFields":[],"source":"tenancy","occurredAt":"{{occurredAt}}"}
            """;
        await SeedAuditOutboxAsync(connection, payload);

        var count = await WaitForAuditCountAsync(connection, resourceId, expected: 1);
        Assert.Equal(1L, count);

        // Los ticks de sondeo posteriores no proyectan un duplicado.
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Equal(1L, await CountAuditAsync(connection, resourceId));
    }

    // Un mensaje que reintentar no arregla no puede detener la proyección de todos los tenants (tarjeta 551): se aparta (se marca en el
    // inbox sin escribir la entrada) y el resto sigue. Va primero en el orden de occurred_at: antes de la corrección, el primero fallaba
    // en cada tick y los demás nunca se proyectaban.
    [Fact]
    public async Task AMessageThatCannotBeProjectedIsSetAsideAndTheRestKeepFlowing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var occurredAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string Payload(string resourceId, bool withActor = true) => $$"""
            {"tenantId":"{{SeededTenantId}}",{{(withActor ? $"\"actorId\":\"{AdminSubjectId}\"," : string.Empty)}}"actorType":"System","action":"tenancy.tenant.decommissioned","resourceType":"tenant","resourceId":"{{resourceId}}","outcome":"success","changedFields":[],"source":"tenancy","occurredAt":"{{occurredAt}}"}
            """;

        // (a) un resource_id de 200 caracteres: varchar(150) lo rechaza al guardar (22001).
        var tooLong = new string('x', 200);
        var tooLongMessage = await SeedAuditOutboxAsync(connection, Payload(tooLong));
        // (b) sin actorId: el payload no se puede leer.
        var unreadable = Guid.NewGuid().ToString();
        var unreadableMessage = await SeedAuditOutboxAsync(connection, Payload(unreadable, withActor: false));
        // (c) uno válido, sembrado después de los dos.
        var healthy = Guid.NewGuid().ToString();
        var healthyMessage = await SeedAuditOutboxAsync(connection, Payload(healthy));

        Assert.Equal(1L, await WaitForAuditCountAsync(connection, healthy, expected: 1));

        // Los dos apartados no escribieron entrada, quedaron marcados en el inbox y siguen en el outbox (se pueden reproyectar).
        Assert.Equal(0L, await CountAuditAsync(connection, tooLong));
        Assert.Equal(0L, await CountAuditAsync(connection, unreadable));
        foreach (var messageId in new[] { tooLongMessage, unreadableMessage })
        {
            Assert.Equal(1L, await CountAsync(
                connection, "SELECT count(*) FROM audit.inbox_messages WHERE consumer = 'audit.projection' AND message_id = @id", messageId));
            Assert.Equal(1L, await CountAsync(connection, "SELECT count(*) FROM platform.outbox_messages WHERE id = @id", messageId));
            // Tarjeta 720: la marca que distingue un apartado de un proyectado; sin ella, la purga del outbox borraría su única copia.
            Assert.Equal(1L, await CountAsync(
                connection, "SELECT count(*) FROM audit.inbox_messages WHERE message_id = @id AND set_aside_at IS NOT NULL", messageId));
        }

        Assert.Equal(1L, await CountAsync(
            connection, "SELECT count(*) FROM audit.inbox_messages WHERE message_id = @id AND set_aside_at IS NULL", healthyMessage));
    }

    // Una falla que reintentar sí puede arreglar (aquí, 40001 serialization_failure; en producción, la conexión, un timeout o el 23505 del inbox
    // cuando otra réplica ya proyectó el mensaje) no aparta el mensaje: el lote sigue con los demás, el malo queda sin inbox para el tick
    // siguiente y el resultado es false, para no volver a sondear de inmediato el mismo mensaje que fallaría en bucle. El lote va lleno
    // (50 = BatchSize) para que el false lo decida el `!failed` y no un lote corto. El worker del host se apaga: la prueba lo invoca a mano.
    [Fact]
    public async Task AMessageThatFailsAndIsRetriedKeepsTheRestFlowingAndDoesNotRepollRightAway()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString()).WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                foreach (var descriptor in services
                    .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                        && descriptor.ImplementationType == typeof(AuditProjectionWorker))
                    .ToList())
                {
                    services.Remove(descriptor);
                }
            }));
        using var client = factory.CreateClient();

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using (var trigger = new NpgsqlCommand(
            """
            CREATE FUNCTION audit.fail_on_poison() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.resource_id = 'poison' THEN
                    RAISE EXCEPTION 'poisoned' USING ERRCODE = '40001';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER fail_on_poison BEFORE INSERT ON audit.entries
                FOR EACH ROW EXECUTE FUNCTION audit.fail_on_poison();
            """,
            connection))
        {
            await trigger.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var occurredAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string Payload(string resourceId) => $$"""
            {"tenantId":"{{SeededTenantId}}","actorId":"{{AdminSubjectId}}","actorType":"System","action":"tenancy.tenant.decommissioned","resourceType":"tenant","resourceId":"{{resourceId}}","outcome":"success","changedFields":[],"source":"tenancy","occurredAt":"{{occurredAt}}"}
            """;

        var poisonMessage = await SeedAuditOutboxAsync(connection, Payload("poison"));
        var healthy = new List<string>();
        for (var index = 0; index < 49; index++)
        {
            var resourceId = Guid.NewGuid().ToString();
            healthy.Add(resourceId);
            await SeedAuditOutboxAsync(connection, Payload(resourceId));
        }

        var worker = new AuditProjectionWorker(
            factory.Services.GetRequiredService<IQueueDoorbell>(),
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuditProjectionWorker>.Instance);

        var repoll = await worker.ProcessBatchAsync(TestContext.Current.CancellationToken);

        Assert.False(repoll);
        foreach (var resourceId in healthy)
        {
            Assert.Equal(1L, await CountAuditAsync(connection, resourceId));
        }

        Assert.Equal(0L, await CountAuditAsync(connection, "poison"));
        Assert.Equal(0L, await CountAsync(
            connection, "SELECT count(*) FROM audit.inbox_messages WHERE consumer = 'audit.projection' AND message_id = @id", poisonMessage));
        Assert.Equal(1L, await CountAsync(connection, "SELECT count(*) FROM platform.outbox_messages WHERE id = @id", poisonMessage));
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql, Guid id)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task<Guid> SeedAuditOutboxAsync(NpgsqlConnection connection, string payload)
    {
        var messageId = Guid.CreateVersion7();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO platform.outbox_messages
                (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES (@id, @eventName, @payload::jsonb, @correlationId, @occurredAt, 0)
            """,
            connection);
        command.Parameters.AddWithValue("id", messageId);
        command.Parameters.AddWithValue("eventName", AuditEventName);
        command.Parameters.AddWithValue("payload", payload);
        command.Parameters.AddWithValue("correlationId", Guid.NewGuid().ToString());
        command.Parameters.AddWithValue("occurredAt", DateTimeOffset.UtcNow);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return messageId;
    }

    private static async Task<long> WaitForAuditCountAsync(
        NpgsqlConnection connection,
        string resourceId,
        long expected)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var count = await CountAuditAsync(connection, resourceId);
            if (count >= expected)
            {
                return count;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        }

        return await CountAuditAsync(connection, resourceId);
    }

    private static async Task<long> CountAuditAsync(NpgsqlConnection connection, string resourceId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM audit.entries WHERE resource_id = @resourceId",
            connection);
        command.Parameters.AddWithValue("resourceId", resourceId);
        var result = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static async Task<string[]?> QueryRowAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(
            TestContext.Current.CancellationToken);
        if (!await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            return null;
        }

        var values = new string[reader.FieldCount];
        for (var index = 0; index < reader.FieldCount; index++)
        {
            values[index] = reader.GetValue(index).ToString() ?? string.Empty;
        }

        return values;
    }

    /// <summary>
    /// Desde la FK de <c>memberships.tenant_id</c> a <c>tenants</c> (ae19c5c), invitar en un tenant que
    /// no existe en la base falla con 23503: el stub de desarrollo deja autodeclarar el tenant, pero la
    /// membresía nueva necesita su fila. Mismo patrón que <c>SeedSeededTenantAsync</c> en las pruebas
    /// de Tenancy. El <c>ownerMembershipId</c> es nuevo y nunca se persiste, así que no aparece en
    /// ningún roster.
    /// </summary>
    private static async Task SeedTenantAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        dbContext.Tenants.Add(Tenant.Create(
            new TenantId(Guid.Parse(SeededTenantId)),
            "auditoria",
            "Auditoría",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            MembershipId.New(),
            DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // El tenant se inserta directo y después del arranque, así que nace sin los roles que el alta le sembraría.
        await using var seeding = factory.Services.CreateAsyncScope();
        await seeding.ServiceProvider.GetRequiredService<ITenantRoleSeeder>()
            .SeedAsync(Guid.Parse(SeededTenantId), TestContext.Current.CancellationToken);
    }

    private static string NewEmail() => $"invitee-{Guid.NewGuid():N}@example.com";

    private static async Task<HttpResponseMessage> InviteAsync(HttpClient client, string email)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/tenants/{SeededTenantId}/memberships")
        {
            Content = JsonContent.Create(new { email, displayName = "Ana Pérez", roles = DefaultRoles }),
        };
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        return await MigratedPostgres.StartAsync(
            async connectionString =>
            {
                await using var factory = new QepApiFactory(connectionString);
                _ = factory.Services;
            },
            TestContext.Current.CancellationToken);
    }

    private static HttpClient CreateAdminClient(QepApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", AdminSubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", SeededTenantId);
        // El admin invita: declara sus permisos (techo de privilegios).
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', StubPermissions.Admin(factory.Services)));
        return client;
    }

    private sealed record MembershipPayload(Guid Id, Guid UserId, Guid TenantId, string State);

    private sealed class QepApiFactory(string connectionString)
        : WebApplicationFactory<Program>
    {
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
            // Fijado, no heredado: appsettings.json lleva el proveedor con el que se despliega el
            // producto, y una suite de integración que depende de eso termina dependiendo de las
            // credenciales de quien la corra. Con "infobip" y las claves de Infobip ausentes —CI,
            // un clon nuevo— NotificationsOptionsValidator falla al arrancar y todas las pruebas
            // del archivo mueren antes de llegar a su aserción.
            // El canal de log es el default de desarrollo (SDD-CT-03). SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        }
    }
}
