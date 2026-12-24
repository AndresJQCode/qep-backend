using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Infrastructure.ObjectStorage;
using Npgsql;
using Qep.Testing;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// El barrido de staging (spec 2026-09-16, D11 y sección 3): sigue purgando las subidas abandonadas,
/// y ahora también el comprobante Available, sin mover y viejo que ningún módulo referencia. Respeta
/// el adjunto que espera su movimiento, el reciente, el movido y los archivos User.
/// </summary>
public sealed class PaymentProofStagingCleanupTests
{
    private static readonly TimeSpan OlderThanTheRetention = TimeSpan.FromHours(25);

    // Lo de siempre, que el procesador nuevo no puede romper.
    [Fact]
    public async Task AnAbandonedUploadIsStillPurged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var abandoned = await UploadAsync(client, factory, "User", "contrato.pdf", "application/pdf", Pdf());
        await BackdateAsync(database.GetConnectionString(), abandoned.FileId, OlderThanTheRetention);

        await RunStagingCleanupAsync(factory);

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), abandoned.FileId)).Status);
        Assert.False(factory.ObjectStorage.Exists(abandoned.StagingKey));
    }

    [Fact]
    public async Task AnUnattachedProofOlderThanTheRetentionIsPurged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        await BackdateAsync(database.GetConnectionString(), proof.FileId, OlderThanTheRetention);

        await RunStagingCleanupAsync(factory);

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.False(factory.ObjectStorage.Exists(proof.StagingKey));
        var audit = Assert.Single(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
        Assert.Equal(proof.FileId.ToString(), audit.ResourceId);
        Assert.Equal("file", audit.ResourceType);
        Assert.Equal("payment_proof_not_attached", audit.Outcome);
        Assert.Equal("System", audit.ActorType);
        Assert.Equal(TenantId, audit.TenantId);
    }

    // Adjunto, con el evento de D9 todavía sin procesar: la sonda lo retiene.
    [Fact]
    public async Task AnAttachedProofWaitingToBeMovedIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        await BackdateAsync(database.GetConnectionString(), proof.FileId, OlderThanTheRetention);
        factory.FileReferences.Reference(proof.FileId);

        await RunStagingCleanupAsync(factory);

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.DoesNotContain(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    [Fact]
    public async Task ARecentUnattachedProofIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());

        await RunStagingCleanupAsync(factory);

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));
    }

    [Fact]
    public async Task AMovedProofIsNotPurged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var publicKey = NewPublicKey(".pdf");
        await AddAttachedEventAsync(factory, (proof.FileId, publicKey));
        Assert.Equal(1, await RunMoveAsync(factory));
        await BackdateAsync(database.GetConnectionString(), proof.FileId, OlderThanTheRetention);

        await RunStagingCleanupAsync(factory);

        var row = await ReadFileAsync(database.GetConnectionString(), proof.FileId);
        Assert.Equal("Available", row.Status);
        Assert.Equal(publicKey, row.PublicStorageKey);
    }

    // D13: un archivo User disponible no es asunto del barrido.
    [Fact]
    public async Task AUserFileIsNotSwept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var file = await CreateAvailableAsync(client, factory, "User", "comprobante.pdf", "application/pdf", Pdf());
        await BackdateAsync(database.GetConnectionString(), file.FileId, OlderThanTheRetention);

        await RunStagingCleanupAsync(factory);

        var row = await ReadFileAsync(database.GetConnectionString(), file.FileId);
        Assert.Equal("Available", row.Status);
        Assert.True(factory.ObjectStorage.Exists(row.StorageKey));
    }

    // Guardar por archivo: si el borrado de uno falla, los purgados antes ya quedaron guardados, los
    // que siguen se purgan igual y el que falla sigue Available con su objeto. Sin esto, un fallo a
    // mitad de lote dejaba comprobantes Available sin objeto en staging/.
    [Fact]
    public async Task AFailingProofDoesNotStopTheOthersNorLeaveThemWithoutTheirObject()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var first = await CreateAvailableAsync(client, factory, "PaymentProof", "primero.pdf", "application/pdf", Pdf());
        var failing = await CreateAvailableAsync(client, factory, "PaymentProof", "falla.pdf", "application/pdf", Pdf());
        var last = await CreateAvailableAsync(client, factory, "PaymentProof", "ultimo.pdf", "application/pdf", Pdf());
        // El orden del barrido es por CreatedAt: el que falla queda en el medio.
        await BackdateAsync(database.GetConnectionString(), first.FileId, TimeSpan.FromHours(27));
        await BackdateAsync(database.GetConnectionString(), failing.FileId, TimeSpan.FromHours(26));
        await BackdateAsync(database.GetConnectionString(), last.FileId, TimeSpan.FromHours(25));
        factory.ObjectStorage.FailingDeleteKey = failing.StagingKey;

        await RunStagingCleanupAsync(factory);

        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), first.FileId)).Status);
        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), last.FileId)).Status);
        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), failing.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(failing.StagingKey));
        var purged = (await AuditEventsAsync(factory))
            .Where(entry => entry.Action == "storage.file.purged")
            .Select(entry => entry.ResourceId)
            .Order()
            .ToArray();
        Assert.Equal(new[] { first.FileId.ToString(), last.FileId.ToString() }.Order().ToArray(), purged);
    }

    // Tarjeta 623: las tres pasadas saltan la empresa en eliminación; el purgador de Storage se lleva después todas sus filas.
    [Fact]
    public async Task NothingOfATenantBeingDeletedIsPurgedAndTheOthersAre()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new StorageApiFactory(connectionString);
        using var client = CreateClient(factory);
        var deleted = Guid.CreateVersion7();
        var theirs = await SeedSweepableAsync(client, factory, connectionString);
        foreach (var file in theirs)
        {
            await MoveToTenantAsync(connectionString, file.FileId, deleted);
        }

        var ours = await SeedSweepableAsync(client, factory, connectionString);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, deleted, completed: true);

        await RunStagingCleanupAsync(factory);

        foreach (var (file, status) in theirs.Zip(["PendingUpload", "Available", "Available"]))
        {
            Assert.Equal(status, (await ReadFileAsync(connectionString, file.FileId)).Status);
            Assert.True(factory.ObjectStorage.Exists(file.StagingKey));
        }

        foreach (var file in ours)
        {
            Assert.Equal("Purged", (await ReadFileAsync(connectionString, file.FileId)).Status);
        }

        Assert.DoesNotContain(
            await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged" && entry.TenantId == deleted);
    }

    // La pasada de subidas abandonadas toma las 100 más viejas y no avanza: la empresa en eliminación se excluye antes del LIMIT.
    [Fact]
    public async Task ManyAbandonedUploadsOfATenantBeingDeletedDoNotHoldBackTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new StorageApiFactory(connectionString);
        using var client = CreateClient(factory);
        var deleted = Guid.CreateVersion7();
        var template = await UploadAsync(client, factory, "User", "contrato.pdf", "application/pdf", Pdf());
        await MoveToTenantAsync(connectionString, template.FileId, deleted);
        await CopyFileAsync(connectionString, template.FileId, copies: StagingCleanupProcessor.BatchSize - 1);
        var other = await UploadAsync(client, factory, "User", "otro.pdf", "application/pdf", Pdf());
        await BackdateAsync(connectionString, other.FileId, OlderThanTheRetention);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, deleted, completed: true);

        await RunStagingCleanupAsync(factory);

        Assert.Equal("Purged", (await ReadFileAsync(connectionString, other.FileId)).Status);
        Assert.Equal("PendingUpload", (await ReadFileAsync(connectionString, template.FileId)).Status);
    }

    // Una subida abandonada, un comprobante sin vincular y un adjunto de Soporte sin reclamar, los tres pasada la retención.
    private static async Task<UploadedFile[]> SeedSweepableAsync(HttpClient client, StorageApiFactory factory, string connectionString)
    {
        var abandoned = await UploadAsync(client, factory, "User", "contrato.pdf", "application/pdf", Pdf());
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var attachment = await CreateAvailableAsync(client, factory, "User", "acta.pdf", "application/pdf", Pdf());
        await ExecuteSqlAsync(connectionString, "UPDATE storage.file_resources SET owner_type = 'SupportTicket' WHERE id = @id", attachment.FileId);
        // El adjunto ya está promovido: su objeto vive en la clave de la fila.
        var stored = (await ReadFileAsync(connectionString, attachment.FileId)).StorageKey;
        UploadedFile[] files = [abandoned, proof, attachment with { StagingKey = stored }];
        foreach (var file in files)
        {
            await BackdateAsync(connectionString, file.FileId, OlderThanTheRetention);
        }

        return files;
    }

    private static Task MoveToTenantAsync(string connectionString, Guid fileId, Guid tenantId) =>
        ExecuteSqlAsync(connectionString, "UPDATE storage.file_resources SET tenant_id = @tenant WHERE id = @id", fileId, tenantId);

    // Copias de una fila, más viejas que cualquier otra, para llenar un lote sin subirlas una por una.
    private static async Task CopyFileAsync(string connectionString, Guid fileId, int copies)
    {
        await ExecuteSqlAsync(
            connectionString,
            $"""
            INSERT INTO storage.file_resources
            SELECT (json_populate_record(f, json_build_object(
                'id', gen_random_uuid(), 'storage_key', f.storage_key || '-' || n, 'created_at', now() - interval '30 hours'))).*
            FROM storage.file_resources f, generate_series(1, {copies}) n
            WHERE f.id = @id
            """,
            fileId);
        await ExecuteSqlAsync(
            connectionString, "UPDATE storage.file_resources SET created_at = now() - interval '30 hours' WHERE id = @id", fileId);
    }

    private static async Task ExecuteSqlAsync(string connectionString, string sql, Guid fileId, Guid? tenantId = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", fileId);
        if (tenantId is { } tenant)
        {
            command.Parameters.AddWithValue("tenant", tenant);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    // Sin ninguna sonda registrada no se puede saber si un comprobante está adjunto: no se purga
    // ninguno. Las subidas abandonadas no dependen de las sondas y se siguen purgando.
    [Fact]
    public async Task WithoutProbesNoProofIsPurgedButAbandonedUploadsAre()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var proof = await CreateAvailableAsync(client, factory, "PaymentProof", "comprobante.pdf", "application/pdf", Pdf());
        var abandoned = await UploadAsync(client, factory, "User", "contrato.pdf", "application/pdf", Pdf());
        await BackdateAsync(database.GetConnectionString(), proof.FileId, OlderThanTheRetention);
        await BackdateAsync(database.GetConnectionString(), abandoned.FileId, OlderThanTheRetention);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = ActivatorUtilities.CreateInstance<StagingCleanupProcessor>(
                scope.ServiceProvider, new List<IFileReferenceProbe>());
            await processor.CleanupAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), proof.FileId)).Status);
        Assert.True(factory.ObjectStorage.Exists(proof.StagingKey));
        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), abandoned.FileId)).Status);
    }
}
