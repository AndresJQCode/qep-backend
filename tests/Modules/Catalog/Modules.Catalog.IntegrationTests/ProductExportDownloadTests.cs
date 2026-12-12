using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Catalog.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 2026-12-12: el Excel de productos exportado se registra como <c>FileResource</c> de dueño <c>ProductExport</c> y se descarga por
/// <c>POST /files/{id}/download-url</c> con el permiso de lectura de productos; ningún evento lleva una URL prefirmada. Corre el adaptador
/// real (<c>ProductExportStorage</c>) y el endpoint real de Storage; lo único sustituido es el bucket.
/// </summary>
public sealed class ProductExportDownloadTests
{
    private const string TenantId = "01900000-0000-7000-8000-000000000091";
    private const string SubjectId = "01900000-0000-7000-8000-000000000092";
    private const string OtherTenantId = "01900000-0000-7000-8000-0000000000a1";
    private const string OtherSubjectId = "01900000-0000-7000-8000-0000000000a2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ExportAccepted(Guid FileId, string FileName, int ProductCount, DateTimeOffset ExpiresAt);

    private static async Task SeedTenantAsync(WebApplicationFactory<Program> factory, string tenantId, string slug)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId));
        var now = DateTimeOffset.UtcNow;
        tenancy.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
            id, slug, "Catalog Export Download Tests", "es-CO", "America/Bogota", "yyyy-MM-dd",
            Modules.Tenancy.Domain.MembershipId.New(), now));
        foreach (var key in Modules.Tenancy.Domain.TenantModuleKeys.All)
        {
            tenancy.TenantModules.Add(Modules.Tenancy.Domain.TenantModule.Create(
                id, key, Modules.Tenancy.Domain.TenantModuleSources.Seed, now, note: null));
        }

        await tenancy.SaveChangesAsync(Ct);
    }

    private static HttpClient CreateClient(
        WebApplicationFactory<Program> factory, string subjectId, string tenantId, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        return client;
    }

    private static async Task<(TestDatabase Database, WebApplicationFactory<Program> Factory, InMemoryObjectStorage Bucket, ExportAccepted Export, HttpRequestMessage Request, HttpResponseMessage Response)>
        ExportedAsync()
    {
        var database = await StartDatabaseAsync();
        var bucket = new InMemoryObjectStorage();
        var factory = new CatalogApiFactory(database.GetConnectionString()).WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(bucket);
            }));
        await SeedTenantAsync(factory, TenantId, "catalog-export-download-tests");
        using var manager = CreateClient(
            factory, SubjectId, TenantId, CatalogPermissions.ProductRead, CatalogPermissions.ProductManage);
        var created = await manager.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/catalog/products",
            ProductBodies.Create(
                "Vela de soja",
                "AAA-1",
                new { prices = new Dictionary<string, decimal> { ["COP"] = 50_000m }, scales = Array.Empty<object>() }),
            Ct);
        created.EnsureSuccessStatusCode();

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/catalog/products/export");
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
        var (database, factory, bucket, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;

        Assert.NotEqual(Guid.Empty, export.FileId);
        Assert.Equal(
            1L,
            await CountAsync(
                database,
                "SELECT count(*) FROM storage.file_resources WHERE id = @id AND owner_type = 'ProductExport' AND status = 'Available'",
                ("id", export.FileId)));
        Assert.True(bucket.Has($"exports/tenants/{Guid.Parse(TenantId):N}/catalog/{export.FileId:N}.xlsx"));
    }

    [Fact]
    public async Task TheExportIsDownloadableThroughStorageWithTheProductReadPermission()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateClient(factory, SubjectId, TenantId, "storage.file.read", CatalogPermissions.ProductRead);

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/v1/tenants/{TenantId}/files/{export.FileId}/download-url");
        var response = await reader.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyOf(response));
        Assert.Contains($"{export.FileId:N}.xlsx", await BodyOf(response), StringComparison.Ordinal);
        await ApiEvidence.WriteAsync("Exportacion_productos_descarga_por_storage_200.json", request, null, response);
    }

    // storage.file.read es núcleo y lo tiene cualquier miembro del tenant; el export trae el catálogo completo, así que descargarlo o
    // listarlo exige además catalog.product.read.
    [Fact]
    public async Task ASameTenantCallerWithoutProductReadCannotDownloadTheExport()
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
    public async Task AnExpiredProductExportIsAGracefulError()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateClient(factory, SubjectId, TenantId, "storage.file.read", CatalogPermissions.ProductRead);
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
    public async Task AnotherTenantCannotResolveTheProductExport()
    {
        var (database, factory, _, export, _, _) = await ExportedAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId, "catalog-export-download-other");
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, "storage.file.read", CatalogPermissions.ProductRead);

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
            "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'catalog.product-export-ready.v1'", connection);
        var payload = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Ct))!).RootElement;

        Assert.Equal(export.FileId, payload.GetProperty("fileId").GetGuid());
        Assert.False(payload.TryGetProperty("downloadUrl", out var downloadUrl));
    }

    // Storage no referencia a Catalog: su tabla lleva el permiso como literal, y este es el único lugar que ve los dos lados.
    [Fact]
    public void StorageRequiresTheProductReadPermissionByItsLiteral() =>
        Assert.Equal(CatalogPermissions.ProductRead, FileOwnerModules.RequiredPermissionOf(FileOwnerType.ProductExport));
}
