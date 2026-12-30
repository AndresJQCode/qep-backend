using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 909, «Persistencia»: que las marcas de un plato y la configuración de cocina vuelven como se guardaron.</summary>
public sealed class RestaurantKitchenPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemberId NewMember() => new(Guid.CreateVersion7());

    private static async Task SaveAsync(QepApiFactory factory, Action<IServiceProvider> add)
    {
        using var scope = factory.Services.CreateScope();
        add(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
    }

    // Como los handlers: transacción, cuenta con candado y platos, cambio y guardado.
    private static async Task ChangeAsync(QepApiFactory factory, TableCheck check, Action<TableCheck> change)
    {
        using var scope = factory.Services.CreateScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
            .FindWithRoundsAsync(check.TenantId, check.Id, forUpdate: true, Ct);
        Assert.NotNull(loaded);
        change(loaded);
        await unitOfWork.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<TableCheck> LoadAsync(QepApiFactory factory, TableCheck check)
    {
        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
            .FindWithRoundsAsync(check.TenantId, check.Id, forUpdate: false, Ct);
        Assert.NotNull(loaded);
        return loaded;
    }

    [Fact]
    public async Task TheMarksOfAnItemComeBackAsSaved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var check = NewCheck(floor, NewMember());
        var cook = NewMember();
        var waiter = NewMember();
        await SaveAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            services.GetRequiredService<ITableCheckRepository>().Add(check);
        });
        var burger = Item("Hamburguesa", 2m, 18_500m);
        var lemonade = Item("Limonada", 1m, 6_000m) with { SkipsKitchen = true };
        await ChangeAsync(factory, check, loaded => loaded.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [burger, lemonade], "COP", PriceRounding.LegacyFor("COP"),
            loaded.WaiterId, loaded.WaiterName, Now));

        await ChangeAsync(factory, check, loaded =>
            loaded.MarkItemReady(loaded.Rounds[0].Items[0].Id, cook, Now.AddMinutes(3)));

        var ready = await LoadAsync(factory, check);
        var item = ready.Rounds[0].Items[0];
        Assert.Equal(1, ready.ReadyItemsCount);
        Assert.Equal(
            (CheckItemStatus.Ready, false, (MemberId?)cook, (DateTimeOffset?)Now.AddMinutes(3)),
            (item.Status, item.SkipsKitchen, item.ReadyBy, item.ReadyAt));
        Assert.Equal((null, null), (item.ServedBy, item.ServedAt));
        Assert.True(ready.Rounds[0].Items[1].SkipsKitchen);

        await ChangeAsync(factory, check, loaded =>
            loaded.MarkItemServed(loaded.Rounds[0].Items[0].Id, waiter, Now.AddMinutes(5)));

        var served = await LoadAsync(factory, check);
        var after = served.Rounds[0].Items[0];
        Assert.Equal(0, served.ReadyItemsCount);
        Assert.Equal(
            (CheckItemStatus.Served, (MemberId?)waiter, (DateTimeOffset?)Now.AddMinutes(5), (MemberId?)cook),
            (after.Status, after.ServedBy, after.ServedAt, after.ReadyBy));
    }

    [Fact]
    public async Task SettingsComeBackAsSaved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var categories = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var settings = RestaurantSettings.CreateDefault(tenantId);
        settings.Replace(categories, Now);

        await SaveAsync(factory, services => services.GetRequiredService<IRestaurantSettingsRepository>().Add(settings));

        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<IRestaurantSettingsRepository>()
            .FindAsync(tenantId, forUpdate: false, Ct);
        Assert.NotNull(loaded);
        Assert.Equal(categories, loaded.KitchenExcludedCategoryIds);
        Assert.Equal(Now, loaded.UpdatedAt);
    }
}
