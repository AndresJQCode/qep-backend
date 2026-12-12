using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 2026-12-12 (export-file-storage-permissions): el Excel de cotizaciones y el de pedidos se registran como <c>FileResource</c> de
/// dueño <c>QuotationExport</c> / <c>OrderExport</c> y se descargan por <c>POST /files/{id}/download-url</c> con el permiso del endpoint
/// que pidió la exportación; ningún evento lleva una URL prefirmada. Corre el procesador, el adaptador y el endpoint reales; lo único
/// sustituido es el bucket (el doble del harness).
/// </summary>
public sealed class QuotationsExportDownloadTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record AcceptedDto(Guid JobId, DateTimeOffset RequestedAt);

    private sealed record ExportedFile(QepApiFactory Factory, Guid TenantId, Guid OwnerUserId, Guid FileId);

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    // Siembra una cotización o un pedido, pide el export por su endpoint, corre el job y toma el fileId del evento.
    private async Task<ExportedFile> ExportedAsync(ExportJobKind kind)
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        string url;
        if (kind == ExportJobKind.Quotations)
        {
            var customerId = await CreateActiveCustomerAsync(client, tenantId);
            await CreateQuotationAsync(client, tenantId, customerId);
            url = $"{QuotationsUrl(tenantId)}/export?{CurrentCreatedRange()}";
        }
        else
        {
            await CreateOrderAsync(client, factory, tenantId);
            url = $"{OrdersUrl(tenantId)}/export?{CurrentConvertedRange()}";
        }

        var response = await client.PostAsync(url, content: null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.NotNull(await response.Content.ReadFromJsonAsync<AcceptedDto>(Ct));

        Assert.Equal(ExportJobRunOutcome.Completed, await RunExportJobAsync(factory));

        var ready = Assert.Single(await OutboxMessagesAsync(factory, "quotations.export-ready.v1"));
        using var payload = JsonDocument.Parse(ready.PayloadJson);
        return new ExportedFile(factory, tenantId, ownerUserId, payload.RootElement.GetProperty("fileId").GetGuid());
    }

    private static HttpClient DownloaderOf(ExportedFile export, params string[] permissions) =>
        CreateClient(export.Factory, export.OwnerUserId.ToString(), export.TenantId.ToString(), permissions);

    private static HttpRequestMessage DownloadUrlRequest(Guid tenantId, Guid fileId) =>
        new(HttpMethod.Post, $"/api/v1/tenants/{tenantId}/files/{fileId}/download-url");

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [Fact]
    public async Task TheQuotationsExportIsDownloadableThroughStorageWithTheQuotationReadPermission()
    {
        var export = await ExportedAsync(ExportJobKind.Quotations);
        using var reader = DownloaderOf(export, StoragePermissions.FileRead, QuotationsPermissions.QuotationRead);

        using var request = DownloadUrlRequest(export.TenantId, export.FileId);
        var response = await reader.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains($"{export.FileId:N}.xlsx", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await ApiEvidence.WriteAsync("Exportacion_cotizaciones_descarga_por_storage_200.json", request, null, response);
    }

    // storage.file.read es núcleo y lo tiene cualquier miembro del tenant; el export trae las cotizaciones del rango, así que descargarlo
    // o listarlo exige además quotations.quotation.read.
    [Fact]
    public async Task ACallerWithoutQuotationReadCannotDownloadTheQuotationsExport()
    {
        var export = await ExportedAsync(ExportJobKind.Quotations);
        using var withoutPermission = DownloaderOf(export, StoragePermissions.FileRead);

        using var request = DownloadUrlRequest(export.TenantId, export.FileId);
        var denied = await withoutPermission.SendAsync(request, Ct);
        var listed = await withoutPermission.GetAsync($"/api/v1/tenants/{export.TenantId}/files?pageSize=100", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(denied));
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.DoesNotContain(
            export.FileId.ToString(), await listed.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        await ApiEvidence.WriteAsync("Exportacion_cotizaciones_sin_permiso_403.json", request, null, denied);
    }

    [Fact]
    public async Task TheOrdersExportIsDownloadableThroughStorageWithTheOrderReadPermission()
    {
        var export = await ExportedAsync(ExportJobKind.Orders);
        using var reader = DownloaderOf(export, StoragePermissions.FileRead, OrdersPermissions.OrderRead);

        using var request = DownloadUrlRequest(export.TenantId, export.FileId);
        var response = await reader.SendAsync(request, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains($"{export.FileId:N}.xlsx", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await ApiEvidence.WriteAsync("Exportacion_pedidos_descarga_por_storage_200.json", request, null, response);
    }

    // Billing lee pedidos y no cotizaciones (decisión del owner, 2026-10-01): el permiso de pedidos no abre el export de cotizaciones.
    [Fact]
    public async Task OrderReadDoesNotOpenAQuotationsExport()
    {
        var export = await ExportedAsync(ExportJobKind.Quotations);
        using var billing = DownloaderOf(export, StoragePermissions.FileRead, OrdersPermissions.OrderRead);

        var denied = await billing.SendAsync(DownloadUrlRequest(export.TenantId, export.FileId), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(denied));
    }

    [Fact]
    public async Task AnExpiredQuotationsExportIsAGracefulError()
    {
        var export = await ExportedAsync(ExportJobKind.Quotations);
        using var reader = DownloaderOf(export, StoragePermissions.FileRead, QuotationsPermissions.QuotationRead);
        await ExecuteSqlAsync(
            export.Factory,
            $"UPDATE storage.file_resources SET created_at = now() - interval '3 days' WHERE id = '{export.FileId}'");

        var response = await reader.SendAsync(DownloadUrlRequest(export.TenantId, export.FileId), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("storage.file.expired", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AnotherTenantCannotResolveTheQuotationsExport()
    {
        var export = await ExportedAsync(ExportJobKind.Quotations);
        var (otherTenantId, otherUserId, outsider) = await RegisterTenantAsync(
            export.Factory, StoragePermissions.FileRead, QuotationsPermissions.QuotationRead);
        using var _ = outsider;

        var response = await outsider.SendAsync(DownloadUrlRequest(otherTenantId, export.FileId), Ct);

        Assert.NotEqual(export.OwnerUserId, otherUserId);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheReadyEventCarriesTheFileIdAndNoPresignedLink()
    {
        var export = await ExportedAsync(ExportJobKind.Quotations);

        var ready = Assert.Single(await OutboxMessagesAsync(export.Factory, "quotations.export-ready.v1"));
        using var payload = JsonDocument.Parse(ready.PayloadJson);
        Assert.Equal(export.FileId, payload.RootElement.GetProperty("fileId").GetGuid());
        Assert.False(payload.RootElement.TryGetProperty("downloadUrl", out var downloadUrl));
        await using var scope = export.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var registered = await dbContext.Database
            .SqlQuery<long>(
                $"SELECT count(*) AS \"Value\" FROM storage.file_resources WHERE id = {export.FileId} AND owner_type = 'QuotationExport'")
            .SingleAsync(Ct);
        Assert.Equal(1L, registered);
    }

    // Storage no referencia a Quotations: su tabla lleva los permisos como literal, y estas son las que ven los dos lados.
    [Fact]
    public void StorageRequiresTheQuotationReadPermissionByItsLiteral() =>
        Assert.Equal(
            QuotationsPermissions.QuotationRead, FileOwnerModules.RequiredPermissionOf(FileOwnerType.QuotationExport));

    [Fact]
    public void StorageRequiresTheOrderReadPermissionByItsLiteral() =>
        Assert.Equal(OrdersPermissions.OrderRead, FileOwnerModules.RequiredPermissionOf(FileOwnerType.OrderExport));
}
