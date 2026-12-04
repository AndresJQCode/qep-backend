using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Spec 2026-12-04: abrir, iniciar, confirmar y descartar una recepción piden <c>wms.receipt.manage</c> (supervisor); el operario,
/// con sólo <c>wms.receipt.perform</c>, cuenta y nada más. Sin el permiso es 403, nunca 404.</summary>
public sealed class ReceiptManagePermissionApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> MemberWithAsync(ReceivingFixture f, params string[] permissions)
    {
        var subject = $"01900000-0000-7000-8000-00000000{Random.Shared.Next(0x1000, 0xfffe):x4}";
        await SeedCallerMembershipAsync(f.Factory, TenantId, subject);
        return CreateClient(f.Factory, subject, TenantId, permissions);
    }

    [Fact]
    public async Task AnOperatorWithOnlyPerformCannotOpenStartConfirmOrDiscardButCanCount()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("MP-1");
        var order = f.ConfirmedOrder(Line(variant, 5));
        var document = await f.OpenDocumentAsync(order.Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        using var operatorClient = await MemberWithAsync(f, WmsPermissions.ReceiptPerform, WmsPermissions.DocumentRead);

        var open = await f.OpenRawAsync(order.Id, client: operatorClient);
        var start = await f.StartReceiptRawAsync(document.Id, client: operatorClient);
        var confirm = await f.ConfirmRawAsync(receipt.Id, receipt.Version, operatorClient);
        var discard = await f.DiscardRawAsync(receipt.Id, receipt.Version, operatorClient);
        var count = await f.CountRawAsync(receipt.Id, CountBody(variant, 5), client: operatorClient);

        Assert.Equal(HttpStatusCode.Forbidden, open.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, confirm.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, discard.StatusCode);
        Assert.Equal(HttpStatusCode.OK, count.StatusCode);
    }

    [Fact]
    public async Task ASupervisorWithManageOpensStartsAndConfirms()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("MP-2");
        var order = f.ConfirmedOrder(Line(variant, 5));
        using var supervisor = await MemberWithAsync(f, WmsPermissions.ReceiptManage, WmsPermissions.DocumentRead);

        var open = await f.OpenRawAsync(order.Id, client: supervisor);
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        var document = (await open.Content.ReadFromJsonAsync<InboundDocumentDto>(Ct))!;
        var receipt = await f.StartReceiptAsync(document.Id, supervisor);
        await f.CountAsync(receipt.Id, CountBody(variant, 5));

        var confirm = await f.ConfirmRawAsync(receipt.Id, (await f.GetReceiptAsync(receipt.Id)).Version, supervisor);

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
    }

    [Fact]
    public async Task ASupervisorWithManageDiscardsACountingReceipt()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("MP-3");
        var document = await f.OpenDocumentAsync(f.ConfirmedOrder(Line(variant, 5)).Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        using var supervisor = await MemberWithAsync(f, WmsPermissions.ReceiptManage, WmsPermissions.DocumentRead);

        var discard = await f.DiscardRawAsync(receipt.Id, receipt.Version, supervisor);

        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
    }
}
