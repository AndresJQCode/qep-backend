using System.Net;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Un <c>warehouseId</c> que no es una bodega del tenant (o no existe) es 403 <c>authorization.denied</c> en las lecturas de
/// tareas y novedades, nunca una página vacía.</summary>
public sealed class TaskWarehouseFilterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task AssertForbiddenAsync(string path)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }

    [Fact]
    public Task ListingTasksOfAForeignWarehouseIsForbidden() =>
        AssertForbiddenAsync($"{TasksUrl()}?warehouseId={Guid.NewGuid()}");

    [Fact]
    public Task MyTasksInAForeignWarehouseIsForbidden() =>
        AssertForbiddenAsync($"{TasksUrl()}/mine?warehouseId={Guid.NewGuid()}");

    [Fact]
    public Task AssigneesOfAForeignWarehouseIsForbidden() =>
        AssertForbiddenAsync($"{TasksUrl()}/assignees?warehouseId={Guid.NewGuid()}&type=Move");

    [Fact]
    public Task ListingIncidentsOfAForeignWarehouseIsForbidden() =>
        AssertForbiddenAsync($"{WmsUrl()}/incidents?warehouseId={Guid.NewGuid()}");
}