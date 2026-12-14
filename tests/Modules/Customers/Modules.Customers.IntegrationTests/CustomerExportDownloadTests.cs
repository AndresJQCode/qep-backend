using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Customers.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Npgsql;
using Qep.Testing;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Spec 2026-12-12: el Excel de clientes exportado se registra como <c>FileResource</c> de dueño <c>CustomerExport</c> y se descarga por
/// <c>POST /files/{id}/download-url</c> con el permiso de lectura de clientes; ningún evento lleva una URL prefirmada. Corre el adaptador
/// real (<c>CustomerExportStorage</c>) y el endpoint real de Storage; lo único sustituido es el bucket.
/// </summary>
public sealed class CustomerExportDownloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ExportAccepted(Guid FileId, string FileName, int CustomerCount, DateTimeOffset ExpiresAt);

    private static async Task<(TestDatabase Database, QepApiFactory Factory, InMemoryObjectStorage Bucket, ExportAccepted Export, HttpRequestMessage Request, HttpResponseMessage Response)>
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
        using var manager = CreateManager(factory);
        await SeedTenantAsync(factory);
        var city = await EnsureCityAsync(manager);
        var classification = await CreateClassificationAsync(manager);
        await CreateCustomerAsync(manager, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.123.456-1");

        var request = new HttpRequestMessage(HttpMethod.Post, $"{CustomersUrl()}/export");
        var response = await manager.SendAsync(request, Ct);
        Assert.True(
            response.StatusCode == HttpStatusCode.Accepted,
            await response.Content.ReadAsStringAsync(Ct));
        var export = (await response.Content.ReadFromJsonAsync<ExportAccepted>(Ct))!;
        return (database, factory, bucket, export, request, response);
    }

    private static Task<HttpResponseMessage> DownloadUrlAsync(HttpClient client, Guid fileId) =>
        client.PostAsync($"/api/v1/tenants/{TenantId}/files/{fileId}/download-url", content: null, Ct);

    private static async Task<string> BodyOf(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyOf(response));
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<long> CountAsync(TestDatabase database, string sql, params (string Name, object Value)[] parameters)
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
        var (database, factory, bucket, export, request, response) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;

        Assert.NotEqual(Guid.Empty, export.FileId);
        Assert.Equal(
            1L,
            await CountAsync(
                database,
                "SELECT count(*) FROM storage.file_resources WHERE id = @id AND owner_type = 'CustomerExport' AND status = 'Available'",
                ("id", export.FileId)));
        Assert.True(bucket.Has($"exports/tenants/{Guid.Parse(TenantId):N}/customers/{export.FileId:N}.xlsx"));
        await ApiEvidence.WriteAsync("Exportacion_clientes_202_con_fileId.json", request, null, response);
    }

    [Fact]
    public async Task TheExportIsDownloadableThroughStorageWithTheCustomersReadPermission()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateClient(factory, SubjectId, TenantId, "storage.file.read", CustomersPermissions.CustomerRead);

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/v1/tenants/{TenantId}/files/{export.FileId}/download-url");
        var response = await reader.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyOf(response));
        Assert.Contains($"{export.FileId:N}.xlsx", await BodyOf(response), StringComparison.Ordinal);
        await ApiEvidence.WriteAsync("Exportacion_clientes_descarga_por_storage_200.json", request, null, response);
    }

    // storage.file.read es núcleo y lo tiene cualquier miembro del tenant; el export trae el padrón completo, así que descargarlo o
    // listarlo exige además customers.customer.read.
    [Fact]
    public async Task ASameTenantCallerWithoutCustomersReadCannotDownloadTheExport()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var withoutPermission = CreateClient(factory, SubjectId, TenantId, "storage.file.read");

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/v1/tenants/{TenantId}/files/{export.FileId}/download-url");
        var denied = await withoutPermission.SendAsync(request, Ct);
        var listed = await withoutPermission.GetAsync($"/api/v1/tenants/{TenantId}/files?pageSize=100", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(denied));
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.DoesNotContain(export.FileId.ToString(), await BodyOf(listed), StringComparison.OrdinalIgnoreCase);
        await ApiEvidence.WriteAsync("Exportacion_clientes_sin_permiso_403.json", request, null, denied);
    }

    [Fact]
    public async Task AnExpiredCustomerExportIsAGracefulError()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateClient(factory, SubjectId, TenantId, "storage.file.read", CustomersPermissions.CustomerRead);
        await using (var connection = new NpgsqlConnection(database.GetConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var update = new NpgsqlCommand(
                "UPDATE storage.file_resources SET created_at = now() - interval '3 days' WHERE id = @id", connection);
            update.Parameters.AddWithValue("id", export.FileId);
            await update.ExecuteNonQueryAsync(Ct);
        }

        var response = await DownloadUrlAsync(reader, export.FileId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("storage.file.expired", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnotherTenantCannotResolveTheCustomerExport()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, "storage.file.read", CustomersPermissions.CustomerRead);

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
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'customers.export-ready.v1'", connection);
        var payload = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Ct))!).RootElement;

        Assert.Equal(export.FileId, payload.GetProperty("fileId").GetGuid());
        Assert.False(payload.TryGetProperty("downloadUrl", out var downloadUrl));
    }

    // Storage no referencia a Customers: su tabla lleva el permiso como literal, y este es el único lugar que ve los dos lados.
    [Fact]
    public void StorageRequiresTheCustomersReadPermissionByItsLiteral() =>
        Assert.Equal(CustomersPermissions.CustomerRead, FileOwnerModules.RequiredPermissionOf(FileOwnerType.CustomerExport));
}
