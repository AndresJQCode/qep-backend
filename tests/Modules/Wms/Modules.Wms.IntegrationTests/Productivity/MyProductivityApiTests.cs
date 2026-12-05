using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Shifts.OperatorShiftApiTests;
using static Modules.Wms.IntegrationTests.Shifts.ShiftExtensionApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Productivity;

/// <summary>
/// Spec 2026-12-02 («Mi día») §9.2 contra el esquema real: <c>GET /warehouses/{warehouseId}/me/productivity</c>. Tareas reales por la API
/// (crear asignada, reclamar, confirmar) y disponibilidad por <c>PUT /me/availability</c>; el reloj del host se mueve
/// (<see cref="MovableClock"/>) y la zona es Bogotá (UTC−5). El martes es 2026-12-01. Host propio por prueba.
/// </summary>
public sealed class MyProductivityApiTests
{
    private const string ThirdOperatorSubject = "01900000-0000-7000-8000-000000000005";
    private const string FourthOperatorSubject = "01900000-0000-7000-8000-000000000007";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed record Floor(PostgreSqlContainer Database, QepApiFactory Factory, MovableClock Clock, LedgerSetup Setup, Guid Destination);

    /// <summary>Hora de Bogotá, como instante UTC: Npgsql sólo escribe <c>timestamptz</c> con offset 0, y el reloj real siempre lo da así.</summary>
    internal static DateTimeOffset Local(int month, int day, int hour, int minute) =>
        new DateTimeOffset(2026, month, day, hour, minute, 0, TimeSpan.FromHours(-5)).ToUniversalTime();

