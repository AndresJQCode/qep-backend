using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.HrDocuments;
using Npgsql;
using Qep.Testing;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// Spec 2026-11-28 («Diseño propuesto», 3): el barrido de los PDF de RRHH que ya quedaron huérfanos, contra Postgres de verdad. Purga
/// el <c>Available</c> de más de 24 h que ninguna tabla de Hr nombra, y deja el de hace una hora (puede ser una subida que todavía no se
/// guardó en su registro) y el que Hr todavía usa. Hr se reemplaza por un doble de <see cref="IHrDocumentReferences"/>: el adaptador
/// real lo prueba <c>HrDocumentReferencesTests</c> en Hr.
/// </summary>
public sealed class HrDocumentOrphanSweepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnOldOrphanIsPurgedAndARecentOneIsKept()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new StorageApiFactory(connectionString);
        var oldOrphan = await AvailableHrDocumentAsync(factory, connectionString);
        var recentOrphan = await AvailableHrDocumentAsync(factory, connectionString);
        var oldKey = (await ReadFileAsync(connectionString, oldOrphan)).StorageKey;
        var recentKey = (await ReadFileAsync(connectionString, recentOrphan)).StorageKey;
        await AgeAsync(connectionString, oldOrphan, "2 days");
        await AgeAsync(connectionString, recentOrphan, "1 hour");

        var purged = await SweepAsync(factory, new FixedReferences([]));

        Assert.Equal(1, purged);
        Assert.Equal("Purged", (await ReadFileAsync(connectionString, oldOrphan)).Status);
        Assert.False(factory.ObjectStorage.Exists(oldKey));
        Assert.Equal("Available", (await ReadFileAsync(connectionString, recentOrphan)).Status);
        Assert.True(factory.ObjectStorage.Exists(recentKey));
        var audit = Assert.Single(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
        Assert.Equal(oldOrphan.ToString(), audit.ResourceId);
    }

    [Fact]
    public async Task AnOldFileThatHrStillNamesIsKept()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new StorageApiFactory(connectionString);
        var used = await AvailableHrDocumentAsync(factory, connectionString);
        var key = (await ReadFileAsync(connectionString, used)).StorageKey;
        await AgeAsync(connectionString, used, "2 days");
        var references = new FixedReferences([used]);

        var purged = await SweepAsync(factory, references);

        Assert.Equal(0, purged);
        // Que le hayan preguntado por él prueba que la consulta lo encontró: sin eso, 0 pasaría también con una consulta vacía.
        Assert.Contains(references.Asked, ids => ids.Contains(used));
        Assert.Equal("Available", (await ReadFileAsync(connectionString, used)).Status);
        Assert.True(factory.ObjectStorage.Exists(key));
        Assert.DoesNotContain(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    [Fact]
    public async Task ASecondRunFindsNothingMore()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new StorageApiFactory(connectionString);
        var orphan = await AvailableHrDocumentAsync(factory, connectionString);
        await AgeAsync(connectionString, orphan, "2 days");
        var references = new FixedReferences([]);

        Assert.Equal(1, await SweepAsync(factory, references));
        Assert.Equal(0, await SweepAsync(factory, references));

        Assert.Single(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    // Tarjeta 623: este barrido no pasa por UnreferencedFileReleaser y lleva su propia guarda, con el puerto real de Tenancy.
    [Fact]
    public async Task AnOrphanOfATenantBeingDeletedIsKept()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new StorageApiFactory(connectionString);
        var orphan = await AvailableHrDocumentAsync(factory, connectionString);
        var key = (await ReadFileAsync(connectionString, orphan)).StorageKey;
        await AgeAsync(connectionString, orphan, "2 days");
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, TenantId, completed: true);

        Assert.Equal(0, await SweepAsync(factory, new FixedReferences([])));

        Assert.Equal("Available", (await ReadFileAsync(connectionString, orphan)).Status);
        Assert.True(factory.ObjectStorage.Exists(key));
        Assert.DoesNotContain(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
    }

    private static async Task<int> SweepAsync(StorageApiFactory factory, FixedReferences references)
    {
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IHrDocumentReferences>();
            services.AddSingleton<IHrDocumentReferences>(references);
        }));
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HrDocumentOrphanSweep>().SweepAsync(DateTimeOffset.UtcNow, Ct);
    }

    /// <summary>Un PDF de RRHH <c>Available</c>, como lo deja completar la subida de Hr: por el camino de sistema con el tenant como dueño.</summary>
    private static async Task<Guid> AvailableHrDocumentAsync(StorageApiFactory factory, string connectionString)
    {
        var content = Pdf();
        await using var scope = factory.Services.CreateAsyncScope();
        var uploads = scope.ServiceProvider.GetRequiredService<IStorageSystemUploads>();
        var session = await uploads.OpenAsync(
            TenantId, FileOwnerType.HrDocument, TenantId, "contrato.pdf", "application/pdf", content.Length, 10 * 1024 * 1024, Ct);
        factory.ObjectStorage.Upload((await ReadFileAsync(connectionString, session.FileId)).StorageKey, content);
        Assert.Equal(
            SystemUploadOutcome.Available,
            (await uploads.CompleteAsync(TenantId, session.FileId, FileOwnerType.HrDocument, TenantId, Ct)).Outcome);
        return session.FileId;
    }

    private static async Task AgeAsync(string connectionString, Guid fileId, string age)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"UPDATE storage.file_resources SET created_at = now() - interval '{age}' WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", fileId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    /// <summary>Hr de mentira: responde con los ids que la prueba dice en uso y anota por cuáles le preguntaron.</summary>
    private sealed class FixedReferences(IReadOnlyCollection<Guid> referenced) : IHrDocumentReferences
    {
        public List<IReadOnlyCollection<Guid>> Asked { get; } = [];

        public Task<IReadOnlySet<Guid>> FindReferencedAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(fileIds.ToList());
            }

            return Task.FromResult<IReadOnlySet<Guid>>(fileIds.Where(referenced.Contains).ToHashSet());
        }
    }
}
