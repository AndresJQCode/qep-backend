using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>La ficha de un ajuste (<c>GET /wms/adjustments/{id}</c>, spec 2026-11-28): la misma forma que la lista y el mismo permiso;
/// un id que no está entre los del tenant es 404 <c>wms.adjustment.not_found</c>.</summary>
public sealed class AdjustmentGetApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GettingAnAdjustmentReturnsTheSameDtoAsTheList()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var proposed = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 5)]));

        var response = await s.Manager.GetAsync($"{WmsUrl()}/adjustments/{proposed.Id}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<AdjustmentDto>(Ct))!;
        Assert.Equal((proposed.Id, proposed.Number, "Proposed"), (dto.Id, dto.Number, dto.Status));
        Assert.Equal("A-01-02", dto.Lines.Single().LocationCode);
    }

    [Fact]
    public async Task GettingAnUnknownAdjustmentIs404NotFound()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync($"{WmsUrl()}/adjustments/{Guid.CreateVersion7()}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("wms.adjustment.not_found", await CodeOfAsync(response));
    }

    [Fact]
    public async Task GettingAnAdjustmentWithoutTheReadPermissionIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var proposed = await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 5)]));
        using var nobody = CreateClient(factory, SubjectId, TenantId, WmsPermissions.AdjustmentPropose);

        var response = await nobody.GetAsync($"{WmsUrl()}/adjustments/{proposed.Id}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
