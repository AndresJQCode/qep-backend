using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Infrastructure.CustomerDeletion;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-11-10 (borrar clientes) A-9: Messaging consume <c>customers.customer.media-released.v1</c> y borra de R2 las claves
/// que el borrado del cliente dejó sin dueño. El borrado ya confirmó: una falla de R2 sólo deja objetos que se reintentan.</summary>
public sealed class CustomerMediaPurgeTests
{
    private const string EventName = "customers.customer.media-released.v1";
    private const string Consumer = "messaging.customer-media-purge";

    private static readonly Guid Tenant = Guid.Parse("0199a1b2-0000-7000-8000-00000000c0de");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryKeyOfTheEventIsDeleted()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var bucket = new FakeMessagingBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        var keys = new[] { $"messaging/{Tenant}/a.jpg", $"messaging/{Tenant}/b.pdf" };
        foreach (var key in keys)
        {
            await bucket.UploadAsync(key, new MemoryStream([1, 2, 3]), 3, "application/octet-stream", Ct);
        }

        await bucket.UploadAsync($"messaging/{Tenant}/other.jpg", new MemoryStream([9]), 1, "image/jpeg", Ct);
        await InsertEventAsync(connectionString, Tenant, keys);

        var processed = await host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>().ProcessPendingAsync(Ct);

