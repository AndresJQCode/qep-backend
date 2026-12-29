using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>Spec 2026-11-30 D-8 (R5) contra el esquema real: con <c>Wms:Availability:NextRequiresAvailable</c> prendido, «Siguiente tarea»
/// exige estar <c>Available</c> y responde 422 <c>wms.availability.not_available</c>; apagado (el default), todo sigue como antes.</summary>
public sealed class NextRequiresAvailableApiTests
{
    private static void RequireAvailable(IServiceCollection services) =>
        services.AddSingleton(new WmsAvailabilityOptions { NextRequiresAvailable = true });

    private static async Task<(LedgerSetup Setup, TaskDto Task, HttpClient Client)> ArrangeAsync(
        TestDatabase database, QepApiFactory factory)
    {
        var s = await WmsLedgerSeeding.ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        var task = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        var (_, client) = await SeedOperatorAsync(factory);
        return (s, task, client);
    }

    // Host propio: cambia servicios del contenedor.
    [Fact]
    public async Task NextWhilePausedIs422()
    {
        var (database, factory) = await OpenAsync(configureServices: RequireAvailable);
        await using var _ = database;
        using var __ = factory;
        var (s, _, client) = await ArrangeAsync(database, factory);
        await PutAsync(client, "Available", s.WarehouseId);
        await PutAsync(client, "Paused", s.WarehouseId, "Meal");

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, next.StatusCode);
        Assert.Contains("wms.availability.not_available", await BodyAsync(next), StringComparison.Ordinal);
    }

    // Host propio: cambia servicios del contenedor.
    [Fact]
    public async Task NextWithoutShiftIs422()
    {
        var (database, factory) = await OpenAsync(configureServices: RequireAvailable);
        await using var _ = database;
        using var __ = factory;
        var (s, _, client) = await ArrangeAsync(database, factory);

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, next.StatusCode);
    }

    // Host propio: cambia servicios del contenedor.
    [Fact]
    public async Task NextWhileAvailableBehavesAsToday()
    {
        var (database, factory) = await OpenAsync(configureServices: RequireAvailable);
        await using var _ = database;
        using var __ = factory;
        var (s, task, client) = await ArrangeAsync(database, factory);
        await PutAsync(client, "Available", s.WarehouseId);

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(task.Id, (await ReadAsync<TaskDto>(next)).Id);
    }

    [Fact]
    public async Task WithTheSwitchOffNextIgnoresTheAvailability()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (s, task, client) = await ArrangeAsync(database, factory);

        var next = await NextRawAsync(client, s.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(task.Id, (await ReadAsync<TaskDto>(next)).Id);
    }
}
