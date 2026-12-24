using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Storage.Application;
using Modules.Storage.Infrastructure.ChatbotMedia;
using Modules.Storage.Infrastructure.HrDocuments;
using Modules.Storage.Infrastructure.ObjectStorage;
using Modules.Storage.Infrastructure.PaymentProofs;
using Modules.Storage.Infrastructure.Persistence;
using Modules.Storage.Infrastructure.ProductImages;
using Modules.Storage.Infrastructure.TemplateImages;
using Modules.Storage.Infrastructure.UnreferencedFiles;
using Npgsql;
using Qep.Testing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Testcontainers.PostgreSql;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de los comprobantes de pago v2 (spec 2026-09-16): la
/// subida, el movimiento al bucket público, la descarga, el barrido de staging y la reconciliación.
/// Aparte de StorageFlowTests porque éstas necesitan los dos buckets en memoria y, desde Task 7,
/// correr a mano los procesadores de los workers.
/// </summary>
internal static class PaymentProofStorageHarness
{
    public static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000000001");

    public static readonly Guid SubjectId = Guid.Parse("01900000-0000-7000-8000-000000000002");

    private const string Permissions = "storage.file.upload,storage.file.read,storage.file.delete";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string FilesUrl { get; } = $"/api/v1/tenants/{TenantId}/files";

