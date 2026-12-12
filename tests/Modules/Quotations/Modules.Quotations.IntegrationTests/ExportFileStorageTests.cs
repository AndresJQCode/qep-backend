using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El adaptador real del puerto <c>IExportFileStorage</c> deja el Excel bajo <c>exports/</c> —el prefijo de la regla de lifecycle que
/// ya existe en el bucket— y lo registra como <c>FileResource</c> <c>Available</c> del dueño que le toca al tipo de job. No firma ninguna
/// URL: la descarga va por <c>POST /files/{id}/download-url</c> con el permiso del endpoint que pidió el export.
/// </summary>
public sealed class ExportFileStorageTests
{
    [Theory]
    [InlineData(ExportJobKind.Quotations, "QuotationExport", "quotations")]
    [InlineData(ExportJobKind.Orders, "OrderExport", "orders")]
    public async Task TheExportIsStoredAsAnAvailableFileOfItsKind(ExportJobKind kind, string ownerType, string folder)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var fileId = Guid.CreateVersion7();
        byte[] content = [0x50, 0x4B, 0x03, 0x04];
        var path = Path.Combine(Path.GetTempPath(), $"qep-storage-test-{Guid.NewGuid():N}.xlsx");
        await File.WriteAllBytesAsync(path, content, TestContext.Current.CancellationToken);

        try
        {
            ExportFileUpload upload;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                upload = await scope.ServiceProvider.GetRequiredService<IExportFileStorage>().UploadAsync(
                    tenantId, fileId, kind, "cotizaciones-2026-09-12-1530.xlsx", path, TestContext.Current.CancellationToken);
            }

            // Bajo `exports/`: fuera de ese prefijo la regla `expire-exports` no lo ve y el objeto queda para siempre
            // (README § Reportes exportados).
            var key = $"exports/tenants/{tenantId:N}/{folder}/{fileId:N}.xlsx";
            Assert.Equal(content, await factory.ObjectStorage.DownloadAsync(key, TestContext.Current.CancellationToken));
            Assert.Equal(
                1L,
                await CountAsync(
                    database,
                    "SELECT count(*) FROM storage.file_resources WHERE id = @id AND owner_type = @owner AND status = 'Available'",
                    ("id", fileId), ("owner", ownerType)));
            Assert.InRange(
                upload.ExpiresAt,
                DateTimeOffset.UtcNow.AddHours(23),
                DateTimeOffset.UtcNow.AddHours(25));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<long> CountAsync(
        TestDatabase database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
