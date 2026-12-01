using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Npgsql;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>Spec 2026-11-30 §4.5 (migración <c>AddOperatorAvailability</c>): lo que la base frena sola y lo que el repositorio lee. Host
/// propio por prueba: algunas quitan un <c>CHECK</c> (DDL) para simular una fila de un pod más nuevo.</summary>
public sealed class OperatorAvailabilityPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Tenant = Guid.Parse(TenantId);

    [Fact]
    public async Task ThePauseCheckRejectsAPauseWithoutAReasonAndAReasonWithoutAPause()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var withoutReason = await Assert.ThrowsAsync<PostgresException>(() => InsertRowAsync(database, "Paused", null, null));
        var withoutPause = await Assert.ThrowsAsync<PostgresException>(() => InsertRowAsync(database, "Available", "Meal", null));

        Assert.Equal("CK_operator_availability_pause", withoutReason.ConstraintName);
        Assert.Equal("CK_operator_availability_pause", withoutPause.ConstraintName);
    }

    [Fact]
    public async Task TheWarehouseForeignKeyRejectsAnUnknownWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertRowAsync(database, "Available", null, Guid.NewGuid()));

        Assert.Equal("FK_operator_availability_warehouse", error.ConstraintName);
    }

    // Revisión M-1: el resumen del turno cuenta los Completed de un miembro con un índice parcial, no recorriendo task_events.
    [Fact]
    public async Task TheCompletedTasksOfAMemberHaveAPartialIndex()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var definition = await ScalarAsync<string>(
            database,
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'wms' AND indexname = 'IX_task_events_member_completed'");

        Assert.Contains("(tenant_id, member_id, recorded_at)", definition, StringComparison.Ordinal);
        Assert.Contains("WHERE ((kind)::text = 'Completed'::text)", definition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownStateIsSkippedOnRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        // Un pod más nuevo con un estado que este build no conoce: sin el CHECK, como la base de ese pod.
        await ExecuteAsync(database, "ALTER TABLE wms.operator_availability DROP CONSTRAINT \"CK_operator_availability_state\"");
        var member = Guid.CreateVersion7();
        await InsertRowAsync(database, "OnBreakRoom", null, warehouse.Id, member);

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOperatorAvailabilityRepository>();

        Assert.Null(await repository.FindAsync(Tenant, member, Ct));
        Assert.Empty(await repository.ListOfWarehouseAsync(Tenant, warehouse.Id, Ct));
        Assert.Empty(await repository.FindManyAsync(Tenant, [member], Ct));
    }

    [Fact]
    public async Task CompletedTasksAreCountedForTheMemberInsideTheWindowOnly()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        var task = NewMove(s, s.BinA, destination);
        await SaveAsync(factory, task);
        var member = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await InsertTaskEventAsync(database, task.Id, "Completed", member, now.AddMinutes(-30));
        await InsertTaskEventAsync(database, task.Id, "Completed", member, now.AddHours(-5));
        await InsertTaskEventAsync(database, task.Id, "Completed", other, now.AddMinutes(-10));
        await InsertTaskEventAsync(database, task.Id, "Claimed", member, now.AddMinutes(-20));

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOperatorAvailabilityRepository>();

        Assert.Equal(1, await repository.CountCompletedTasksAsync(Tenant, member, now.AddHours(-1), now, Ct));
    }

    [Fact]
    public async Task TheHistoryIsReadInOrderForTheShift()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var member = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;

        await using (var write = factory.Services.CreateAsyncScope())
        {
            var repository = write.ServiceProvider.GetRequiredService<IOperatorAvailabilityRepository>();
            var row = OperatorAvailability.Create(Tenant, member, now.AddHours(-3));
            repository.Add(row);
            // Fuera de la ventana pedida: no viene.
            repository.AddEvent(row.Change(OperatorAvailabilityState.Available, null, warehouse.Id, "zebra-01", AvailabilitySource.Operator, now.AddHours(-3))!);
            repository.AddEvent(row.Change(OperatorAvailabilityState.Paused, PauseReason.Meal, warehouse.Id, "zebra-01", AvailabilitySource.Operator, now.AddMinutes(-50))!);
            repository.AddEvent(row.Change(OperatorAvailabilityState.Available, null, warehouse.Id, "zebra-01", AvailabilitySource.Operator, now.AddMinutes(-20))!);
            await write.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var changes = await scope.ServiceProvider.GetRequiredService<IOperatorAvailabilityRepository>()
            .ListChangesAsync(Tenant, member, now.AddHours(-1), now, Ct);

        Assert.Equal([OperatorAvailabilityState.Paused, OperatorAvailabilityState.Available], changes.Select(change => change.State));
        Assert.True(changes[0].OccurredAt < changes[1].OccurredAt);
    }

    private static Task<int> InsertRowAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database, string state, string? reason, Guid? warehouseId, Guid? member = null) =>
        ExecuteAsync(
            database,
            """
            INSERT INTO wms.operator_availability
                (tenant_id, member_id, state, pause_reason, warehouse_id, device_id, changed_at, shift_started_at, signal_seen_at, signal_lost_at, version)
            VALUES (@t, @m, @s, @r, @w, 'zebra-01', now(), now(), now(), NULL, 1)
            """,
            ("t", Tenant),
            ("m", member ?? Guid.CreateVersion7()),
            ("s", state),
            ("r", reason),
            ("w", warehouseId));

    private static Task<int> InsertTaskEventAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database, Guid taskId, string kind, Guid member, DateTimeOffset recordedAt) =>
        ExecuteAsync(
            database,
            """
            INSERT INTO wms.task_events (id, tenant_id, task_id, kind, member_id, occurred_at, recorded_at)
            VALUES (@id, @t, @task, @kind, @m, @at, @at)
            """,
            ("id", Guid.CreateVersion7()),
            ("t", Tenant),
            ("task", taskId),
            ("kind", kind),
            ("m", member),
            ("at", recordedAt));
}
