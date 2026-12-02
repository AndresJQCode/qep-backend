using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Workers;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Shifts.OperatorShiftApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.6 y §7.4 (S3) contra el esquema real: <c>POST /me/shift/extensions</c> («Seguir trabajando»). La Mañana 06:00–14:00 del
/// martes 2026-12-01 en Bogotá termina a las 19:00Z, avisa a las 19:15Z y cierra a las 19:30Z (tolerancia 30). El reloj del host se mueve
/// entre el inicio y la extensión. Host propio por prueba.
/// </summary>
public sealed class ShiftExtensionApiTests
{
    private static readonly DateTimeOffset MorningEnds = new(2026, 12, 1, 19, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MorningWarns = new(2026, 12, 1, 19, 15, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MorningCloses = new(2026, 12, 1, 19, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class MovableClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    internal static string ExtensionsUrl(string tenantId = TenantId) => $"{WmsUrl(tenantId)}/me/shift/extensions";

    internal static Task<HttpResponseMessage> ExtendAsync(HttpClient client, DateTimeOffset? endsAt, string? deviceId = Device) =>
        client.PostAsJsonAsync(ExtensionsUrl(), new { endsAt, deviceId }, Ct);

    private static async Task<(PostgreSqlContainer Database, QepApiFactory Factory, MovableClock Clock)> OpenWithClockAsync(bool autoClose = false)
    {
        var clock = new MovableClock(Now);
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.AddSingleton<IClock>(clock);
            if (autoClose)
            {
                services.AddSingleton(new WmsShiftOptions { AutoCloseEnabled = true });
            }
        });
        return (database, factory, clock);
    }

    private static async Task<(Guid Member, HttpClient Client)> OnTheMorningShiftAsync(QepApiFactory factory)
    {
        var (warehouse, member, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Mañana", "06:00", "14:00");
        await PutAsync(client, "Available", warehouse);
        return (member, client);
    }

    private static Task<long> ExtensionsOfAsync(PostgreSqlContainer database, Guid member) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member));

    [Fact]
    public async Task ExtendMovesTheCloseAndRecordsWhoWhenHowMuch()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var (member, client) = await OnTheMorningShiftAsync(factory);
        var before = await ReadAsync<MyAvailabilityDto>(await client.GetAsync(MeUrl(), Ct));
        var at = MorningWarns.AddMinutes(2);
        clock.UtcNow = at;

        var response = await ExtendAsync(client, MorningEnds);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await ReadAsync<MyAvailabilityDto>(response);
        var newEnds = MorningEnds.AddHours(1);
        Assert.Equal((newEnds, newEnds.AddMinutes(30), newEnds.AddMinutes(15), 60), (me.Shift!.EndsAt!.Value, me.Shift.ClosesAt!.Value, me.Shift.WarnAt!.Value, me.Shift.ExtendedMinutes));
        Assert.Equal(before.Version + 1, me.Version);
        Assert.Equal(("Available", me.ChangedAt), (me.State, before.ChangedAt));

