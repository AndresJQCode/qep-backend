using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary><c>GET /wms/settings</c> y <c>PUT /wms/settings/receiving</c> (spec T4 §5.7): la ruta que enciende la recepción por tenant.
/// El <c>GET</c> lo comparte con la rama del aviso en vivo, que le suma <c>urgentFreeTaskPush</c>.</summary>
public sealed class WmsSettingsEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(string tenant = TenantId) => $"{WmsUrl(tenant)}/settings";

    private static Task<HttpResponseMessage> PutRawAsync(HttpClient client, bool enabled, long version, string tenant = TenantId) =>
        client.PutAsJsonAsync($"{Url(tenant)}/receiving", new { receivingEnabled = enabled, version }, Ct);

    private static async Task<WmsSettingsDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<WmsSettingsDto>(Ct))!;
    }

    private static async Task<WmsSettingsDto> GetAsync(HttpClient client, string tenant = TenantId) =>
        await ReadAsync(await client.GetAsync(Url(tenant), Ct));

    private static async Task<(bool Enabled, long Version)> RowAsync(ReceivingFixture f) =>
        (await ScalarAsync<bool>(f.Database, "SELECT receiving_enabled FROM wms.settings WHERE tenant_id = @t", ("t", ReceivingFixture.Tenant)),
         await ScalarAsync<long>(f.Database, "SELECT version FROM wms.settings WHERE tenant_id = @t", ("t", ReceivingFixture.Tenant)));

    private static async Task<InboundDocumentDto> OpenDocumentAsync(ReceivingFixture f)
    {
        var variant = await f.VariantAsync("V-1");
        return await f.OpenDocumentAsync(f.ConfirmedOrder(ReceivingFixture.Line(variant, 10)).Id);
    }

    [Fact]
    public async Task GetWithoutRowIsOffAndVersionZero()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);

        var dto = await GetAsync(f.Manager);

        Assert.Equal((false, 0L), (dto.ReceivingEnabled, dto.Version));
    }

    [Fact]
    public async Task GetReadsTheStoredRow()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);

        var dto = await GetAsync(f.Manager);

        Assert.Equal((true, 1L), (dto.ReceivingEnabled, dto.Version));
    }

    [Fact]
    public async Task PutZeroCreatesTheRow()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);

        var response = await PutRawAsync(f.Manager, true, 0);

        var dto = await ReadAsync(response);
        Assert.Equal((true, 1L), (dto.ReceivingEnabled, dto.Version));
        Assert.Equal((true, 1L), await RowAsync(f));
        // Campo a campo: desde R2 el DTO lleva una lista (assignmentModes) y la igualdad de un record la compara por referencia.
        var read = await GetAsync(f.Manager);
        Assert.Equal(dto with { AssignmentModes = [] }, read with { AssignmentModes = [] });
        Assert.Equal(dto.AssignmentModes, read.AssignmentModes);
    }

    [Fact]
    public async Task PutAnExistingValueWithTheCurrentVersionBumpsIt()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        await ReadAsync(await PutRawAsync(f.Manager, true, 0));

        var turnedOff = await ReadAsync(await PutRawAsync(f.Manager, false, 1));

        Assert.Equal((false, 2L), (turnedOff.ReceivingEnabled, turnedOff.Version));
        Assert.Equal((false, 2L), await RowAsync(f));
    }

    [Fact]
    public async Task RepeatingTheSameValueIs200WithoutBumpingTheVersionOrAuditing()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        await ReadAsync(await PutRawAsync(f.Manager, true, 0));

        var again = await ReadAsync(await PutRawAsync(f.Manager, true, 1));

        Assert.Equal((true, 1L), (again.ReceivingEnabled, again.Version));
        Assert.Equal((true, 1L), await RowAsync(f));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.settings.updated", TenantId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task PutWithAStaleVersionIs412(long version)
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);

        var response = await PutRawAsync(f.Manager, false, version);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(response));
        Assert.Equal((true, 1L), await RowAsync(f));
        Assert.Equal(0, await CountAuditEntriesAsync(f.Factory, "wms.settings.updated", TenantId));
    }

    [Fact]
    public async Task ConcurrentCreateResolvesTo412()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);

        // Por HTTP: sea cual sea el orden, una crea (200) y la otra pierde con el mismo 412.
        var both = await Task.WhenAll(PutRawAsync(f.Manager, true, 0), PutRawAsync(f.Manager, true, 0));
        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed],
            both.Select(response => response.StatusCode).Order());
        Assert.Equal((true, 1L), await RowAsync(f));

        // Y el camino que sólo ocurre con las dos a la vez: ninguna vio la fila, las dos agregan y la clave primaria frena a la segunda.
        var otherTenant = Guid.Parse(OtherTenantId);
        await using var first = f.Factory.Services.CreateAsyncScope();
        await using var second = f.Factory.Services.CreateAsyncScope();
        var repositoryA = first.ServiceProvider.GetRequiredService<IWmsSettingsRepository>();
        var repositoryB = second.ServiceProvider.GetRequiredService<IWmsSettingsRepository>();
        Assert.Null(await repositoryA.FindForUpdateAsync(otherTenant, Ct));
        Assert.Null(await repositoryB.FindForUpdateAsync(otherTenant, Ct));
        repositoryA.Add(WmsSettings.Create(otherTenant, true, DateTimeOffset.UtcNow));
        repositoryB.Add(WmsSettings.Create(otherTenant, true, DateTimeOffset.UtcNow));
        await first.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);

        var lost = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", lost.Code);
    }

    [Fact]
    public async Task TurningOffWithOpenDocumentsIs422()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);
        await OpenDocumentAsync(f);

        var response = await PutRawAsync(f.Manager, false, 1);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.settings.receiving_has_open_documents", await CodeOfAsync(response));
        using var problem = JsonDocument.Parse(await BodyAsync(response));
        Assert.Equal(1, problem.RootElement.GetProperty("openDocumentCount").GetInt32());
        Assert.Equal((true, 1L), await RowAsync(f));
    }

    [Fact]
    public async Task TurningOffWithOnlyClosedDocumentsWorks()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);
        var variant = await f.VariantAsync("V-1");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(ReceivingFixture.Line(variant, 10)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, ReceivingFixture.CountBody(variant, 10));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        var current = await f.GetDocumentAsync(document.Id);
        var close = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/inbound-documents/{document.Id}/close", new { version = current.Version, acceptShortfall = false }, Ct);
        Assert.True(close.IsSuccessStatusCode, await BodyAsync(close));

        var dto = await ReadAsync(await PutRawAsync(f.Manager, false, 1));

        Assert.Equal((false, 2L), (dto.ReceivingEnabled, dto.Version));
    }

    [Fact]
    public async Task TurningOffAlreadyOffWithOpenDocumentsIsNotAnError()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);
        await OpenDocumentAsync(f);
        await f.SetReceivingAsync(false);

        var dto = await ReadAsync(await PutRawAsync(f.Manager, false, 1));

        Assert.Equal((false, 1L), (dto.ReceivingEnabled, dto.Version));
    }

    [Fact]
    public async Task NeedsWarehouseManage()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        using var reader = CreateClient(f.Factory, SubjectId, TenantId, WmsPermissions.DocumentRead, WmsPermissions.TaskManage);

        var put = await PutRawAsync(reader, true, 0);
        var get = await reader.GetAsync(Url(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(
            0,
            await ScalarAsync<int>(f.Database, "SELECT count(*)::int FROM wms.settings WHERE tenant_id = @t", ("t", ReceivingFixture.Tenant)));
    }

    [Fact]
    public async Task TheReadNeedsDocumentRead()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        using var nobody = CreateClient(f.Factory, SubjectId, TenantId, WmsPermissions.StockRead);

        var response = await nobody.GetAsync(Url(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ForeignTenantIs403()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: true);
        using var stranger = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);

        var put = await PutRawAsync(stranger, false, 1);
        var get = await stranger.GetAsync(Url(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        Assert.Equal((true, 1L), await RowAsync(f));
    }

    [Fact]
    public async Task WritesAuditInTheSameTransaction()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);

        await ReadAsync(await PutRawAsync(f.Manager, true, 0));
        await ReadAsync(await PutRawAsync(f.Manager, false, 1));

        // Un cambio, un rastro: el del 0 → 1 y el de apagarla. La fila y el rastro se confirman juntos.
        Assert.Equal(2, await CountAuditEntriesAsync(f.Factory, "wms.settings.updated", TenantId));
        // Lo rechazado no deja rastro (la transacción se deshace entera).
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await PutRawAsync(f.Manager, true, 0)).StatusCode);
        Assert.Equal(2, await CountAuditEntriesAsync(f.Factory, "wms.settings.updated", TenantId));
    }

    [Fact]
    public async Task TurningOnOpensTheReceivingWrites()
    {
        await using var f = await ReceivingFixture.CreateAsync(receivingEnabled: false);
        var variant = await f.VariantAsync("V-1");
        var order = f.ConfirmedOrder(ReceivingFixture.Line(variant, 10));
        Assert.Equal("wms.inbound.receiving_disabled", await CodeOfAsync(await f.OpenRawAsync(order.Id)));

        await ReadAsync(await PutRawAsync(f.Manager, true, 0));
        var open = await f.OpenRawAsync(order.Id);

        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
    }
}
