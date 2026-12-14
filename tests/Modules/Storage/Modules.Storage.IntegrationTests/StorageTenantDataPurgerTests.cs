using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Npgsql;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias), criterio 5: eliminar una empresa se lleva sus Soportes de la incapacidad, de R2 y de la
/// base. El purgador de Storage ya borra los archivos de cualquier dueño; esta prueba lo amarra para el soporte, que es dato de salud.
/// </summary>
public sealed class StorageTenantDataPurgerTests
{
    private static readonly Guid OtherTenantId = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
    private static readonly Guid EmployeeId = Guid.Parse("01900000-0000-7000-8000-0000000000e1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeDeletesTheLeaveAttachmentsOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        var doomed = await LeaveAttachmentAsync(factory, database.GetConnectionString(), TenantId);
        var kept = await LeaveAttachmentAsync(factory, database.GetConnectionString(), OtherTenantId);
        var doomedKey = (await ReadFileAsync(database.GetConnectionString(), doomed)).StorageKey;
        var keptKey = (await ReadFileAsync(database.GetConnectionString(), kept)).StorageKey;

        var first = await PurgeAsync(factory, TenantId);
        var second = await PurgeAsync(factory, TenantId);

        Assert.Equal(1, first);
        Assert.Equal(0, second);
        Assert.Equal(0L, await RowsOfAsync(database.GetConnectionString(), TenantId));
        Assert.False(factory.ObjectStorage.Exists(doomedKey));
        Assert.Equal(1L, await RowsOfAsync(database.GetConnectionString(), OtherTenantId));
        Assert.Equal("Available", (await ReadFileAsync(database.GetConnectionString(), kept)).Status);
        Assert.True(factory.ObjectStorage.Exists(keptKey));
    }

    private static async Task<int> PurgeAsync(StorageApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(item => item.Source == "storage");
        return await purger.PurgeAsync(tenantId, Ct);
    }

    private static async Task<long> RowsOfAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM storage.file_resources WHERE tenant_id = @tenant", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<Guid> LeaveAttachmentAsync(StorageApiFactory factory, string connectionString, Guid tenantId)
    {
        var content = Pdf();
        await using var scope = factory.Services.CreateAsyncScope();
        var uploads = scope.ServiceProvider.GetRequiredService<IStorageSystemUploads>();
        var session = await uploads.OpenAsync(
            tenantId, FileOwnerType.LeaveAttachment, EmployeeId, "incapacidad-eps.pdf", "application/pdf", content.Length, 10 * 1024 * 1024, Ct);
        factory.ObjectStorage.Upload((await ReadFileAsync(connectionString, session.FileId)).StorageKey, content);
        Assert.Equal(
            SystemUploadOutcome.Available,
            (await uploads.CompleteAsync(tenantId, session.FileId, FileOwnerType.LeaveAttachment, EmployeeId, Ct)).Outcome);
        return session.FileId;
    }
}
