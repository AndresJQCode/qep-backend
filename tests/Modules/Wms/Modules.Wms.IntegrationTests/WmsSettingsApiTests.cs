using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Spec WMS 2026-11-28 §4.7 (cambio aprobado por el owner el 2026-11-28): the tenant's task push setting lives in the existing
/// <c>wms.settings</c> row (one per tenant, no row = every switch at its default). <c>GET /wms/settings</c> reads it with
/// <c>wms.document.read</c>; <c>PUT /wms/settings/task-push</c> changes it with <c>wms.task.manage</c>, with the row's <c>version</c> in the
/// body (<c>0</c> creates the row, a stale one is 412), a 422 <c>validation.failed</c> with the <c>errors</c> map for an unknown value, and an
/// atomic audit entry.
/// </summary>
public sealed class WmsSettingsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string SettingsUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/settings";

    private static HttpRequestMessage PutTaskPush(object body, string tenantId = TenantId)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{SettingsUrl(tenantId)}/task-push") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Client", "web");
        return request;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task SettingsDefaultsToOffWithoutARow()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateReader(factory);

        var response = await client.GetAsync(SettingsUrl(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var settings = await ReadAsync(response);
        Assert.False(settings.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal("Off", settings.GetProperty("urgentFreeTaskPush").GetString());
        Assert.Equal(0, settings.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task PutTaskPushWithVersionZeroCreatesTheRowAndAudits()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var response = await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "WarehouseOperators", version = 0 }), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var settings = await ReadAsync(response);
        Assert.Equal("WarehouseOperators", settings.GetProperty("urgentFreeTaskPush").GetString());
        Assert.False(settings.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal(1, settings.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));

        var read = await ReadAsync(await client.GetAsync(SettingsUrl(), Ct));
        Assert.Equal("WarehouseOperators", read.GetProperty("urgentFreeTaskPush").GetString());
        Assert.Equal(1, read.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task PutTaskPushWithAStaleVersionIs412AndChangesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "WarehouseOperators", version = 0 }), Ct)).StatusCode);

        var stale = await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "Off", version = 0 }), Ct);

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var read = await ReadAsync(await client.GetAsync(SettingsUrl(), Ct));
        Assert.Equal("WarehouseOperators", read.GetProperty("urgentFreeTaskPush").GetString());

        var fresh = await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "Off", version = 1 }), Ct);

        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal(2, (await ReadAsync(fresh)).GetProperty("version").GetInt64());
        Assert.Equal(2, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
    }

    private static HttpRequestMessage PutReceiving(object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{SettingsUrl()}/receiving") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Client", "web");
        return request;
    }

    [Fact]
    public async Task EachSectionPutChangesOnlyItsFieldAndSharesTheRowVersion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        // Cada PUT con version 0 crea la fila con el otro campo en su valor por defecto.
        var receiving = await ReadAsync(await client.SendAsync(PutReceiving(new { receivingEnabled = true, version = 0 }), Ct));
        Assert.True(receiving.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal("Off", receiving.GetProperty("urgentFreeTaskPush").GetString());
        Assert.Equal(1, receiving.GetProperty("version").GetInt64());

        // El otro PUT respeta la versión que dejó el primero: con la vieja (1 es la vigente, 0 la vieja) pierde.
        var stale = await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "WarehouseOperators", version = 0 }), Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        var push = await ReadAsync(await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "WarehouseOperators", version = 1 }), Ct));
        Assert.True(push.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal("WarehouseOperators", push.GetProperty("urgentFreeTaskPush").GetString());
        Assert.Equal(2, push.GetProperty("version").GetInt64());

        // La versión 1 ya no sirve para el PUT de recepción: la subió el del push.
        var staleReceiving = await client.SendAsync(PutReceiving(new { receivingEnabled = false, version = 1 }), Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleReceiving.StatusCode);

        var off = await ReadAsync(await client.SendAsync(PutReceiving(new { receivingEnabled = false, version = 2 }), Ct));
        Assert.False(off.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal("WarehouseOperators", off.GetProperty("urgentFreeTaskPush").GetString());
        Assert.Equal(3, off.GetProperty("version").GetInt64());

        // Un solo GET devuelve los dos campos y la versión de la fila.
        var read = await ReadAsync(await client.GetAsync(SettingsUrl(), Ct));
        Assert.False(read.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal("WarehouseOperators", read.GetProperty("urgentFreeTaskPush").GetString());
        Assert.Equal(3, read.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task PutTaskPushRejectsAnUnknownValueWithValidationFailed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var response = await client.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "Everyone", version = 0 }), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("urgentFreeTaskPush", out var messages));
        Assert.NotEqual(0, messages.GetArrayLength());
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
    }

    [Fact]
    public async Task PutTaskPushRequiresTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        var response = await reader.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "WarehouseOperators", version = 0 }), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
    }

    [Fact]
    public async Task ReadingSettingsRequiresDocumentRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateClient(factory, SubjectId, TenantId, WmsPermissions.TaskManage);

        var response = await client.GetAsync(SettingsUrl(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task SettingsOfAnotherTenantAreForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var foreign = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);

        var read = await foreign.GetAsync(SettingsUrl(), Ct);
        var write = await foreign.SendAsync(PutTaskPush(new { urgentFreeTaskPush = "WarehouseOperators", version = 0 }), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }
}
