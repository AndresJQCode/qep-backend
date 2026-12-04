using System.Net;
using System.Net.Http.Json;
using Modules.Purchases.Application;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// <c>GET/PUT /purchases/settings</c> (spec 2026-12-03): el ajuste «confirmar al enviar» por tenant, con la versión en el cuerpo, 412
/// por versión vieja y 403 (nunca 404) entre tenants. Patrón de <see cref="WmsReceivingSwitchApiTests"/>.
/// </summary>
public sealed class PurchasesSettingsApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    private static string SettingsUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/purchases/settings";

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid tenantId, bool autoConfirmOnSend, long? version) =>
        client.PutAsJsonAsync(SettingsUrl(tenantId), new { autoConfirmOnSend, version }, Ct);

    // El gestor de ajustes y el lector de órdenes son dos permisos distintos: cada 403 queda atribuible al que falta.
    private HttpClient SettingsManager(PurchasesTestTenant tenant) =>
        CreateClient(Factory, tenant.SubjectId, tenant.TenantId, PurchasesPermissions.OrderRead, PurchasesPermissions.SettingsManage);

    private static async Task<PurchasesSettingsDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PurchasesSettingsDto>(Ct))!;
    }

    private async Task<long> UpdatedAuditsAsync(Guid tenantId) =>
        await ScalarAsync<long>(
            Factory,
            $"""
            SELECT count(*) AS "Value" FROM audit.entries
            WHERE tenant_id = {tenantId} AND action = 'purchases.settings.updated'
            """);

    [Fact]
    public async Task GetWithoutARowReturnsFalseAndVersionZero()
    {
        var tenant = await NewTenantAsync(Factory);
        using var reader = CreateReader(Factory, tenant);

        var settings = await ReadAsync(await reader.GetAsync(SettingsUrl(tenant.TenantId), Ct));

        Assert.Equal(new PurchasesSettingsDto(false, 0), settings);
    }

    [Fact]
    public async Task PutWithVersionZeroCreatesTheRow()
    {
        var tenant = await NewTenantAsync(Factory);
        using var manager = SettingsManager(tenant);

        var created = await ReadAsync(await PutAsync(manager, tenant.TenantId, true, 0));

        Assert.Equal(new PurchasesSettingsDto(true, 1), created);
        Assert.Equal(created, await ReadAsync(await manager.GetAsync(SettingsUrl(tenant.TenantId), Ct)));
        Assert.Equal(1, await UpdatedAuditsAsync(tenant.TenantId));
    }

    [Fact]
    public async Task PutWithAStaleVersionIs412AndChangesNothing()
    {
        var tenant = await NewTenantAsync(Factory);
        using var manager = SettingsManager(tenant);
        await ReadAsync(await PutAsync(manager, tenant.TenantId, true, 0));

        // Versión 0 sobre una fila que ya existe y una versión futura: las dos son «recarga».
        foreach (var stale in new long[] { 0, 5 })
        {
            var response = await PutAsync(manager, tenant.TenantId, false, stale);

            Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
            Assert.Equal("concurrency.conflict", await CodeOfAsync(response));
        }

        Assert.Equal(new PurchasesSettingsDto(true, 1), await ReadAsync(await manager.GetAsync(SettingsUrl(tenant.TenantId), Ct)));
        Assert.Equal(1, await UpdatedAuditsAsync(tenant.TenantId));
    }

    [Fact]
    public async Task PutWithARowButANewVersionBumpsItAndAuditsOnce()
    {
        var tenant = await NewTenantAsync(Factory);
        using var manager = SettingsManager(tenant);
        await ReadAsync(await PutAsync(manager, tenant.TenantId, true, 0));

        var off = await ReadAsync(await PutAsync(manager, tenant.TenantId, false, 1));

        Assert.Equal(new PurchasesSettingsDto(false, 2), off);
        Assert.Equal(2, await UpdatedAuditsAsync(tenant.TenantId));
    }

    [Fact]
    public async Task RepeatingTheSameValueIs200WithoutBumpingTheVersionOrAuditing()
    {
        var tenant = await NewTenantAsync(Factory);
        using var manager = SettingsManager(tenant);
        await ReadAsync(await PutAsync(manager, tenant.TenantId, true, 0));

        var repeated = await ReadAsync(await PutAsync(manager, tenant.TenantId, true, 1));

        Assert.Equal(new PurchasesSettingsDto(true, 1), repeated);
        Assert.Equal(1, await UpdatedAuditsAsync(tenant.TenantId));
    }

    [Fact]
    public async Task TwoCreatesAtTheSameTimeLeaveOneWinnerAnd412NotA500()
    {
        var tenant = await NewTenantAsync(Factory);
        using var first = SettingsManager(tenant);
        using var second = SettingsManager(tenant);

        var responses = await Task.WhenAll(
            PutAsync(first, tenant.TenantId, true, 0),
            PutAsync(second, tenant.TenantId, true, 0));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed],
            responses.Select(response => response.StatusCode).Order().ToArray());
        Assert.Equal(new PurchasesSettingsDto(true, 1), await ReadAsync(await first.GetAsync(SettingsUrl(tenant.TenantId), Ct)));
        Assert.Equal(1, await UpdatedAuditsAsync(tenant.TenantId));
    }

    [Fact]
    public async Task AnotherTenantIs403NeverNotFound()
    {
        var mine = await NewTenantAsync(Factory);
        var theirs = await NewTenantAsync(Factory);
        using var manager = SettingsManager(mine);

        var get = await manager.GetAsync(SettingsUrl(theirs.TenantId), Ct);
        var put = await PutAsync(manager, theirs.TenantId, true, 0);

        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(get));
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(put));
        Assert.Equal(0, await UpdatedAuditsAsync(theirs.TenantId));
    }

    [Fact]
    public async Task PutWithoutTheNewPermissionIs403WhileGetWorksWithOrderRead()
    {
        var tenant = await NewTenantAsync(Factory);
        using var manager = CreateManager(Factory, tenant);
        using var reader = CreateReader(Factory, tenant);

        // Gestionar órdenes no alcanza para cambiar los ajustes; leerlos sólo pide el permiso de leer órdenes.
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(manager, tenant.TenantId, true, 0)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(reader, tenant.TenantId, true, 0)).StatusCode);
        Assert.Equal(new PurchasesSettingsDto(false, 0), await ReadAsync(await reader.GetAsync(SettingsUrl(tenant.TenantId), Ct)));
    }

    [Fact]
    public async Task PutWithAMissingVersionIs422()
    {
        var tenant = await NewTenantAsync(Factory);
        using var manager = SettingsManager(tenant);

        var response = await PutAsync(manager, tenant.TenantId, true, null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Contains(await ErrorKeysAsync(response), key => string.Equals(key, "Version", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, await UpdatedAuditsAsync(tenant.TenantId));
    }
}