    public static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        return await MigratedPostgres.StartAsync(
            async connectionString =>
            {
                await using var factory = new StorageApiFactory(connectionString);
                _ = factory.Services;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>Un Postgres sin migrar, para las pruebas que bajan y suben migraciones con datos propios: la imagen migrada trae filas
    /// de su arranque que esas pruebas no esperan.</summary>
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

    public static HttpClient CreateClient(StorageApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantId.ToString());
        client.DefaultRequestHeaders.Add("X-Permissions", Permissions);
        return client;
    }

    /// <summary>Abre la sesión de subida y simula que R2 acepta el PUT firmado. Devuelve el id y la
    /// clave de staging.</summary>
    public static async Task<UploadedFile> UploadAsync(
        HttpClient client,
        StorageApiFactory factory,
        string ownerType,
        string name,
        string mimeType,
        byte[] payload)
    {
        using var response = await client.PostAsJsonAsync(
            FilesUrl,
            new { ownerId = SubjectId, ownerType, name, mimeType, sizeBytes = payload.Length },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<UploadSessionPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(session);
        factory.ObjectStorage.Upload(session.StorageKey, payload);
        return new UploadedFile(session.FileResourceId, session.StorageKey);
    }

    public static Task<HttpResponseMessage> CompleteAsync(HttpClient client, Guid fileId) =>
        client.PostAsync(
            $"{FilesUrl}/{fileId}/complete", content: null, TestContext.Current.CancellationToken);

    /// <summary>Sube y completa, y exige 200.</summary>
    public static async Task<UploadedFile> CreateAvailableAsync(
        HttpClient client,
        StorageApiFactory factory,
        string ownerType,
        string name,
        string mimeType,
        byte[] payload)
    {
        var uploaded = await UploadAsync(client, factory, ownerType, name, mimeType, payload);
        using var response = await CompleteAsync(client, uploaded.FileId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return uploaded;
    }

    public static async Task<byte[]> PngAsync(int width, int height)
    {
        using var image = new Image<Rgba32>(width, height, Color.CornflowerBlue);
        await using var output = new MemoryStream();
        await image.SaveAsPngAsync(output, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    public static byte[] Pdf() => "%PDF-1.7\ncomprobante"u8.ToArray();

    /// <summary>Corre hacia atrás la creación de un archivo, directo en la base: la retención es de
    /// horas y el reloj del host no se corre por prueba.</summary>
    public static async Task BackdateAsync(string connectionString, Guid fileId, TimeSpan age)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE storage.file_resources SET created_at = @createdAt WHERE id = @id", connection);
        command.Parameters.AddWithValue("createdAt", DateTimeOffset.UtcNow - age);
        command.Parameters.AddWithValue("id", fileId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Un tick del barrido de staging, a mano: el worker espera StagingCleanupMinutes antes
    /// del primero.</summary>
    public static async Task RunStagingCleanupAsync(StorageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IStagingCleanupProcessor>()
            .CleanupAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Las auditorías que Storage dejó en el outbox de plataforma.</summary>
    public static async Task<IReadOnlyList<AuditPayload>> AuditEventsAsync(StorageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var payloads = await dbContext.Outbox
            .AsNoTracking()
            .Where(message => message.EventName == "platform.audit.recorded.v1")
            .Select(message => message.PayloadJson)
            .ToListAsync(TestContext.Current.CancellationToken);
        return payloads
            .Select(payload => JsonSerializer.Deserialize<AuditPayload>(payload, Json)!)
            .ToArray();
    }

    /// <summary>Una corrida de la reconciliación, a mano: el worker espera IntervalHours antes de la
    /// primera.</summary>
    public static async Task<PaymentProofOrphanCleanupResult> RunOrphanCleanupAsync(StorageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentProofOrphanCleanupProcessor>()
            .CleanupAsync(TestContext.Current.CancellationToken);
    }

    public static string NewPublicKey(string extension) =>
        $"payment-proofs/{Guid.CreateVersion7():N}{extension}";

    /// <summary>Escribe en el outbox de plataforma el evento que Quotations escribe al adjuntar
    /// (spec 2026-09-16, D9), con el nombre y los campos del contrato escritos a mano: si Quotations
    /// o Storage los cambian por separado, estas pruebas lo ven. Devuelve el id del mensaje.</summary>
    public static Task<Guid> AddAttachedEventAsync(
        StorageApiFactory factory, params (Guid FileId, string? PublicStorageKey)[] proofs) =>
        AddAttachedEventForTenantAsync(factory, TenantId, proofs);

    /// <summary>El mismo evento con otro <c>tenantId</c>, para ejercer el aislamiento de tenant.
    /// Deja además en el bucket público la copia de cada clave, como la deja Quotations antes de guardar
    /// el pedido (D9): el movimiento verifica que exista antes de borrar el temporal. Una prueba que
    /// quiere la copia ausente la quita después con <c>PublicObjectStorage.Remove</c>.</summary>
    public static Task<Guid> AddAttachedEventForTenantAsync(
        StorageApiFactory factory, Guid tenantId, params (Guid FileId, string? PublicStorageKey)[] proofs)
    {
        foreach (var proof in proofs)
        {
            if (proof.PublicStorageKey is { } publicKey && !factory.PublicObjectStorage.Exists(publicKey))
            {
                factory.PublicObjectStorage.Put(publicKey, DateTimeOffset.UtcNow);
            }
        }

        return AddAttachedEventPayloadAsync(
            factory,
            JsonSerializer.Serialize(new
            {
                tenantId,
                orderId = Guid.CreateVersion7(),
                proofs = proofs
                    .Select(proof => new { fileId = proof.FileId, publicStorageKey = proof.PublicStorageKey })
                    .ToArray(),
            }));
    }

    /// <summary>El evento de adjunto con el payload tal cual, para ejercer mensajes mal formados.</summary>
    public static async Task<Guid> AddAttachedEventPayloadAsync(StorageApiFactory factory, string payloadJson)
    {
        var id = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        dbContext.Outbox.Add(new StorageOutboxMessage
        {
            Id = id,
            EventName = "quotations.order.payment-proofs-attached.v1",
            PayloadJson = payloadJson,
            CorrelationId = id.ToString(),
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Un lote del worker de movimiento, a mano: el hosted service no corre en este host
    /// (ver <see cref="StorageApiFactory"/>).</summary>
    public static async Task<int> RunMoveAsync(StorageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentProofMoveProcessor>()
            .ProcessPendingAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<bool> IsProcessedByMoveAsync(StorageApiFactory factory, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await dbContext.Inbox.AnyAsync(
            entry => entry.Consumer == "storage.payment-proof-move" && entry.MessageId == messageId,
            TestContext.Current.CancellationToken);
    }

    /// <summary>Escribe en el outbox el evento que Quotations escribe al reemplazar o quitar un
    /// comprobante (spec 2026-09-16, D19), con el nombre y los campos del contrato escritos a mano, igual
    /// que <see cref="AddAttachedEventAsync"/>. Una clave null es un comprobante sin copia. Devuelve el id
    /// del mensaje.</summary>
    public static Task<Guid> AddDetachedEventAsync(
        StorageApiFactory factory, params (Guid FileId, string? PublicStorageKey)[] proofs) =>
        AddDetachedEventForTenantAsync(factory, TenantId, proofs);

    /// <summary>El mismo evento con otro <c>tenantId</c>, para ejercer el aislamiento de tenant.</summary>
    public static Task<Guid> AddDetachedEventForTenantAsync(
        StorageApiFactory factory, Guid tenantId, params (Guid FileId, string? PublicStorageKey)[] proofs) =>
        AddDetachedEventPayloadAsync(
            factory,
            JsonSerializer.Serialize(new
            {
                tenantId,
                orderId = Guid.CreateVersion7(),
                proofs = proofs
                    .Select(proof => new { fileId = proof.FileId, publicStorageKey = proof.PublicStorageKey })
                    .ToArray(),
            }));

    /// <summary>El evento de retiro con el payload tal cual, para ejercer mensajes mal formados.</summary>
    public static async Task<Guid> AddDetachedEventPayloadAsync(StorageApiFactory factory, string payloadJson)
    {
        var id = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        dbContext.Outbox.Add(new StorageOutboxMessage
        {
            Id = id,
            EventName = "quotations.order.payment-proofs-detached.v1",
            PayloadJson = payloadJson,
            CorrelationId = id.ToString(),
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Un lote del retiro, a mano: en producción lo corre PaymentProofMoveWorker, que no corre
    /// en este host (ver <see cref="StorageApiFactory"/>).</summary>
    public static async Task<int> RunDetachAsync(StorageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentProofDetachProcessor>()
            .ProcessPendingAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>El purgador de Storage de la eliminación de empresa, a mano: borra sus filas y sus objetos privados. Devuelve cuántas
    /// filas se llevó.</summary>
    public static async Task<int> PurgeTenantFilesAsync(StorageApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(item => item.Source == "storage");
        return await purger.PurgeAsync(tenantId, TestContext.Current.CancellationToken);
    }

    public static async Task<bool> IsProcessedByDetachAsync(StorageApiFactory factory, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await dbContext.Inbox.AnyAsync(
            entry => entry.Consumer == "storage.payment-proof-detach" && entry.MessageId == messageId,
            TestContext.Current.CancellationToken);
    }

    /// <summary>Escribe en el outbox el evento que Catalog escribe al soltar fotos de producto (spec
    /// 2026-11-08), con el nombre y los campos del contrato escritos a mano, igual que
    /// <see cref="AddDetachedEventAsync"/>. Devuelve el id del mensaje.</summary>
    public static Task<Guid> AddImagesReleasedEventAsync(
        StorageApiFactory factory, Guid tenantId, params Guid[] fileIds) =>
        AddImagesReleasedPayloadAsync(factory, JsonSerializer.Serialize(new { tenantId, fileIds }));

    /// <summary>El evento de fotos soltadas con el payload tal cual, para ejercer mensajes mal formados.</summary>
    public static async Task<Guid> AddImagesReleasedPayloadAsync(StorageApiFactory factory, string payloadJson)
    {
        var id = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        dbContext.Outbox.Add(new StorageOutboxMessage
        {
            Id = id,
            EventName = "catalog.product.images-released.v1",
            PayloadJson = payloadJson,
            CorrelationId = id.ToString(),
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Un lote de las fotos soltadas, a mano: el hosted service no corre en este host (ver
    /// <see cref="StorageApiFactory"/>).</summary>
    public static async Task<int> RunImageReleaseAsync(StorageApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProductImageReleaseProcessor>()
            .ProcessPendingAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<bool> IsProcessedByImageReleaseAsync(StorageApiFactory factory, Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        return await dbContext.Inbox.AnyAsync(
            entry => entry.Consumer == "storage.product-image-release" && entry.MessageId == messageId,
            TestContext.Current.CancellationToken);
    }

    /// <summary>Las claves de las variantes de un archivo, leídas con SQL.</summary>
    public static async Task<IReadOnlyList<string>> VariantKeysAsync(string connectionString, Guid fileId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT storage_key FROM storage.file_variants WHERE file_resource_id = @id", connection);
        command.Parameters.AddWithValue("id", fileId);
        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    /// <summary>La fila de storage.file_resources y cuántas variantes tiene, leída con SQL para no
    /// depender de lo que expone la API.</summary>
    public static async Task<FileRow> ReadFileAsync(string connectionString, Guid fileId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT status, owner_type, mime_type, name, size_bytes, storage_key, public_storage_key, checksum,
                   (SELECT count(*) FROM storage.file_variants WHERE file_resource_id = @id)
            FROM storage.file_resources
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", fileId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return new FileRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt64(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetInt64(8));
    }
}

internal sealed record UploadedFile(Guid FileId, string StagingKey);

internal sealed record FileRow(
    string Status,
    string OwnerType,
    string MimeType,
    string Name,
    long SizeBytes,
    string StorageKey,
    string? PublicStorageKey,
    string? Checksum,
    long VariantCount);

internal sealed record UploadSessionPayload(Guid FileResourceId, string UploadUrl, string StorageKey);

internal sealed record FilePayload(
    Guid Id,
    string OwnerType,
    string Name,
    string MimeType,
    long SizeBytes,
    string Status,
    IReadOnlyList<FileVariantPayload> Variants);

internal sealed record FileVariantPayload(string Name);

internal sealed record ProblemPayload(string? Code);

internal sealed record AuditPayload(
    Guid? TenantId,
    string ActorType,
    string Action,
    string ResourceType,
    string ResourceId,
    string Outcome);

/// <summary>La sonda de otro módulo, a mano: retiene los archivos que la prueba marca. Se suma a las
/// sondas reales del host (GetServices las devuelve todas).</summary>
internal sealed class FixedFileReferenceProbe : IFileReferenceProbe
{
    private readonly ConcurrentDictionary<Guid, bool> _referenced = new();

    public string Source => "test";

    public void Reference(Guid fileId) => _referenced[fileId] = true;

    public Task<bool> HasReferencesAsync(Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult(_referenced.ContainsKey(fileId));
}

/// <summary>La sonda de claves públicas de otro módulo (en producción, Quotations), a mano.</summary>
internal sealed class FixedPublicObjectReferenceProbe : IPublicObjectReferenceProbe
{
    private readonly ConcurrentDictionary<string, bool> _referenced = new(StringComparer.Ordinal);

    public string Source => "test";

    public void Reference(string publicStorageKey) => _referenced[publicStorageKey] = true;

    public Task<bool> HasReferencesAsync(string publicStorageKey, CancellationToken cancellationToken) =>
        Task.FromResult(_referenced.ContainsKey(publicStorageKey));
}

/// <summary>Spec 2026-11-18: el puerto del sniffer y el compresor de Mensajería, que implementa el Bootstrapper. Acá deja pasar todo y
/// no comprime: las pruebas de Storage no prueban a Mensajería, y con él el host resuelve <see cref="IChatbotMediaProcessing"/>.</summary>
internal sealed class PassThroughChatbotMediaProcessing : IChatbotMediaProcessing
{
    public bool Matches(string name, ReadOnlySpan<byte> header) => true;

    public Task<ProcessedChatbotImage?> ShrinkAsync(byte[] content, CancellationToken cancellationToken) =>
        Task.FromResult<ProcessedChatbotImage?>(new ProcessedChatbotImage(content, "image/jpeg", ".jpg"));
}

/// <summary>El host de la API con los dos buckets en memoria.</summary>
internal sealed class StorageApiFactory(string connectionString, bool orphanCleanupDryRun = true)
    : WebApplicationFactory<Program>
{
    // Copia del flag para ConfigureWebHost, mismo criterio que el QepApiFactory de Quotations: así el
    // parámetro no queda capturado en un método y en un inicializador a la vez (CS9124).
    private readonly bool _orphanCleanupDryRun = orphanCleanupDryRun;

    public InMemoryObjectStorage ObjectStorage { get; } = new();

    public InMemoryPublicObjectStorage PublicObjectStorage { get; } = new();

    public FixedFileReferenceProbe FileReferences { get; } = new();

    public FixedPublicObjectReferenceProbe PublicReferences { get; } = new();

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
        // Fijados, nunca heredados de appsettings.json ni de los user-secrets de quien corre las
        // pruebas: mismo criterio que StorageFlowTests.
        builder.UseSetting("Notifications:EmailProvider", "log");
        // Fijado, nunca heredado (spec 2026-09-16): las pruebas de la reconciliación eligen la corrida
        // real con orphanCleanupDryRun: false; todas las demás corren en seco. MinimumAgeHours e
        // IntervalHours quedan fijos en 24, en las dos líneas de abajo.
        builder.UseSetting(
            "Storage:PaymentProofOrphanCleanup:DryRun", _orphanCleanupDryRun ? "true" : "false");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
        builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(ObjectStorage);
            services.RemoveAll<IPublicObjectStorage>();
            services.AddSingleton<IPublicObjectStorage>(PublicObjectStorage);
            services.AddSingleton<IFileReferenceProbe>(FileReferences);
            services.AddSingleton<IPublicObjectReferenceProbe>(PublicReferences);
            services.RemoveAll<IChatbotMediaProcessing>();
            services.AddSingleton<IChatbotMediaProcessing>(new PassThroughChatbotMediaProcessing());

            // El worker de movimiento consulta el outbox cada 3 s: competiría con el lote que la
            // prueba corre a mano (RunMoveAsync) y la volvería no determinista.
            var moveWorkers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(PaymentProofMoveWorker))
                .ToList();
            foreach (var descriptor in moveWorkers)
            {
                services.Remove(descriptor);
            }

            // Igual el de las fotos de producto: la prueba corre el lote a mano (RunImageReleaseAsync).
            var imageReleaseWorkers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(ProductImageReleaseWorker))
                .ToList();
            foreach (var descriptor in imageReleaseWorkers)
            {
                services.Remove(descriptor);
            }

            // Y el de las imágenes de encabezado de plantillas (spec 2026-11-17): TemplateHeaderImageReleaseTests corre el lote a mano.
            var templateImageReleaseWorkers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(TemplateHeaderImageReleaseWorker))
                .ToList();
            foreach (var descriptor in templateImageReleaseWorkers)
            {
                services.Remove(descriptor);
            }

            // Y el de los archivos de un chatbot borrado (spec 2026-11-18): ChatbotMediaReleaseTests corre el lote a mano.
            var chatbotMediaReleaseWorkers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(ChatbotMediaReleaseWorker))
                .ToList();
            foreach (var descriptor in chatbotMediaReleaseWorkers)
            {
                services.Remove(descriptor);
            }

            // Y el de los PDF que Hr soltó (spec 2026-11-26): HrDocumentReleaseTests corre el lote a mano, y cuenta reclamos e intentos.
            var hrDocumentReleaseWorkers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(HrDocumentReleaseWorker))
                .ToList();
            foreach (var descriptor in hrDocumentReleaseWorkers)
            {
                services.Remove(descriptor);
            }

            // Y el barrido diario (spec 2026-11-17, «Closing the residual gaps»): TemplateHeaderImageSweepTests lo corre a mano.
            var unreferencedFileSweepWorkers = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(UnreferencedFileSweepWorker))
                .ToList();
            foreach (var descriptor in unreferencedFileSweepWorkers)
            {
                services.Remove(descriptor);
            }
        });
    }
}

/// <summary>El bucket privado en memoria. Concurrente porque los hosted services del host corren en
/// otros hilos mientras la prueba lee.</summary>
internal sealed class InMemoryObjectStorage : IObjectStorage
{
    private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

    /// <summary>La clave cuyo borrado falla, para ejercer el orden de D9 (Task 7); null si ninguna.</summary>
    public string? FailingDeleteKey { get; set; }

    /// <summary>La excepción del borrado que falla; si es null, una <c>InvalidOperationException</c>.
    /// Permite simular un timeout de R2 (<c>TaskCanceledException</c>) sin que el host se apague.</summary>
    public Exception? DeleteFailure { get; set; }

    public IReadOnlyCollection<string> Keys => _objects.Keys.ToArray();

    public Task<Uri> CreatePresignedUploadUrlAsync(
        string key, string contentType, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"https://r2.test/{key}"));

    public Task<Uri> CreatePresignedDownloadUrlAsync(
        string key, string? downloadFileName, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"https://r2.test/{key}"));

    public Task<Uri> CreatePresignedDownloadUrlAsync(
        string key, TimeSpan expiry, string? downloadFileName, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"https://r2.test/{key}"));

    public string ChecksumOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<StoredObject?>(_objects.TryGetValue(key, out var content)
            ? new StoredObject(content.LongLength, Convert.ToHexStringLower(SHA256.HashData(content)))
            : null);

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        if (string.Equals(key, FailingDeleteKey, StringComparison.Ordinal))
        {
            return Task.FromException(
                DeleteFailure ?? new InvalidOperationException("Simulated failure deleting from the private bucket."));
        }

        _objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task PromoteAsync(
        string sourceKey, string destinationKey, string expectedChecksum, CancellationToken cancellationToken)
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

    public byte[] Read(string key) => _objects[key].ToArray();

    public bool Exists(string key) => _objects.ContainsKey(key);

    public void Remove(string key) => _objects.TryRemove(key, out _);
}

/// <summary>El bucket público en memoria, con fecha de modificación por objeto y paginación forzada
/// de a <see cref="PageSize"/>. El token de continuación es la última clave de la página, como el de
/// S3: borrar lo ya listado no corre las páginas siguientes.</summary>
internal sealed class InMemoryPublicObjectStorage : IPublicObjectStorage
{
    public Task UploadAsync(string publicKey, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) => Task.CompletedTask;

    public const string BaseUrl = "https://assets.qep.test";

    private readonly ConcurrentDictionary<string, DateTimeOffset> _objects = new(StringComparer.Ordinal);

    public int PageSize { get; set; } = 2;

    public List<string> ListedPrefixes { get; } = [];

    public List<string> DeletedKeys { get; } = [];

    /// <summary>La clave cuyo borrado falla, para ejercer un error transitorio de R2 a mitad de la
    /// reconciliación (D12); null si ninguna.</summary>
    public string? FailingDeleteKey { get; set; }

    /// <summary>La clave cuya verificación de existencia falla, para ejercer un error transitorio de R2
    /// en el movimiento (revisión final, I1); null si ninguna.</summary>
    public string? FailingExistsKey { get; set; }

    public IReadOnlyCollection<string> Keys => _objects.Keys.ToArray();

    public bool IsConfigured => true;

    public void Put(string key, DateTimeOffset lastModified) => _objects[key] = lastModified;

    public bool Exists(string key) => _objects.ContainsKey(key);

    public void Remove(string key) => _objects.TryRemove(key, out _);

    public Task CopyFromPrivateAsync(string privateKey, string publicKey, CancellationToken cancellationToken)
    {
        _objects[publicKey] = DateTimeOffset.UtcNow;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string publicKey, CancellationToken cancellationToken)
    {
        if (string.Equals(publicKey, FailingDeleteKey, StringComparison.Ordinal))
        {
            return Task.FromException(
                new InvalidOperationException("Simulated failure deleting from the public bucket."));
        }

        _objects.TryRemove(publicKey, out _);
        DeletedKeys.Add(publicKey);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string publicKey, CancellationToken cancellationToken) =>
        string.Equals(publicKey, FailingExistsKey, StringComparison.Ordinal)
            ? Task.FromException<bool>(
                new InvalidOperationException("Simulated failure checking the public bucket."))
            : Task.FromResult(_objects.ContainsKey(publicKey));

    public string GetUrl(string publicKey) => $"{BaseUrl}/{publicKey}";

    public Task<PublicObjectPage> ListAsync(
        string prefix, string? continuationToken, CancellationToken cancellationToken)
    {
        ListedPrefixes.Add(prefix);
        var remaining = _objects
            .Where(entry => entry.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Where(entry => continuationToken is null
                || string.CompareOrdinal(entry.Key, continuationToken) > 0)
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToArray();
        var page = remaining
            .Take(PageSize)
            .Select(entry => new PublicStoredObject(entry.Key, entry.Value))
            .ToArray();
        var next = remaining.Length > PageSize ? page[^1].Key : null;
        return Task.FromResult(new PublicObjectPage(page, next));
    }
}
