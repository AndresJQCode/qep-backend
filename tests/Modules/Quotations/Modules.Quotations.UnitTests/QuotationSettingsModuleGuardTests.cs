using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El mínimo de compra es configuración compartida: los pedidos también lo aplican. El tenant que vende sólo por
/// pedidos tiene que poder leerlo y guardarlo, y el que no tiene cotizaciones ni pedidos, no.
/// </summary>
public sealed class QuotationSettingsModuleGuardTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static GetQuotationSettingsHandler Get(ITenantModules modules) =>
        new(new FixedQuotationSettingsStore(), modules, new StubExecutionContext(Guid.CreateVersion7(), TenantId));

    private static UpdateQuotationSettingsHandler Update(FixedQuotationSettingsStore store, ITenantModules modules) =>
        new(store, modules, new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubExecutionContext(Guid.CreateVersion7(), TenantId), new FixedClock(Now),
            new UpdateQuotationSettingsValidator());

    private static UpdateQuotationSettingsCommand NewDocument() =>
        new(TenantId, 3, new Dictionary<string, decimal> { ["COP"] = 100m });

    [Fact]
    public async Task TheMinimumPurchaseIsReadableWithOnlyOrdersOn()
    {
        var settings = await Get(FixedTenantModules.WithoutQuotations)
            .HandleAsync(new GetQuotationSettingsQuery(TenantId), TestContext.Current.CancellationToken);

        Assert.Equal(6, settings.MinimumUnits);
        Assert.Equal(new Dictionary<string, decimal> { ["COP"] = 500_000m, ["USD"] = 200m }, settings.MinimumTotals);
    }

    [Fact]
    public async Task TheMinimumPurchaseIsSavableWithOnlyOrdersOn()
    {
        var store = new FixedQuotationSettingsStore();

        var saved = await Update(store, FixedTenantModules.WithoutQuotations)
            .HandleAsync(NewDocument(), TestContext.Current.CancellationToken);

        Assert.Equal(3, saved.MinimumUnits);
        Assert.Equal(new Dictionary<string, decimal> { ["COP"] = 100m }, saved.MinimumTotals);
        Assert.Equal(3, store.Settings.MinimumUnits);
        Assert.Equal(new Dictionary<string, decimal> { ["COP"] = 100m }, store.Settings.MinimumTotals);
    }

    [Fact]
    public async Task TheMinimumPurchaseIsReadableWithOnlyQuotationsOn()
    {
        var settings = await Get(FixedTenantModules.WithoutOrders)
            .HandleAsync(new GetQuotationSettingsQuery(TenantId), TestContext.Current.CancellationToken);

        Assert.Equal(6, settings.MinimumUnits);
    }

    [Fact]
    public async Task TheMinimumPurchaseIsForbiddenWithNeitherModuleOn()
    {
        var read = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Get(FixedTenantModules.WithoutQuotationsNorOrders)
                .HandleAsync(new GetQuotationSettingsQuery(TenantId), TestContext.Current.CancellationToken));
        var write = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Update(new FixedQuotationSettingsStore(), FixedTenantModules.WithoutQuotationsNorOrders)
                .HandleAsync(NewDocument(), TestContext.Current.CancellationToken));

        Assert.Equal(TenantModuleGuard.ModuleNotEnabledCode, read.Code);
        Assert.Equal(TenantModuleGuard.ModuleNotEnabledCode, write.Code);
    }
}
