using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.UnreferencedFiles;
using Npgsql;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): el barrido diario del Soporte de la incapacidad contra Postgres de verdad. Purga (R2 y
/// <c>Purged</c>) el que ninguna Solicitud nombra desde hace más de 24 h. Payroll se reemplaza por un doble: el adaptador real lo prueba
/// <c>PayrollLeaveAttachmentReferencesTests</c>.
/// </summary>
public sealed class LeaveAttachmentSweepTests
{
    private static readonly Guid EmployeeId = Guid.Parse("01900000-0000-7000-8000-0000000000e1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AStaleUnnamedLeaveAttachmentIsPurgedAndARecentOrNamedOneIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var unnamed = await LeaveAttachmentAsync(factory, database.GetConnectionString());
        var named = await LeaveAttachmentAsync(factory, database.GetConnectionString());
        var recent = await LeaveAttachmentAsync(factory, database.GetConnectionString());
        foreach (var stale in new[] { unnamed, named })
        {
            await ExecuteAsync(
                database.GetConnectionString(),
                "UPDATE storage.file_resources SET created_at = now() - interval '2 days' WHERE id = @id",
                stale);
        }

        var unnamedKey = (await ReadFileAsync(database.GetConnectionString(), unnamed)).StorageKey;
        Assert.True(factory.ObjectStorage.Exists(unnamedKey));

        var purged = await SweepAsync(factory, new FixedReferences([named]));

        Assert.Equal(1, purged);
        Assert.Equal("Purged", (await ReadFileAsync(database.GetConnectionString(), unnamed)).Status);
        Assert.False(factory.ObjectStorage.Exists(unnamedKey));
        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), named)).Status);
        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), recent)).Status);
        var audit = Assert.Single(await AuditEventsAsync(factory), entry => entry.Action == "storage.file.purged");
        Assert.Equal(
            (unnamed.ToString(), "file", "leave_attachment_unreferenced", "System", (Guid?)TenantId),
            (audit.ResourceId, audit.ResourceType, audit.Outcome, audit.ActorType, audit.TenantId));
    }

    private static async Task<int> SweepAsync(StorageApiFactory factory, FixedReferences references)
    {
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ILeaveAttachmentReferences>();
            services.AddSingleton<ILeaveAttachmentReferences>(references);
        }));
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LeaveAttachmentSweep>().SweepAsync(DateTimeOffset.UtcNow, Ct);
    }

    private static async Task ExecuteAsync(string connectionString, string sql, Guid fileId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", fileId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    /// <summary>Un soporte subido y completado por el camino de Payroll (dueño el empleado).</summary>
    private static async Task<Guid> LeaveAttachmentAsync(StorageApiFactory factory, string connectionString)
    {
        var content = Pdf();
        await using var scope = factory.Services.CreateAsyncScope();
        var uploads = scope.ServiceProvider.GetRequiredService<IStorageSystemUploads>();
        var session = await uploads.OpenAsync(
            TenantId, FileOwnerType.LeaveAttachment, EmployeeId, "incapacidad-eps.pdf", "application/pdf", content.Length, 10 * 1024 * 1024, Ct);
        factory.ObjectStorage.Upload((await ReadFileAsync(connectionString, session.FileId)).StorageKey, content);
        Assert.Equal(
            SystemUploadOutcome.Available,
            (await uploads.CompleteAsync(TenantId, session.FileId, FileOwnerType.LeaveAttachment, EmployeeId, Ct)).Outcome);
        return session.FileId;
    }

    /// <summary>Payroll de mentira: responde con los ids nombrados.</summary>
    private sealed class FixedReferences(IReadOnlyCollection<Guid> referenced) : ILeaveAttachmentReferences
    {
        public Task<IReadOnlySet<Guid>> FindReferencedAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(fileIds.Where(referenced.Contains).ToHashSet());
    }
}