        var shiftId = me.Shift.Id!.Value;
        Assert.Equal(
            (MorningEnds.UtcDateTime, newEnds.UtcDateTime, 60),
            (await ScalarAsync<DateTime>(database, "SELECT scheduled_ends_at FROM wms.operator_shifts WHERE id = @id", ("id", shiftId)),
             await ScalarAsync<DateTime>(database, "SELECT ends_at FROM wms.operator_shifts WHERE id = @id", ("id", shiftId)),
             await ScalarAsync<int>(database, "SELECT extended_minutes FROM wms.operator_shifts WHERE id = @id", ("id", shiftId))));
        Assert.Equal(1L, await ExtensionsOfAsync(database, member));
        Assert.Equal(
            (shiftId, at.UtcDateTime, (short)60, MorningEnds.UtcDateTime, newEnds.UtcDateTime, Device),
            (await ScalarAsync<Guid>(database, "SELECT operator_shift_id FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member)),
             await ScalarAsync<DateTime>(database, "SELECT occurred_at FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member)),
             await ScalarAsync<short>(database, "SELECT minutes FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member)),
             await ScalarAsync<DateTime>(database, "SELECT previous_ends_at FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member)),
             await ScalarAsync<DateTime>(database, "SELECT new_ends_at FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member)),
             await ScalarAsync<string>(database, "SELECT device_id FROM wms.operator_shift_extensions WHERE member_id = @m", ("m", member))));
        // Sin evento de historial: extender no es un cambio de estado.
        Assert.Equal(
            1L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_availability_events WHERE member_id = @m", ("m", member)));
    }

    // Dos celulares, o un doble toque, con el mismo endsAt: se serializan por el candado del operario y el segundo encuentra el fin movido, así
    // que responde 200 con lo que hay, sin una segunda extensión.
    [Fact]
    public async Task DoubleTapExtendsOnce()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var (member, client) = await OnTheMorningShiftAsync(factory);
        clock.UtcNow = MorningWarns.AddMinutes(1);

        var responses = await Task.WhenAll(ExtendAsync(client, MorningEnds), ExtendAsync(client, MorningEnds, "zebra-02"));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1L, await ExtensionsOfAsync(database, member));
        foreach (var response in responses)
        {
            Assert.Equal(MorningEnds.AddHours(1), (await ReadAsync<MyAvailabilityDto>(response)).Shift!.EndsAt);
        }
    }

    [Fact]
    public async Task ExtendAfterTheCloseIs422()
    {
        var (database, factory, clock) = await OpenWithClockAsync(autoClose: true);
        await using var _ = database;
        using var __ = factory;
        var (member, client) = await OnTheMorningShiftAsync(factory);
        await factory.Services.GetServices<IHostedService>().OfType<OperatorSignalSweeper>().Single().RunOnceAsync(MorningCloses, Ct);
        clock.UtcNow = MorningCloses.AddMinutes(1);

        var response = await ExtendAsync(client, MorningEnds);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.shift.not_open", await CodeOfAsync(response));
        Assert.Equal(0L, await ExtensionsOfAsync(database, member));
    }

    // Antes del aviso es 422 con su código (un toque accidental no regala horas) y sin endsAt es validation.failed con el campo.
    [Fact]
    public async Task ExtendBeforeTheWarningOrWithoutEndsAtIs422()
    {
        var (database, factory, clock) = await OpenWithClockAsync();
        await using var _ = database;
        using var __ = factory;
        var (member, client) = await OnTheMorningShiftAsync(factory);
        clock.UtcNow = MorningWarns.AddMinutes(-1);

        var early = await ExtendAsync(client, MorningEnds);
        var empty = await ExtendAsync(client, null, " ");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.shift.extension_not_due"), (early.StatusCode, await CodeOfAsync(early)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (empty.StatusCode, await CodeOfAsync(empty)));
        using var problem = JsonDocument.Parse(await BodyAsync(empty));
        Assert.Equal(
            ["deviceId", "endsAt"],
            problem.RootElement.GetProperty("errors").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(0L, await ExtensionsOfAsync(database, member));
    }

    // Spec §5.3 paso 2 y §5.4: el barrido listó el turno vencido, el operario extendió antes de que el cierre tomara su candado, y la
    // revalidación con el ends_at de ahora lo saca: el turno sigue abierto y el operario sigue en turno.
    [Fact]
    public async Task ExtensionBetweenListAndLockWins()
    {
        var (database, factory, clock) = await OpenWithClockAsync(autoClose: true);
        await using var _ = database;
        using var __ = factory;
        var (member, client) = await OnTheMorningShiftAsync(factory);

        IReadOnlyList<DueOperatorShift> due;
        using (var scope = factory.Services.CreateScope())
        {
            due = await scope.ServiceProvider.GetRequiredService<IOperatorShiftRepository>().ListDueAsync(MorningCloses, 10, Ct);
        }

        clock.UtcNow = MorningWarns.AddMinutes(5);
        Assert.Equal(HttpStatusCode.OK, (await ExtendAsync(client, MorningEnds)).StatusCode);

        bool closed;
        using (var scope = factory.Services.CreateScope())
        {
            closed = await scope.ServiceProvider.GetRequiredService<ShiftCloser>().CloseAsync(Assert.Single(due), MorningCloses, Ct);
        }

        Assert.False(closed);
        Assert.Equal(1L, await OpenShiftsAsync(database, member));
        Assert.Equal("Available", await ScalarAsync<string>(database, "SELECT state FROM wms.operator_availability WHERE member_id = @m", ("m", member)));
    }
}
