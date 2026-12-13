using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using Npgsql;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-21 §5.1 contra Postgres: el jsonb de las franjas ida y vuelta, los dos únicos traducidos por nombre de índice,
/// el <c>RESTRICT</c> de la asignación, el CHECK del país y la resolución asignación → predeterminado → siempre abierto de
/// <c>IBusinessHours</c>.</summary>
public sealed class BusinessHoursPersistenceTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyList<WeekdayHours> EveryDay(params TimeRange[] ranges) =>
        [.. Enumerable.Range(1, 7).Select(day => new WeekdayHours(day, ranges))];

    private static BusinessHoursSchedule NewSchedule(
        Guid tenantId, string name, IReadOnlyList<WeekdayHours>? weekly = null, IReadOnlyList<DateException>? exceptions = null) =>
        BusinessHoursSchedule.Create(Guid.CreateVersion7(), tenantId, name, weekly ?? EveryDay(), exceptions ?? [], null, Today, Now);

    private static async Task SaveAsync(QepApiFactory factory, params BusinessHoursSchedule[] schedules)
    {
        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>();
        foreach (var schedule in schedules)
        {
            repository.Add(schedule);
        }

        await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task WeeklyAndExceptionsRoundTripThroughJsonb()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var schedule = NewSchedule(
            tenantId,
            "Oficina",
            [
                new WeekdayHours(1, [new TimeRange(480, 720), new TimeRange(780, 1020), new TimeRange(1080, 1200)]),
                new WeekdayHours(2, []),
                new WeekdayHours(3, []),
                new WeekdayHours(4, []),
                new WeekdayHours(5, []),
                new WeekdayHours(6, [new TimeRange(540, 780)]),
                new WeekdayHours(7, []),
            ],
            [new DateException(new DateOnly(2026, 11, 2), []), new DateException(new DateOnly(2026, 12, 24), [new TimeRange(480, 720)])]);

        await SaveAsync(factory, schedule);

        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>().FindAsync(tenantId, schedule.Id, Ct);
        Assert.NotNull(loaded);
        Assert.Equal(schedule.Weekly.Count, loaded.Weekly.Count);
        for (var index = 0; index < schedule.Weekly.Count; index++)
        {
            Assert.Equal(schedule.Weekly[index].Day, loaded.Weekly[index].Day);
            Assert.Equal(schedule.Weekly[index].Ranges, loaded.Weekly[index].Ranges);
        }

        Assert.Equal(schedule.Exceptions.Count, loaded.Exceptions.Count);
        for (var index = 0; index < schedule.Exceptions.Count; index++)
        {
            Assert.Equal(schedule.Exceptions[index].Date, loaded.Exceptions[index].Date);
            Assert.Equal(schedule.Exceptions[index].Ranges, loaded.Exceptions[index].Ranges);
        }

        // La forma guardada es la del spec: claves en minúscula, fechas yyyy-MM-dd.
        Assert.Equal(
            "2026-11-02",
            await ScalarAsync<string>(connectionString, "SELECT exceptions -> 0 ->> 'date' FROM messaging.business_hours_schedules"));
        Assert.Equal(
            "480",
            await ScalarAsync<string>(connectionString, "SELECT weekly -> 0 -> 'ranges' -> 0 ->> 'from' FROM messaging.business_hours_schedules"));
    }

    [Fact]
    public async Task UpdatingARangeIsPersistedThroughJsonb()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var factory = FactoryFor(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var schedule = NewSchedule(
            tenantId,
            "Oficina",
            [.. EveryDay().Select(day => day.Day == 1 ? new WeekdayHours(1, [new TimeRange(480, 1080)]) : day)],
            [new DateException(new DateOnly(2026, 12, 24), [new TimeRange(480, 720)])]);
        await SaveAsync(factory, schedule);

        // Sólo la franja del lunes: un comparador por referencia no vería el cambio y no escribiría la fila.
        using (var scope = factory.Services.CreateScope())
        {
            var loaded = await scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>().FindAsync(tenantId, schedule.Id, Ct);
            Assert.NotNull(loaded);
            loaded.Update(
                loaded.Name,
                [.. loaded.Weekly.Select(day => day.Day == 1 ? new WeekdayHours(1, [new TimeRange(480, 1020)]) : day)],
                loaded.Exceptions,
                loaded.HolidayCountry,
                Today,
                Now.AddMinutes(1));
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        // Sólo las franjas de la excepción.
        using (var scope = factory.Services.CreateScope())
        {
            var loaded = await scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>().FindAsync(tenantId, schedule.Id, Ct);
            Assert.NotNull(loaded);
            Assert.Equal([new TimeRange(480, 1020)], loaded.Weekly.Single(day => day.Day == 1).Ranges);
            Assert.Equal(2, loaded.Version);
            loaded.Update(
                loaded.Name,
                loaded.Weekly,
                [new DateException(new DateOnly(2026, 12, 24), [new TimeRange(540, 600)])],
                loaded.HolidayCountry,
                Today,
                Now.AddMinutes(2));
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        using var reload = factory.Services.CreateScope();
        var final = await reload.ServiceProvider.GetRequiredService<IBusinessHoursRepository>().FindAsync(tenantId, schedule.Id, Ct);
        Assert.NotNull(final);
        Assert.Equal([new TimeRange(480, 1020)], final.Weekly.Single(day => day.Day == 1).Ranges);
        Assert.Equal([new TimeRange(540, 600)], final.Exceptions.Single().Ranges);
        Assert.Equal(3, final.Version);
    }

    [Fact]
    public async Task NameExistsIgnoresCaseAndIsScopedToTheTenant()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var factory = FactoryFor(database.GetConnectionString());
        var tenantA = Guid.CreateVersion7();
        await SaveAsync(factory, NewSchedule(tenantA, "Oficina"));

        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>();

        Assert.True(await repository.NameExistsAsync(tenantA, "OFICINA", Ct));
        Assert.False(await repository.NameExistsAsync(tenantA, "Bodega", Ct));
        Assert.False(await repository.NameExistsAsync(Guid.CreateVersion7(), "Oficina", Ct));
    }

    [Fact]
    public async Task TheNameIndexIgnoresCaseAndIsTranslatedByName()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var factory = FactoryFor(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        await SaveAsync(factory, NewSchedule(tenantId, "Oficina"));

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => SaveAsync(factory, NewSchedule(tenantId, "OFICINA")));
        await SaveAsync(factory, NewSchedule(Guid.CreateVersion7(), "OFICINA"));

        Assert.Equal(MessagingErrorCodes.BusinessHoursNameTaken, error.Code);
    }

    [Fact]
    public async Task TwoDefaultsAreADefaultConflict()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var first = NewSchedule(tenantId, "Uno");
        var second = NewSchedule(tenantId, "Dos");
        await SaveAsync(factory, first, second);
        await ExecuteAsync(connectionString, "UPDATE messaging.business_hours_schedules SET is_default = true WHERE id = @id", ("id", first.Id));

        // Por SQL: el índice parcial rechaza el segundo predeterminado del tenant.
        var postgres = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString, "UPDATE messaging.business_hours_schedules SET is_default = true WHERE id = @id", ("id", second.Id)));
        Assert.Equal("IX_business_hours_tenant_default", postgres.ConstraintName);

        // Por la unidad de trabajo: la misma violación sale como default_conflict.
        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>();
        var loaded = await repository.FindAsync(tenantId, second.Id, Ct);
        Assert.NotNull(loaded);
        loaded.MakeDefault(Now);
        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));
        Assert.Equal(MessagingErrorCodes.BusinessHoursDefaultConflict, error.Code);
    }

    [Fact]
    public async Task DeletingAnAssignedScheduleIsRestricted()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var schedule = NewSchedule(tenantId, "Oficina");
        await SaveAsync(factory, schedule);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_business_hours (connection_id, tenant_id, schedule_id, assigned_at) VALUES (@c, @t, @s, now())",
            ("c", Guid.CreateVersion7()), ("t", tenantId), ("s", schedule.Id));

        var postgres = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString, "DELETE FROM messaging.business_hours_schedules WHERE id = @id", ("id", schedule.Id)));

        Assert.Equal("FK_connection_business_hours_schedule", postgres.ConstraintName);
    }

    // Spec 2026-12-11 CA-1a: borrar por la unidad de trabajo un horario que ya tiene una asignación es el mismo rechazo que da el handler
    // (in_use, 422), no un 500 por la FK RESTRICT (23001).
    [Fact]
    public async Task DeletingAnAssignedScheduleThroughTheUnitOfWorkIsInUse()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var schedule = NewSchedule(tenantId, "Oficina");
        await SaveAsync(factory, schedule);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_business_hours (connection_id, tenant_id, schedule_id, assigned_at) VALUES (@c, @t, @s, now())",
            ("c", Guid.CreateVersion7()), ("t", tenantId), ("s", schedule.Id));

        using var scope = factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>();
        var loaded = await repository.FindAsync(tenantId, schedule.Id, Ct);
        Assert.NotNull(loaded);
        repository.Remove(loaded);
        var error = await Assert.ThrowsAsync<MessagingDomainException>(
            () => scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("messaging.business_hours.in_use", error.Code);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                connectionString, "SELECT count(*) FROM messaging.business_hours_schedules WHERE id = @id", ("id", schedule.Id)));
    }

    // Spec 2026-12-11 CA-1b: asignar una conexión a un horario que otro pedido ya borró es una versión vieja (412), no un 500 por la FK (23503).
    [Fact]
    public async Task AssigningAConnectionToADeletedScheduleIsAConcurrencyConflict()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var schedule = NewSchedule(tenantId, "Oficina");
        await SaveAsync(factory, schedule);
        await ExecuteAsync(connectionString, "DELETE FROM messaging.business_hours_schedules WHERE id = @id", ("id", schedule.Id));

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>()
            .AddAssignment(ConnectionBusinessHours.Create(Guid.CreateVersion7(), tenantId, schedule.Id, Now));
        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Contains("business hours", error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await ScalarAsync<long>(connectionString, "SELECT count(*) FROM messaging.connection_business_hours"));
    }

    // Spec 2026-12-11 CA-1c: se traduce por el nombre de la FK, no por el SqlState; el 23503 de otra FK (equipo borrado) conserva su mensaje.
    [Fact]
    public async Task AnotherForeignKeyIsNotTranslatedAsTheSchedule()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
        context.TeamMembers.Add(TeamMember.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), tenantId, Now));
        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct));

        Assert.Contains("team", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("business hours", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoAssignmentsOfTheSameConnectionAreAConcurrencyConflict()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenantId = Guid.CreateVersion7();
        var first = NewSchedule(tenantId, "Oficina");
        var second = NewSchedule(tenantId, "Soporte");
        await SaveAsync(factory, first, second);
        var connectionId = Guid.CreateVersion7();

        async Task AssignAsync(Guid scheduleId)
        {
            using var scope = factory.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>()
                .AddAssignment(ConnectionBusinessHours.Create(connectionId, tenantId, scheduleId, Now));
            await scope.ServiceProvider.GetRequiredService<IMessagingUnitOfWork>().SaveChangesAsync(Ct);
        }

        await AssignAsync(first.Id);
        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => AssignAsync(second.Id));

        Assert.Equal("concurrency.conflict", error.Code);
    }

    [Fact]
    public async Task TheHolidayCountryCheckRejectsOtherCountries()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var schedule = NewSchedule(Guid.CreateVersion7(), "Oficina");
        await SaveAsync(factory, schedule);

        var postgres = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString, "UPDATE messaging.business_hours_schedules SET holiday_country = 'US' WHERE id = @id", ("id", schedule.Id)));
        await ExecuteAsync(connectionString, "UPDATE messaging.business_hours_schedules SET holiday_country = 'CO' WHERE id = @id", ("id", schedule.Id));

        Assert.Equal("CK_business_hours_holiday_country", postgres.ConstraintName);
        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<IBusinessHoursRepository>().FindAsync(schedule.TenantId, schedule.Id, Ct);
        Assert.Equal(HolidayCountry.CO, loaded!.HolidayCountry);
    }

    [Fact]
    public async Task StatusesResolveAssignmentThenDefaultThenAlwaysOpen()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        // 2026-10-21 es miércoles; 12:00 UTC son las 07:00 en Bogotá.
        var clock = new TestClock { UtcNow = new DateTimeOffset(2026, 10, 21, 12, 0, 0, TimeSpan.Zero) };
        using var baseFactory = new QepApiFactory(connectionString);
        using var factory = baseFactory.WithTestClock(clock);
        var tenant = await RegisterTenantAsync(factory);
        var bare = await RegisterTenantAsync(factory);

        var closed = NewSchedule(tenant.TenantId, "Cerrado", EveryDay(new TimeRange(480, 1080)));
        var open = NewSchedule(tenant.TenantId, "Abierto", EveryDay(new TimeRange(360, 1080)));
        await SaveAsync(baseFactory, closed, open);
        await ExecuteAsync(connectionString, "UPDATE messaging.business_hours_schedules SET is_default = true WHERE id = @id", ("id", open.Id));
        var assigned = Guid.CreateVersion7();
        var unassigned = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            "INSERT INTO messaging.connection_business_hours (connection_id, tenant_id, schedule_id, assigned_at) VALUES (@c, @t, @s, now())",
            ("c", assigned), ("t", tenant.TenantId), ("s", closed.Id));

        using var scope = factory.Services.CreateScope();
        var hours = scope.ServiceProvider.GetRequiredService<IBusinessHours>();
        var statuses = await hours.GetStatusesAsync(tenant.TenantId, [assigned, unassigned], Ct);
        var single = await hours.GetStatusAsync(tenant.TenantId, assigned, Ct);
        var withoutDefault = await hours.GetStatusAsync(bare.TenantId, Guid.CreateVersion7(), Ct);

        // Un horario de otro tenant no se cuela: el tenant sin horarios atiende siempre aunque A tenga predeterminado.
        var crossTenant = await hours.GetStatusAsync(bare.TenantId, assigned, Ct);
        Assert.True(crossTenant.IsOpen);
        Assert.Null(crossTenant.ScheduleId);
        // 07:00 en Bogotá: la asignada abre a las 08:00 (13:00 UTC) y la predeterminada cierra a las 18:00 (23:00 UTC).
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 13, 0, 0, TimeSpan.Zero), statuses[assigned].NextChangeAt);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 23, 0, 0, TimeSpan.Zero), statuses[unassigned].NextChangeAt);
        Assert.Null(crossTenant.NextChangeAt);

        Assert.False(statuses[assigned].IsOpen);
        Assert.Equal(closed.Id, statuses[assigned].ScheduleId);
        Assert.Equal("Cerrado", statuses[assigned].ScheduleName);
        Assert.True(statuses[unassigned].IsOpen);
        Assert.Equal(open.Id, statuses[unassigned].ScheduleId);
        Assert.Equal(statuses[assigned], single);
        Assert.True(withoutDefault.IsOpen);
        Assert.Null(withoutDefault.ScheduleId);
        Assert.Null(withoutDefault.NextChangeAt);
    }
}
