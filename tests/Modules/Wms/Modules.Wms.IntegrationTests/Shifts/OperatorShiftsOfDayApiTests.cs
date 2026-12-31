using System.Net;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Shifts.OperatorShiftApiTests;
using static Modules.Wms.IntegrationTests.Shifts.ShiftExtensionApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §7.5 (S3) contra el esquema real: <c>GET /warehouses/{id}/operator-shifts?day=</c>, la lista de turnos del supervisor. Los
/// turnos pertenecen al día en que empiezan (decisión 3). Bogotá; el reloj del host se mueve. Host propio por prueba.
/// </summary>
public sealed class OperatorShiftsOfDayApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string DayUrl(Guid warehouseId, string? day) =>
        $"{WmsUrl()}/warehouses/{warehouseId}/operator-shifts" + (day is null ? string.Empty : $"?day={day}");

    // Host propio: cambia servicios del contenedor.
    // La Noche 22:00–06:00 del martes: quien entra el miércoles a la 01:30 pertenece al martes y su extensión sale con el turno; quien entra el
    // miércoles a las 07:00 (fuera de horario) pertenece al miércoles, que es también el hoy sin day.
    [Fact]
    public async Task DayListGroupsByTheDayTheShiftStarted()
    {
        // Miércoles 2026-12-02 01:30 en Bogotá.
        var clock = new MovableClock(new DateTimeOffset(2026, 12, 2, 6, 30, 0, TimeSpan.Zero));
        var (database, factory) = await OpenAsync(configureServices: services => services.AddSingleton<IClock>(clock));
        await using var _ = database;
        using var __ = factory;
        var (warehouse, night, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Noche", "22:00", "06:00");
        await PutAsync(client, "Available", warehouse);
        // Termina el miércoles 06:00 (11:00Z), avisa a las 11:15Z.
        clock.UtcNow = new DateTimeOffset(2026, 12, 2, 11, 20, 0, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.OK, (await ExtendAsync(client, new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero))).StatusCode);
        // Miércoles 07:00 en Bogotá.
        clock.UtcNow = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var (morning, second) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        await PutAsync(second, "Available", warehouse);

        var tuesday = await ReadAsync<OperatorShiftsOfDayDto>(await manager.GetAsync(DayUrl(warehouse, "2026-12-01"), Ct));
        var wednesday = await ReadAsync<OperatorShiftsOfDayDto>(await manager.GetAsync(DayUrl(warehouse, "2026-12-02"), Ct));
        var today = await ReadAsync<OperatorShiftsOfDayDto>(await manager.GetAsync(DayUrl(warehouse, null), Ct));

        Assert.Equal((new DateOnly(2026, 12, 1), "America/Bogota"), (tuesday.Day, tuesday.TimeZone));
        var nightShift = Assert.Single(tuesday.Items);
        Assert.Equal((night, "Noche", false), (nightShift.MemberId, nightShift.ShiftName, nightShift.OutOfSchedule));
        Assert.Equal(
            (new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero)),
            (nightShift.ScheduledEndsAt, nightShift.EndsAt));
        var extension = Assert.Single(nightShift.Extensions);
        Assert.Equal(
            (new DateTimeOffset(2026, 12, 2, 11, 20, 0, TimeSpan.Zero), 60, nightShift.ScheduledEndsAt, nightShift.EndsAt),
            (extension.OccurredAt, extension.Minutes, extension.PreviousEndsAt, extension.NewEndsAt));

        var morningShift = Assert.Single(wednesday.Items);
        Assert.Equal((morning, (string?)null, true), (morningShift.MemberId, morningShift.ShiftName, morningShift.OutOfSchedule));
        Assert.Empty(morningShift.Extensions);
        Assert.Equal((new DateOnly(2026, 12, 2), morningShift.Id), (today.Day, Assert.Single(today.Items).Id));

        var bad = await manager.GetAsync(DayUrl(warehouse, "02-12-2026"), Ct);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (bad.StatusCode, await CodeOfAsync(bad)));
        using var problem = JsonDocument.Parse(await BodyAsync(bad));
        Assert.Equal(["day"], problem.RootElement.GetProperty("errors").EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task ForeignWarehouseIs403AndTheOperatorCannotReadIt()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, client, manager) = await ArrangeAsync(factory);

        var foreign = await manager.GetAsync(DayUrl(Guid.NewGuid(), null), Ct);
        var byOperator = await client.GetAsync(DayUrl(warehouse, null), Ct);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (foreign.StatusCode, byOperator.StatusCode));
    }
}
