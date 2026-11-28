using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-7: <c>allowedActions</c> en tareas y ajustes por HTTP: lo que el estado deja hacer, cruzado con el permiso de quien llama.</summary>
public sealed class AllowedActionsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATaskCarriesItsActionsForTheSupervisorAndNoneForAReader()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var (_, reader) = await SeedMemberAsync(factory, OperatorSubject, WmsPermissions.DocumentRead);
        var created = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination)], publish: false));

        var asManager = await GetAsync(s.Manager, created.Id);
        var asReader = await GetAsync(reader, created.Id);
        var page = await ReadAsync<TaskPageDto>(await s.Manager.GetAsync($"{TasksUrl()}?warehouseId={s.WarehouseId}", Ct));

        Assert.Equal(["publish", "assign", "changePriority", "cancel", "cancelLine"], asManager.AllowedActions);
        Assert.Empty(asReader.AllowedActions);
        Assert.Equal(asManager.AllowedActions, Assert.Single(page.Items).AllowedActions);
    }

    [Fact]
    public async Task AnAdjustmentCarriesItsActionsForTheApproverAndNoneForAReader()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (_, reader) = await SeedMemberAsync(factory, OperatorSubject, WmsPermissions.DocumentRead);
        var proposed = await AdjustmentTestSupport.ProposeAsync(
            s.Manager, AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, 3)]));

        var approved = await ReadAsync<AdjustmentDto>(
            await s.Manager.PostAsJsonAsync($"{WmsUrl()}/adjustments/{proposed.Id}/approve", new { version = proposed.Version }, Ct));
        var asReader = await ReadAsync<AdjustmentDto>(await reader.GetAsync($"{WmsUrl()}/adjustments/{proposed.Id}", Ct));

        Assert.Equal(["approve", "reject"], proposed.AllowedActions);
        Assert.Equal(["post", "reject"], approved.AllowedActions);
        Assert.Empty(asReader.AllowedActions);
    }
}