        Assert.Equal(1, processed);
        Assert.Equal([$"messaging/{Tenant}/other.jpg"], bucket.Objects.Keys.ToArray());
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
    }

    [Fact]
    public async Task AFailedDeleteIsRetried()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var bucket = new FailingOnceBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        var key = $"messaging/{Tenant}/a.jpg";
        await bucket.UploadAsync(key, new MemoryStream([1]), 1, "image/jpeg", Ct);
        await InsertEventAsync(connectionString, Tenant, [key]);
        var processor = host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>();

        Assert.Equal(0, await processor.ProcessPendingAsync(Ct));
        Assert.Equal(0L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
        Assert.Contains(key, bucket.Objects.Keys);

        // El reclamo del intento fallido vence: el mensaje vuelve al lote.
        await ExecuteAsync(connectionString, $"UPDATE messaging.inbox_messages SET claimed_until = now() - interval '1 minute' WHERE consumer = '{Consumer}'");

        Assert.Equal(1, await processor.ProcessPendingAsync(Ct));
        Assert.Empty(bucket.Objects);
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
    }

    /// <summary>Mientras borra, el reclamo es el fijo de 2 minutos: un borrado lento en R2 no deja que otra réplica tome el
    /// mensaje.</summary>
    [Fact]
    public async Task TheClaimLastsTheFixedLeaseWhileTheKeysAreDeleted()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        DateTime? claimedUntil = null;
        var bucket = new ObservingBucket(async () => claimedUntil = await ScalarAsync<DateTime>(
            connectionString, $"SELECT claimed_until AT TIME ZONE 'UTC' FROM messaging.inbox_messages WHERE consumer = '{Consumer}'"));
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        var processor = host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>();
        await InsertEventAsync(connectionString, Tenant, [$"messaging/{Tenant}/a.jpg"]);
        var startedAt = DateTime.UtcNow;

        Assert.Equal(1, await processor.ProcessPendingAsync(Ct));

        Assert.True(claimedUntil >= startedAt + TimeSpan.FromMinutes(2) - TimeSpan.FromSeconds(1), $"claimed_until = {claimedUntil:O}");
    }

    /// <summary>Tras una falla el mensaje espera el primer paso de la curva (5 s) contado desde la falla: no vuelve antes y, al
    /// vencer, cuenta el segundo intento.</summary>
    [Fact]
    public async Task AFailedDeleteWaitsForTheRetryCurveAndIsRetriedWhenItExpires()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var bucket = new FailingOnceBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        var processor = host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>();
        // Una pasada sin avisos calienta el modelo de EF, para que el instante de abajo no cargue con el arranque.
        Assert.Equal(0, await processor.ProcessPendingAsync(Ct));
        var key = $"messaging/{Tenant}/a.jpg";
        await bucket.UploadAsync(key, new MemoryStream([1]), 1, "image/jpeg", Ct);
        await InsertEventAsync(connectionString, Tenant, [key]);
        var before = DateTime.UtcNow;

        Assert.Equal(0, await processor.ProcessPendingAsync(Ct));

        Assert.Contains(key, bucket.Objects.Keys);
        Assert.Equal(1, await AttemptsAsync(connectionString));
        Assert.Equal(0L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
        var claimedUntil = await ScalarAsync<DateTime>(connectionString, $"SELECT claimed_until AT TIME ZONE 'UTC' FROM messaging.inbox_messages WHERE consumer = '{Consumer}'");
        // 5 s de la curva desde la falla (la escribe ScheduleRetryAsync), con 2 s de margen de reloj.
        Assert.InRange(claimedUntil, before + TimeSpan.FromSeconds(3), before + TimeSpan.FromSeconds(7));

        Assert.Equal(0, await processor.ProcessPendingAsync(Ct));
        Assert.Equal(1, await AttemptsAsync(connectionString));

        await ExecuteAsync(connectionString, $"UPDATE messaging.inbox_messages SET claimed_until = now() - interval '1 second' WHERE consumer = '{Consumer}'");

        Assert.Equal(1, await processor.ProcessPendingAsync(Ct));
        Assert.Empty(bucket.Objects);
        Assert.Equal(2, await AttemptsAsync(connectionString));
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
    }

    private static Task<int> AttemptsAsync(string connectionString) =>
        ScalarAsync<int>(connectionString, $"SELECT attempts FROM messaging.inbox_messages WHERE consumer = '{Consumer}'");

    [Fact]
    public async Task AMissingKeyIsNotAnError()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var bucket = new FakeMessagingBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        await InsertEventAsync(connectionString, Tenant, [$"messaging/{Tenant}/never-existed.jpg"]);

        var processed = await host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>().ProcessPendingAsync(Ct);

        Assert.Equal(1, processed);
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
    }

    /// <summary>Final review I-4: el borrado en R2 es permanente, así que sólo se borra lo que vive bajo el prefijo del tenant del aviso
    /// (<c>messaging/{tenant}/</c> o <c>messaging/scheduled/{tenant}/</c>). Una clave de otro tenant o del staging se salta.</summary>
    [Fact]
    public async Task AKeyOutsideTheTenantPrefixesIsSkipped()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var bucket = new FakeMessagingBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        var other = Guid.Parse("0199a1b2-0000-7000-8000-0000000f0e19");
        var own = $"messaging/{Tenant}/a.jpg";
        var scheduled = $"messaging/scheduled/{Tenant}/b.jpg";
        var foreign = $"messaging/{other}/c.jpg";
        var staging = $"messaging/staging/{Tenant}/{Guid.NewGuid()}/{Guid.NewGuid()}/{Guid.NewGuid()}.jpg";
        foreach (var key in new[] { own, scheduled, foreign, staging })
        {
            await bucket.UploadAsync(key, new MemoryStream([1]), 1, "image/jpeg", Ct);
        }

        await InsertEventAsync(connectionString, Tenant, [own, foreign, scheduled, staging]);

        var processed = await host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>().ProcessPendingAsync(Ct);

        Assert.Equal(1, processed);
        Assert.Equal(new[] { foreign, staging }.Order(StringComparer.Ordinal), bucket.Objects.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
    }

    /// <summary>Final review I-4: una clave vacía no vuelve malformado el aviso entero; se salta y las demás se borran.</summary>
    [Fact]
    public async Task AnEmptyKeyIsSkippedWhileTheValidOnesAreDeleted()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que sustituye servicios o configuración (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var bucket = new FakeMessagingBucket();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IMessagingMediaStore>(bucket)));
        var key = $"messaging/{Tenant}/a.jpg";
        await bucket.UploadAsync(key, new MemoryStream([1]), 1, "image/jpeg", Ct);
        await InsertEventAsync(connectionString, Tenant, ["", key]);

        var processed = await host.Services.GetRequiredService<ICustomerMediaPurgeProcessor>().ProcessPendingAsync(Ct);

        Assert.Equal(1, processed);
        Assert.Empty(bucket.Objects);
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM messaging.inbox_messages WHERE consumer = '{Consumer}' AND processed_at IS NOT NULL"));
    }

    // La fila que escribe CustomerMediaReleasePublisher en la transacción del borrado.
    private static async Task InsertEventAsync(string connectionString, Guid tenantId, string[] storageKeys) =>
        Assert.Equal(1, await ExecuteAsync(
            connectionString,
            """
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, processed_at, attempts)
            VALUES (@id, @eventName, @payload::jsonb, 'customer-media-purge-tests', now(), now(), 0)
            """,
            ("id", Guid.NewGuid()), ("eventName", EventName),
            ("payload", JsonSerializer.Serialize(new { tenantId, customerId = Guid.NewGuid(), storageKeys }))));

    /// <summary>Un bucket que corre <paramref name="whileDeleting"/> en cada borrado.</summary>
    private sealed class ObservingBucket(Func<Task> whileDeleting) : IMessagingMediaStore
    {
        public async Task DeleteAsync(string key, CancellationToken cancellationToken) => await whileDeleting();

        public Task UploadAsync(string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MediaStreamDto?> OpenReadAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Uri> CreateDownloadUrlAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>R2 caído en el primer borrado: el segundo intento funciona.</summary>
    private sealed class FailingOnceBucket : IMessagingMediaStore
    {
        private bool failed;

        public Dictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);

        public async Task UploadAsync(string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Objects[key] = buffer.ToArray();
        }

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            if (!failed)
            {
                failed = true;
                throw new HttpRequestException("R2 no responde.");
            }

            Objects.Remove(key);
            return Task.CompletedTask;
        }

        public Task<MediaStreamDto?> OpenReadAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Uri> CreateDownloadUrlAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
