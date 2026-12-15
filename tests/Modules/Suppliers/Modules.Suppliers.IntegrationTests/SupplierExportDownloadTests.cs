using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Suppliers.Application;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Suppliers.IntegrationTests.SuppliersApiHarness;

namespace Modules.Suppliers.IntegrationTests;

/// <summary>
/// Spec 2026-12-12: el Excel de proveedores exportado se registra como <c>FileResource</c> de dueño <c>SupplierExport</c> y se descarga
/// por <c>POST /files/{id}/download-url</c> con el permiso de lectura de proveedores; ningún evento lleva una URL prefirmada. Corre el
/// adaptador real (<c>SupplierExportStorage</c>) y el endpoint real de Storage; lo único sustituido es el bucket.
/// </summary>
public sealed class SupplierExportDownloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ExportAccepted(Guid FileId, string FileName, int SupplierCount, DateTimeOffset ExpiresAt);

    private static async Task<(PostgreSqlContainer Database, QepApiFactory Factory, InMemoryObjectStorage Bucket, ExportAccepted Export, HttpRequestMessage Request, HttpResponseMessage Response)>
        ExportedAsync()
    {
        var database = await StartDatabaseAsync();
        var bucket = new InMemoryObjectStorage();
        var factory = new QepApiFactory(
            database.GetConnectionString(),
            services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(bucket);
            });
        await SeedTenantAsync(factory);
        using var manager = CreateManager(factory);
        await CreateSupplierAsync(manager, new() { ["name"] = "Alfa", ["identificationNumber"] = "1" });

        var request = new HttpRequestMessage(HttpMethod.Post, $"{SuppliersUrl()}/export");
        var response = await manager.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var export = (await response.Content.ReadFromJsonAsync<ExportAccepted>(Ct))!;
        return (database, factory, bucket, export, request, response);
    }

    private static async Task<string> BodyOf(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyOf(response));
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<long> CountAsync(PostgreSqlContainer database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task TheExportAnswersWithTheFileIdOfAnAvailableFile()
    {
        var (database, factory, bucket, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;

        Assert.NotEqual(Guid.Empty, export.FileId);
        Assert.Equal(
            1L,
            await CountAsync(
                database,
                "SELECT count(*) FROM storage.file_resources WHERE id = @id AND owner_type = 'SupplierExport' AND status = 'Available'",
                ("id", export.FileId)));
        Assert.True(bucket.Has($"exports/tenants/{Guid.Parse(TenantId):N}/suppliers/{export.FileId:N}.xlsx"));
    }

    [Fact]
    public async Task TheExportIsDownloadableThroughStorageWithTheSupplierReadPermission()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateClient(factory, SubjectId, TenantId, "storage.file.read", SuppliersPermissions.Read);

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/v1/tenants/{TenantId}/files/{export.FileId}/download-url");
        var response = await reader.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyOf(response));
        Assert.Contains($"{export.FileId:N}.xlsx", await BodyOf(response), StringComparison.Ordinal);
        await ApiEvidence.WriteAsync("Exportacion_proveedores_descarga_por_storage_200.json", request, null, response);
    }

    // storage.file.read es núcleo y lo tiene cualquier miembro del tenant; el export trae el directorio completo, así que descargarlo o
    // listarlo exige además suppliers.supplier.read.
    [Fact]
    public async Task ASameTenantCallerWithoutSupplierReadCannotDownloadTheExport()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var withoutPermission = CreateClient(factory, SubjectId, TenantId, "storage.file.read");

        var denied = await withoutPermission.PostAsync(
            $"/api/v1/tenants/{TenantId}/files/{export.FileId}/download-url", content: null, Ct);
        var listed = await withoutPermission.GetAsync($"/api/v1/tenants/{TenantId}/files?pageSize=100", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(denied));
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.DoesNotContain(export.FileId.ToString(), await BodyOf(listed), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnExpiredSupplierExportIsAGracefulError()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateClient(factory, SubjectId, TenantId, "storage.file.read", SuppliersPermissions.Read);
        await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var update = new NpgsqlCommand(
                "UPDATE storage.file_resources SET created_at = now() - interval '3 days' WHERE id = @id", connection);
            update.Parameters.AddWithValue("id", export.FileId);
            await update.ExecuteNonQueryAsync(Ct);
        }

        var response = await reader.PostAsync(
            $"/api/v1/tenants/{TenantId}/files/{export.FileId}/download-url", content: null, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("storage.file.expired", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnotherTenantCannotResolveTheSupplierExport()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, "storage.file.read", SuppliersPermissions.Read);

        var response = await outsider.PostAsync(
            $"/api/v1/tenants/{OtherTenantId}/files/{export.FileId}/download-url", content: null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheExportReadyEventCarriesTheFileIdAndNoPresignedLink()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'suppliers.export-ready.v1'", connection);
        var payload = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Ct))!).RootElement;

        Assert.Equal(export.FileId, payload.GetProperty("fileId").GetGuid());
        Assert.False(payload.TryGetProperty("downloadUrl", out var downloadUrl));
    }

    // Storage no referencia a Suppliers: su tabla lleva el permiso como literal, y este es el único lugar que ve los dos lados.
    [Fact]
    public void StorageRequiresTheSupplierReadPermissionByItsLiteral() =>
        Assert.Equal(SuppliersPermissions.Read, FileOwnerModules.RequiredPermissionOf(FileOwnerType.SupplierExport));
}
