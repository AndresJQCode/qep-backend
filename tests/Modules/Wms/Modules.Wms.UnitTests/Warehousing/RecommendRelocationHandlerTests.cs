using BuildingBlocks.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using static Modules.Wms.UnitTests.IntelligenceAiWorld;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.8: el orden de pedir una recomendación.</summary>
public sealed class RecommendRelocationHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RelocationRecommendationDto> HandleAsync(
        IntelligenceAiWorld world, RelocationSnapshotLoaderTests.FakeStores stores) =>
        new RecommendRelocationHandler(
            world,
            world.Authorization(),
            world.Caller(),
            world.Warehouses(),
            new RelocationSnapshotLoader(stores, stores, stores),
            world.Runner(),
            world)
            .HandleAsync(new RecommendRelocationCommand(Tenant, WarehouseKey), Ct);

    [Fact]
    public async Task TheOrderIsPermissionWarehouseMemberAvailabilityLayoutProfile()
    {
        var noLayout = Stores(withProfile: false);
        noLayout.Layout = new LayoutDto(0, null, []);

        var denied = new IntelligenceAiWorld { Denied = true, WarehouseExists = false };
        await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(denied, noLayout));
        Assert.Equal(["authorize wms.intelligence.manage"], denied.Log);

        var foreign = new IntelligenceAiWorld { WarehouseExists = false, Availability = new(false, "module_off") };
        await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(foreign, noLayout));
        Assert.Equal(["authorize wms.intelligence.manage", "warehouse"], foreign.Log);

        var unavailable = new IntelligenceAiWorld { Availability = new(false, "module_off") };
        var off = await Assert.ThrowsAsync<WmsDomainException>(() => HandleAsync(unavailable, noLayout));
        Assert.Equal("wms.intelligence.ai_unavailable", off.Code);
        Assert.Equal(["authorize wms.intelligence.manage", "warehouse", "member", "describe"], unavailable.Log);

        var available = new IntelligenceAiWorld();
        var error = await Assert.ThrowsAsync<WmsDomainException>(() => HandleAsync(available, noLayout));
        Assert.Equal("wms.relocation.no_layout", error.Code);
    }

    [Fact]
    public async Task WithoutLayoutOrProfileTheAiIsNeverCalled()
    {
        var noLayout = Stores();
        noLayout.Layout = new LayoutDto(0, null, []);
        foreach (var (stores, code) in new[]
        {
            (noLayout, "wms.relocation.no_layout"),
            (Stores(withProfile: false), "wms.relocation.no_active_profile"),
        })
        {
            var world = new IntelligenceAiWorld();

            var error = await Assert.ThrowsAsync<WmsDomainException>(() => HandleAsync(world, stores));

            Assert.Equal(code, error.Code);
            Assert.DoesNotContain("analyze", world.Log);
            Assert.Empty(world.Rows);
        }
    }

    [Fact]
    public async Task TheAskCarriesTheRecommendationPurposeAndSchema()
    {
        var world = new IntelligenceAiWorld();

        var dto = await HandleAsync(world, Stores());

        var ask = Assert.Single(world.Asks);
        Assert.Equal(
            (Tenant, "wms.relocation.recommendation", IntelligenceAiPrompts.Recommendation, (string?)null, IntelligenceAiSchemas.Recommendation),
            (ask.TenantId, ask.Purpose, ask.Instructions, ask.Question, ask.OutputSchemaJson));
        Assert.Contains("\"facts\"", ask.InputJson, StringComparison.Ordinal);
        Assert.Equal(Assert.Single(world.Rows).Id, dto.AiRequestId);
        Assert.Equal(1, world.Log.Count(step => step == "describe"));
        Assert.Equal("WindowDays", Assert.Single(dto.Evidence).Fact);
    }
}
