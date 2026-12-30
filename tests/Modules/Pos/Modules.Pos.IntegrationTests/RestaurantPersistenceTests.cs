using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 905, «Persistencia»: lo que sólo la base hace cumplir (el índice parcial de una cuenta abierta por mesa, las
/// claves con tenant_id) y que el salón vuelve tal como se guardó.
/// </summary>
public sealed class RestaurantPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemberId NewWaiter() => new(Guid.CreateVersion7());

    private static async Task SaveAsync(QepApiFactory factory, Action<IServiceProvider> add)
    {
        using var scope = factory.Services.CreateScope();
        add(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task AFloorComesBackAsItWasSaved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var layout = Layout();
        var floor = NewFloor(Guid.CreateVersion7(), layout);
        var check = NewCheck(floor, NewWaiter());
        await SaveAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            services.GetRequiredService<ITableCheckRepository>().Add(check);
        });

        foreach (var rowLock in new[] { FloorLock.None, FloorLock.Share, FloorLock.Update })
        {
            using var scope = factory.Services.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);

            var loaded = await scope.ServiceProvider.GetRequiredService<IFloorRepository>()
                .FindAsync(floor.TenantId, rowLock, Ct);
            var loadedCheck = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
                .FindAsync(floor.TenantId, check.Id, rowLock == FloorLock.Update, Ct);

            Assert.NotNull(loaded);
            Assert.Equal((18.5m, 12.25m, 1L, Now), (loaded.WidthM, loaded.LengthM, loaded.Version, loaded.UpdatedAt));
            Assert.Equal(
                layout.Zones,
                loaded.Zones.Select(zone => new DiningZoneInput(
                    zone.Id, zone.Name, zone.X, zone.Z, zone.WidthM, zone.DepthM, zone.FloorStyle)));
            Assert.Equal(
                layout.Tables,
                loaded.Tables.Select(table => new DiningTableInput(
                    table.Id, table.Name, table.Seats, table.Shape, table.X, table.Z, table.WidthM, table.DepthM,
                    table.RotationDeg)));
            Assert.Equal(
                layout.Elements,
                loaded.Elements.Select(element => new FloorElementInput(
                    element.Id, element.Kind, element.Name, element.X, element.Z, element.WidthM, element.DepthM,
                    element.RotationDeg)));
            Assert.NotNull(loadedCheck);
            Assert.Equal((check.TableId, "Mesa 2", 3, TableCheckStatus.Open), (loadedCheck.TableId, loadedCheck.TableName, loadedCheck.GuestCount, loadedCheck.Status));
        }
    }

    [Fact]
    public async Task TwoOpenChecksOnTheSameTableAreRejectedByThePartialIndex()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(NewCheck(floor, NewWaiter())));

        var error = await Assert.ThrowsAsync<PosDomainException>(() => SaveAsync(
            factory, services => services.GetRequiredService<ITableCheckRepository>().Add(NewCheck(floor, NewWaiter()))));

        Assert.Equal("restaurant.table.occupied", error.Code);
    }

    [Fact]
    public async Task AReleasedCheckDoesNotBlockTheTable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var released = NewCheck(floor, NewWaiter());
        released.Release(released.WaiterId, Now);
        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(released));

        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(NewCheck(floor, NewWaiter())));

        using var scope = factory.Services.CreateScope();
        var checks = scope.ServiceProvider.GetRequiredService<ITableCheckRepository>();
        Assert.True(await checks.HasOpenAsync(floor.TenantId, floor.Tables[0].Id, Ct));
        Assert.Single(await checks.ListOpenAsync(floor.TenantId, Ct));
    }

    [Fact]
    public async Task TheSameIdInAnotherTenantDoesNotCollide()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var layout = Layout();
        var id = new TableCheckId(Guid.CreateVersion7());
        var mine = NewFloor(Guid.CreateVersion7(), layout);
        var theirs = NewFloor(Guid.CreateVersion7(), layout);

        foreach (var floor in new[] { mine, theirs })
        {
            await SaveAsync(factory, services =>
            {
                services.GetRequiredService<IFloorRepository>().Add(floor);
                services.GetRequiredService<ITableCheckRepository>().Add(NewCheck(floor, NewWaiter(), id));
            });
        }

        using var scope = factory.Services.CreateScope();
        var found = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
            .FindAsync(theirs.TenantId, id, forUpdate: false, Ct);
        Assert.Equal(theirs.TenantId, found?.TenantId);
    }

    [Fact]
    public async Task TwoFirstFloorsForTheSameTenantAreAConcurrencyConflict()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        await SaveAsync(factory, services => services.GetRequiredService<IFloorRepository>().Add(NewFloor(tenantId, Layout())));

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(
            factory, services => services.GetRequiredService<IFloorRepository>().Add(NewFloor(tenantId, Layout()))));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    // El salón se reemplaza sobre las filas que ya hay: lo que sigue se actualiza y lo que no viene se borra.
    [Fact]
    public async Task ReplacingAStoredFloorUpdatesAndRemovesItsPieces()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var layout = Layout();
        var tenantId = Guid.CreateVersion7();
        await SaveAsync(factory, services => services.GetRequiredService<IFloorRepository>().Add(NewFloor(tenantId, layout)));
        var moved = layout.Tables[1] with { X = 12m };

        using (var write = factory.Services.CreateScope())
        {
            var floor = await write.ServiceProvider.GetRequiredService<IFloorRepository>()
                .FindAsync(tenantId, FloorLock.None, Ct);
            floor!.Replace(layout with { Tables = [moved], Zones = [] }, new HashSet<Guid>(), Now);
            await write.ServiceProvider.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
        }

        using var read = factory.Services.CreateScope();
        var loaded = await read.ServiceProvider.GetRequiredService<IFloorRepository>()
            .FindAsync(tenantId, FloorLock.None, Ct);
        Assert.NotNull(loaded);
        Assert.Equal(2L, loaded.Version);
        Assert.Empty(loaded.Zones);
        var table = Assert.Single(loaded.Tables);
        Assert.Equal((moved.Id, 12m), (table.Id, table.X));
        Assert.Equal(2, loaded.Elements.Count);
    }
}
