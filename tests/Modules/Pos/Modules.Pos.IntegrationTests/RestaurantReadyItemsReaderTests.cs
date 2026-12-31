using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 982: qué le queda listo a un mesero en una cuenta abierta, y con qué nombre de mesa.</summary>
public sealed class RestaurantReadyItemsReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemberId NewMember() => new(Guid.CreateVersion7());

    private static async Task SaveAsync(QepApiFactory factory, Floor floor, params TableCheck[] checks)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IFloorRepository>().Add(floor);
        foreach (var check in checks)
        {
            scope.ServiceProvider.GetRequiredService<ITableCheckRepository>().Add(check);
        }

        await scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task<string?> FindAsync(QepApiFactory factory, Guid tenantId, TableCheck check, MemberId waiter)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IReadyItemsReader>()
            .FindTableNameAsync(tenantId, check.Id, waiter, Ct);
    }

    private static KitchenRound Send(TableCheck check, MemberId waiter) =>
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Item("Hamburguesa", 1m, 18_500m)], "COP",
            PriceRounding.LegacyFor("COP"), waiter, "Mesero", Now);

    [Fact]
    public async Task OnlyTheReadyItemsOfThatWaiterCount()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var laura = NewMember();
        var andres = NewMember();
        var check = NewCheck(floor, laura);
        Send(check, laura);
        var andresRound = Send(check, andres);
        check.MarkItemReady(andresRound.Items[0].Id, NewMember(), Now);
        await SaveAsync(factory, floor, check);

        Assert.Null(await FindAsync(factory, floor.TenantId, check, laura));
        Assert.Equal("Mesa 2", await FindAsync(factory, floor.TenantId, check, andres));
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("served")]
    [InlineData("cancelled")]
    [InlineData("closed")]
    public async Task NothingIsLeftOnceServedCancelledOrClosed(string outcome)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var waiter = NewMember();
        var check = NewCheck(floor, waiter);
        var itemId = Send(check, waiter).Items[0].Id;
        switch (outcome)
        {
            case "served":
                check.MarkItemReady(itemId, NewMember(), Now);
                check.MarkItemServed(itemId, waiter, Now);
                break;
            case "cancelled":
                check.MarkItemReady(itemId, NewMember(), Now);
                check.CancelItem(itemId, "cambió", waiter, Now);
                break;
            case "closed":
                check.MarkItemReady(itemId, NewMember(), Now);
                break;
        }

        await SaveAsync(factory, floor, check);
        if (outcome == "closed")
        {
            await ExecuteSqlAsync(
                database, "UPDATE pos.table_checks SET status = 'Charged' WHERE tenant_id = @tenantId",
                ("tenantId", floor.TenantId));
        }

        Assert.Null(await FindAsync(factory, floor.TenantId, check, waiter));
    }

    [Fact]
    public async Task TheNameIsTheCurrentOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var waiter = NewMember();
        var check = NewCheck(floor, waiter);
        check.MarkItemReady(Send(check, waiter).Items[0].Id, NewMember(), Now);
        check.MoveTo(floor.Tables[1]);
        await SaveAsync(factory, floor, check);

        Assert.Equal(floor.Tables[1].Name, await FindAsync(factory, floor.TenantId, check, waiter));

        await ExecuteSqlAsync(
            database, "UPDATE pos.dining_tables SET name = 'Ventana' WHERE tenant_id = @tenantId",
            ("tenantId", floor.TenantId));
        Assert.Equal("Ventana", await FindAsync(factory, floor.TenantId, check, waiter));

        await ExecuteSqlAsync(
            database, "DELETE FROM pos.dining_tables WHERE tenant_id = @tenantId", ("tenantId", floor.TenantId));
        Assert.Equal(check.TableName, await FindAsync(factory, floor.TenantId, check, waiter));
    }

    [Fact]
    public async Task AnotherTenantSeesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var waiter = NewMember();
        var check = NewCheck(floor, waiter);
        check.MarkItemReady(Send(check, waiter).Items[0].Id, NewMember(), Now);
        await SaveAsync(factory, floor, check);

        Assert.Null(await FindAsync(factory, Guid.CreateVersion7(), check, waiter));
    }
}