    private static string ProductivityUrl(Guid warehouseId, string? period = null, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/me/productivity" + (period is null ? string.Empty : $"?period={period}");

    /// <summary>Base, host con el reloj movible, bodega con 1000 unidades en A-01-02 y el destino B-01-01.</summary>
    internal static async Task<Floor> OpenFloorAsync(DateTimeOffset now, Action<IServiceCollection>? configureServices = null)
    {
        var clock = new MovableClock(now);
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.AddSingleton<IClock>(clock);
            configureServices?.Invoke(services);
        });
        var setup = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(setup);
        await PostAsync(
            factory,
            Batch(setup, Entry(setup, setup.Supplier, StockStatus.Available, setup.BinA, StockStatus.Available, 1000, occurredAt: now)));
        return new Floor(database, factory, clock, setup, destination);
    }

    /// <summary>Un movimiento nuevo de <paramref name="lines"/> líneas de una unidad, asignado a <paramref name="member"/> (reclamar por id
    /// sólo vale para lo que a uno le asignaron).</summary>
    internal static Task<TaskDto> CreateAssignedAsync(Floor f, Guid member, int lines = 1, Guid? warehouseId = null, Guid? from = null, Guid? to = null) =>
        CreateAsync(
            f.Setup.Manager,
            Body(
                f.Setup,
                [.. Enumerable.Range(0, lines).Select(_ => Line(f.Setup.VariantId, from ?? f.Setup.BinA, to ?? f.Destination, 1))],
                assignTo: member,
                warehouseId: warehouseId));

    /// <summary>
    /// <paramref name="worker"/> reclama a las <paramref name="claimAt"/> un movimiento nuevo y lo confirma entero a las
    /// <paramref name="doneAt"/>. Devuelve la tarea cerrada.
    /// </summary>
    internal static async Task<TaskDto> WorkAsync(
        Floor f,
        (Guid MemberId, HttpClient Client) worker,
        DateTimeOffset claimAt,
        DateTimeOffset doneAt,
        int lines = 1,
        Guid? warehouseId = null,
        Guid? from = null,
        Guid? to = null)
    {
        f.Clock.UtcNow = claimAt;
        var created = await CreateAssignedAsync(f, worker.MemberId, lines, warehouseId, from, to);
        var claimed = await ClaimAsync(worker.Client, created.Id);
        f.Clock.UtcNow = doneAt;
        var last = claimed;
        foreach (var line in claimed.Lines)
        {
            last = await ConfirmAsync(worker.Client, claimed, line, doneAt);
        }

        Assert.Equal("Done", last.Status);
        return last;
    }

    internal static async Task<TaskDto> ClaimAsync(HttpClient client, Guid taskId)
    {
        var response = await ActionRawAsync(client, taskId, "claim", new { deviceId = Device });
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return await ReadAsync<TaskDto>(response);
    }

    internal static async Task<TaskDto> ConfirmAsync(HttpClient client, TaskDto claimed, TaskLineDto line, DateTimeOffset at)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{claimed.Id}/lines/{line.Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = claimed.LeaseToken,
                fromLocationId = line.FromLocationId,
                toLocationId = line.ToLocationId,
                quantity = line.QuantityPlanned,
                occurredAt = at,
                deviceId = Device,
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request, Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return await ReadAsync<TaskDto>(response);
    }

    internal static async Task<MyProductivityDto> ReadProductivityAsync(HttpClient client, Guid warehouseId, string? period = null)
    {
        var response = await client.GetAsync(ProductivityUrl(warehouseId, period), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await ReadAsync<MyProductivityDto>(response);
    }

    [Fact]
    public async Task TodayCountsTheOperatorsOwnTasks()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);
        await PutAsync(me.Client, "Available", f.Setup.WarehouseId);

        var first = await WorkAsync(f, me, Local(12, 1, 8, 10), Local(12, 1, 8, 19), lines: 2);
        var second = await WorkAsync(f, me, Local(12, 1, 8, 30), Local(12, 1, 8, 40));
        f.Clock.UtcNow = Local(12, 1, 9, 0);

        var day = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId, "today");

        Assert.Equal(("Today", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1), "America/Bogota"), (day.Period, day.From, day.To, day.TimeZone));
        // 3 líneas en 19 min = 9,47 por hora; 19 min / 2 tareas = 9,5 → 10.
        Assert.Equal(new ProductivityFiguresDto(2, 9, 10), day.Mine);
        Assert.Null(day.WarehouseAverage);
        Assert.False(day.CompletedTruncated);
        Assert.Equal(
            [
                (second.Id, second.Number, "Move", 1, Local(12, 1, 8, 40), 600L),
                (first.Id, first.Number, "Move", 2, Local(12, 1, 8, 19), 540L),
            ],
            day.Completed.Select(item => (item.TaskId, item.Number, item.Type, item.LineCount, item.CompletedAt, item.DurationSeconds)));
    }

    [Fact]
    public async Task ANightShiftCrossingMidnightIsOneDay()
    {
        // Martes 22:00 en Bogotá: entra a la Noche (22:00–06:00), que es del martes.
        var f = await OpenFloorAsync(Local(12, 1, 22, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await ScheduleAsync(f.Setup.Manager, f.Setup.WarehouseId, "Noche", "22:00", "06:00");
        var me = await SeedOperatorAsync(f.Factory);
        await PutAsync(me.Client, "Available", f.Setup.WarehouseId);

        await WorkAsync(f, me, Local(12, 1, 23, 20), Local(12, 1, 23, 30));
        await WorkAsync(f, me, Local(12, 2, 1, 20), Local(12, 2, 1, 30));
        f.Clock.UtcNow = Local(12, 2, 2, 0);
        var during = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 2, 6, 5);
        await PutAsync(me.Client, "OffShift", f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 2, 6, 10);
        var after = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);

        foreach (var day in new[] { during, after })
        {
            Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1)), (day.From, day.To));
            Assert.Equal(2, day.Mine.TasksCompleted);
        }
    }

    [Fact]
    public async Task WithoutAShiftTheDayIsTheLocalDate()
    {
        var f = await OpenFloorAsync(Local(12, 1, 23, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);

        await WorkAsync(f, me, Local(12, 1, 23, 40), Local(12, 1, 23, 50));
        var wednesday = await WorkAsync(f, me, Local(12, 2, 0, 5), Local(12, 2, 0, 10));
        f.Clock.UtcNow = Local(12, 2, 0, 15);

        var today = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);
        var week = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId, "week");

        Assert.Equal((new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 2)), (today.From, today.To));
        Assert.Equal(wednesday.Id, Assert.Single(today.Completed).TaskId);
        Assert.Equal(2, week.Mine.TasksCompleted);
    }

    [Fact]
    public async Task ThePauseIsDiscountedFromTheTaskInHand()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);
        await PutAsync(me.Client, "Available", f.Setup.WarehouseId);
        var created = await CreateAssignedAsync(f, me.MemberId);
        var claimed = await ClaimAsync(me.Client, created.Id);

        // Pausa 10:02–10:12 con la tarea en la mano; la confirma a las 10:14.
        f.Clock.UtcNow = Local(12, 1, 10, 2);
        await PutAsync(me.Client, "Paused", f.Setup.WarehouseId, "Meal");
        f.Clock.UtcNow = Local(12, 1, 10, 12);
        await PutAsync(me.Client, "Available", f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 1, 10, 14);
        await ConfirmAsync(me.Client, claimed, claimed.Lines[0], Local(12, 1, 10, 14));

        var day = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);

        Assert.Equal(4 * 60L, Assert.Single(day.Completed).DurationSeconds);
        Assert.Equal(4, day.Mine.AvgTaskMinutes);
    }

    [Fact]
    public async Task ATaskInAnotherWarehouseDoesNotCount()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var other = await CreateWarehouseAsync(f.Setup.Manager, "MED");
        var supplier = (await ListLocationsAsync(f.Setup.Manager, other.Id)).Single(location => location.Code == LocationCodes.Supplier).Id;
        var bin = (await CreateBinAsync(f.Setup.Manager, other.Id, "A", "A-01-02")).Id;
        var destination = (await CreateBinAsync(f.Setup.Manager, other.Id, "B", "B-01-01")).Id;
        await PostAsync(
            f.Factory,
            Batch(f.Setup, Entry(f.Setup, supplier, StockStatus.Available, bin, StockStatus.Available, 10, occurredAt: f.Clock.UtcNow)));
        var me = await SeedOperatorAsync(f.Factory);

        var elsewhere = await WorkAsync(f, me, Local(12, 1, 10, 10), Local(12, 1, 10, 20), warehouseId: other.Id, from: bin, to: destination);
        f.Clock.UtcNow = Local(12, 1, 10, 30);

        Assert.Empty((await ReadProductivityAsync(me.Client, f.Setup.WarehouseId)).Completed);
        Assert.Equal(elsewhere.Id, Assert.Single((await ReadProductivityAsync(me.Client, other.Id)).Completed).TaskId);
    }

    [Fact]
    public async Task AnotherOperatorsTasksAreNotMine()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);
        var second = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        var third = await SeedOperatorAsync(f.Factory, ThirdOperatorSubject);
        var fourth = await SeedOperatorAsync(f.Factory, FourthOperatorSubject);

        var mine = await WorkAsync(f, me, Local(12, 1, 10, 0), Local(12, 1, 10, 10));
        await WorkAsync(f, second, Local(12, 1, 10, 20), Local(12, 1, 10, 30));
        await WorkAsync(f, second, Local(12, 1, 10, 40), Local(12, 1, 10, 50));
        await WorkAsync(f, third, Local(12, 1, 11, 0), Local(12, 1, 11, 10));
        await WorkAsync(f, fourth, Local(12, 1, 11, 20), Local(12, 1, 11, 30));
        f.Clock.UtcNow = Local(12, 1, 11, 40);

        var day = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);

        // Mis cifras no se redondean a 5: 1 línea en 10 min = 6 por hora.
        Assert.Equal(new ProductivityFiguresDto(1, 6, 10), day.Mine);
        Assert.Equal(mine.Id, Assert.Single(day.Completed).TaskId);
        // 5 tareas / 4 personas = 1,25 → 0; 5 líneas en 50 min = 6 por hora → 5; 10 min por tarea → 10 (múltiplos de 5, D-6).
        Assert.Equal(new ProductivityFiguresDto(0, 5, 10), day.WarehouseAverage);
    }

    [Fact]
    public async Task TheAverageNeedsThreePeopleBesidesMe()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);
        var second = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        var third = await SeedOperatorAsync(f.Factory, ThirdOperatorSubject);
        var fourth = await SeedOperatorAsync(f.Factory, FourthOperatorSubject);

        await WorkAsync(f, me, Local(12, 1, 10, 0), Local(12, 1, 10, 10));
        await WorkAsync(f, second, Local(12, 1, 10, 20), Local(12, 1, 10, 50));
        await WorkAsync(f, third, Local(12, 1, 11, 0), Local(12, 1, 11, 20));
        f.Clock.UtcNow = Local(12, 1, 11, 25);
        var withThree = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);
        await WorkAsync(f, fourth, Local(12, 1, 11, 30), Local(12, 1, 11, 45));
        f.Clock.UtcNow = Local(12, 1, 12, 0);
        var withFour = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);

        Assert.Null(withThree.WarehouseAverage);
        // 4 tareas / 4 personas = 1 → 0; 4 líneas en 75 min = 3,2 por hora → 5; 75 min / 4 tareas = 18,75 → 20.
        Assert.Equal(new ProductivityFiguresDto(0, 5, 20), withFour.WarehouseAverage);
    }

    [Fact]
    public async Task ASupervisorCloseIsNotCredited()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);
        var created = await CreateAssignedAsync(f, me.MemberId, lines: 2);
        var claimed = await ClaimAsync(me.Client, created.Id);
        f.Clock.UtcNow = Local(12, 1, 10, 5);
        var confirmed = await ConfirmAsync(me.Client, claimed, claimed.Lines[0], Local(12, 1, 10, 5));

        // El supervisor cancela la última línea: la tarea cierra Done con el Completed firmado por él.
        f.Clock.UtcNow = Local(12, 1, 10, 10);
        var closed = await ActionAsync(
            f.Setup.Manager, created.Id, $"lines/{claimed.Lines[1].Id}/cancel", new { reason = "Ya no hace falta", version = confirmed.Version });
        f.Clock.UtcNow = Local(12, 1, 10, 30);

        Assert.Equal("Done", closed.Status);
        Assert.Empty((await ReadProductivityAsync(me.Client, f.Setup.WarehouseId)).Completed);
        Assert.Empty((await ReadProductivityAsync(f.Setup.Manager, f.Setup.WarehouseId)).Completed);
    }

    [Fact]
    public async Task WeekRunsFromMondayToToday()
    {
        var f = await OpenFloorAsync(Local(11, 29, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);

        await WorkAsync(f, me, Local(11, 29, 10, 0), Local(11, 29, 10, 10));
        var monday = await WorkAsync(f, me, Local(11, 30, 10, 0), Local(11, 30, 10, 10));
        var tuesday = await WorkAsync(f, me, Local(12, 1, 10, 0), Local(12, 1, 10, 10));
        f.Clock.UtcNow = Local(12, 1, 11, 0);

        var week = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId, "week");

        Assert.Equal(("Week", new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 1)), (week.Period, week.From, week.To));
        Assert.Equal([tuesday.Id, monday.Id], week.Completed.Select(item => item.TaskId));
    }

    [Fact]
    public async Task AForeignTenantIsForbidden()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);

        var response = await me.Client.GetAsync(ProductivityUrl(f.Setup.WarehouseId, tenantId: OtherTenantId), Ct);

        Assert.Equal((HttpStatusCode.Forbidden, "authorization.denied"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task AForeignWarehouseIsForbidden()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await SeedTenantAsync(f.Factory, OtherTenantId);
        await SeedCallerMembershipAsync(f.Factory, OtherTenantId, OtherSubjectId);
        var foreignManager = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var foreign = await CreateWarehouseAsync(foreignManager, "OTR", OtherTenantId);
        var me = await SeedOperatorAsync(f.Factory);

        var ofOtherTenant = await me.Client.GetAsync(ProductivityUrl(foreign.Id), Ct);
        var missing = await me.Client.GetAsync(ProductivityUrl(Guid.NewGuid()), Ct);

        Assert.Equal((HttpStatusCode.Forbidden, "authorization.denied"), (ofOtherTenant.StatusCode, await CodeOfAsync(ofOtherTenant)));
        Assert.Equal((HttpStatusCode.Forbidden, "authorization.denied"), (missing.StatusCode, await CodeOfAsync(missing)));
    }

    [Fact]
    public async Task WithoutATaskTypePermissionIsForbidden()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var (_, reader) = await SeedMemberAsync(f.Factory, OperatorSubject, WmsPermissions.DocumentRead);

        var response = await reader.GetAsync(ProductivityUrl(f.Setup.WarehouseId), Ct);

        Assert.Equal((HttpStatusCode.Forbidden, "authorization.denied"), (response.StatusCode, await CodeOfAsync(response)));
    }

    [Fact]
    public async Task AnUnknownPeriodIs422()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);

        var bad = await me.Client.GetAsync(ProductivityUrl(f.Setup.WarehouseId, "month"), Ct);
        var absent = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId);
        var upper = await ReadProductivityAsync(me.Client, f.Setup.WarehouseId, "WEEK");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (bad.StatusCode, await CodeOfAsync(bad)));
        Assert.Equal(["period"], await ErrorKeysAsync(bad));
        Assert.Equal(("Today", "Week"), (absent.Period, upper.Period));
        Assert.Equal((new ProductivityFiguresDto(0, 0, 0), 0, false), (absent.Mine, absent.Completed.Count, absent.CompletedTruncated));
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // §5.3: el estado heredado de todas las personas sale en una sola consulta, no una por persona; y es el último cambio de cada una.
    [Fact]
    public async Task TheInheritedAvailabilityIsOneQueryForEveryone()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var me = await SeedOperatorAsync(f.Factory);
        var second = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        var third = await SeedOperatorAsync(f.Factory, ThirdOperatorSubject);
        foreach (var person in new[] { me, second, third })
        {
            f.Clock.UtcNow = Local(12, 1, 8, 0);
            await PutAsync(person.Client, "Available", f.Setup.WarehouseId);
            f.Clock.UtcNow = Local(12, 1, 9, 0);
            await PutAsync(person.Client, "Paused", f.Setup.WarehouseId, "Meal");
        }

        f.Clock.UtcNow = Local(12, 1, 9, 30);
        await PutAsync(me.Client, "Available", f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 1, 10, 5);
        await PutAsync(second.Client, "Available", f.Setup.WarehouseId);

        var counter = new CommandCounter();
        var options = new DbContextOptionsBuilder<WmsDbContext>().UseNpgsql(f.Database.GetConnectionString()).AddInterceptors(counter).Options;
        await using var dbContext = new WmsDbContext(options);

        var changes = await new ProductivityReadQueries(dbContext).ListAvailabilityChangesAsync(
            f.Setup.TenantId, [me.MemberId, second.MemberId, third.MemberId], Local(12, 1, 10, 0), Local(12, 1, 11, 0), Ct);

        Assert.Equal(2, counter.Texts.Count(text => text.Contains("operator_availability_events", StringComparison.Ordinal)));
        Assert.Equal(
            new HashSet<(Guid, DateTimeOffset, OperatorAvailabilityState)>
            {
                (me.MemberId, Local(12, 1, 9, 30), OperatorAvailabilityState.Available),
                (second.MemberId, Local(12, 1, 9, 0), OperatorAvailabilityState.Paused),
                (second.MemberId, Local(12, 1, 10, 5), OperatorAvailabilityState.Available),
                (third.MemberId, Local(12, 1, 9, 0), OperatorAvailabilityState.Paused),
            },
            changes.Select(change => (change.MemberId, change.OccurredAt, change.State)).ToHashSet());
    }

    // §7: «las cerradas de una bodega entre dos fechas» no recorre todas las tareas Done (que crecen para siempre).
    [Fact]
    public async Task TheCompletedIndexExists()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var definition = await ScalarAsync<string>(
            database, "SELECT coalesce(max(indexdef), '') FROM pg_indexes WHERE schemaname = 'wms' AND indexname = 'IX_tasks_completed'");

        Assert.Contains("(tenant_id, warehouse_id, completed_at)", definition, StringComparison.Ordinal);
        Assert.Contains("WHERE ((status)::text = 'Done'::text)", definition, StringComparison.Ordinal);
    }
}
