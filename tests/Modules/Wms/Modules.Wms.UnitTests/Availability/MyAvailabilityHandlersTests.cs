using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.1: <c>GET</c> y <c>PUT /me/availability</c> con dobles en memoria. Lo que depende de la base (la migración,
/// la transacción real, el hub) lo prueban las de integración.</summary>
public sealed class MyAvailabilityHandlersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutARowTheMemberIsOffShiftWithVersionZero()
    {
        var world = new AvailabilityWorld();

        var dto = await world.GetHandler().HandleAsync(new GetMyAvailabilityQuery(TaskWorld.Tenant), Ct);

        Assert.Equal("OffShift", dto.State);
        Assert.Equal("OffShift", dto.Status);
        Assert.Null(dto.PauseReason);
        Assert.Null(dto.WarehouseId);
        Assert.Null(dto.ChangedAt);
        Assert.Null(dto.ShiftStartedAt);
        Assert.Equal(0, dto.Version);
        Assert.Null(dto.Shift);
    }

    [Fact]
    public async Task StartingTheShiftCreatesTheRowRecordsTheHistoryAndTakesTheOperatorLockFirst()
    {
        var world = new AvailabilityWorld();

        var dto = await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        Assert.Equal("Available", dto.State);
        Assert.Equal("Available", dto.Status);
        Assert.Equal(world.WarehouseId, dto.WarehouseId);
        Assert.Equal(1, dto.Version);
        Assert.Equal(TaskWorld.Start, dto.ShiftStartedAt);
        var entry = Assert.Single(world.History);
        Assert.Equal(TaskWorld.Device, entry.DeviceId);
        Assert.Equal(AvailabilitySource.Operator, entry.Source);
        // Desde la tarjeta de turnos (spec 2026-12-01 §4.6) iniciar turno también abre el turno, bajo los mismos candados y después de la fila.
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-open-shift", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    // Spec 2026-11-30 §5.4 (R4): quien pausa o sale suelta en el acto su oferta automática, bajo su candado y después el de la tarea; la
    // asignación de un supervisor (sin plazo) no se toca.
    [Fact]
    public async Task PausingReleasesAPendingOfferButNotASupervisorAssignment()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        var offered = world.Tasks.AddTask();
        offered.OfferTo(TaskWorld.Member, TaskWorld.Start);
        var assigned = world.Tasks.AddTask(assignTo: TaskWorld.Member);
        world.Tasks.Log.Clear();

        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);

        Assert.Equal((WarehouseTaskStatus.Ready, (Guid?)null, (DateTimeOffset?)null), (offered.Status, offered.AssignedMemberId, offered.OfferExpiresAt));
        var released = offered.Events[^1];
        Assert.Equal((TaskEventKind.Unassigned, (Guid?)TaskWorld.Member, AutoAssignmentPolicy.OfferReleased), (released.Kind, released.MemberId, released.Detail));
        Assert.Equal((WarehouseTaskStatus.Assigned, (Guid?)TaskWorld.Member), (assigned.Status, assigned.AssignedMemberId));
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-task", "load-task", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    [Fact]
    public async Task StayingAvailableKeepsTheOffer()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        var offered = world.Tasks.AddTask();
        offered.OfferTo(TaskWorld.Member, TaskWorld.Start);

        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        Assert.Equal((WarehouseTaskStatus.Assigned, (Guid?)TaskWorld.Member), (offered.Status, offered.AssignedMemberId));
    }

    [Fact]
    public async Task RepeatingTheSameStateIsTwoHundredWithoutWritingOrBumping()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Log.Clear();

        var dto = await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        Assert.Equal(1, dto.Version);
        Assert.Single(world.History);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Fact]
    public async Task LeavingWithoutARowWritesNothing()
    {
        var world = new AvailabilityWorld();

        var dto = await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);

        Assert.Equal("OffShift", dto.State);
        Assert.Equal(0, dto.Version);
        Assert.Empty(world.Rows);
        Assert.Empty(world.History);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Fact]
    public async Task PausingFromOffShiftIsTheDomainCode()
    {
        var world = new AvailabilityWorld();

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct));

        Assert.Equal(WmsErrorCodes.AvailabilityInvalidTransition, error.Code);
        Assert.Empty(world.Rows);
    }

    [Fact]
    public async Task AWarehouseOfAnotherTenantOrUnknownIs403()
    {
        var world = new AvailabilityWorld();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            world.ChangeHandler().HandleAsync(world.Command("Available", warehouse: Guid.NewGuid()), Ct));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(world.Rows);
    }

    [Fact]
    public async Task LeavingIgnoresTheWarehouseItBrings()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var dto = await world.ChangeHandler().HandleAsync(world.Command("OffShift", warehouse: Guid.NewGuid()), Ct);

        Assert.Equal("OffShift", dto.State);
        Assert.Equal(world.WarehouseId, dto.WarehouseId);
    }

    [Fact]
    public async Task WithoutAnyTaskPermissionTheChangeIs403()
    {
        var world = new AvailabilityWorld();
        world.Tasks.Permissions.Remove(WmsPermissions.PutawayPerform);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => world.ChangeHandler().HandleAsync(world.Command("Available"), Ct));
    }

    [Fact]
    public async Task WithoutDocumentReadBothAre403()
    {
        var world = new AvailabilityWorld();
        world.Tasks.Permissions.Remove(WmsPermissions.DocumentRead);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => world.ChangeHandler().HandleAsync(world.Command("Available"), Ct));
        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            world.GetHandler().HandleAsync(new GetMyAvailabilityQuery(TaskWorld.Tenant), Ct));
    }

    [Fact]
    public async Task AnotherTenantInTheRouteIs403()
    {
        var world = new AvailabilityWorld();

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            world.GetHandler().HandleAsync(new GetMyAvailabilityQuery(Guid.NewGuid()), Ct));
    }

    [Fact]
    public async Task AnInvalidBodyIsAValidationError()
    {
        var world = new AvailabilityWorld();

        await Assert.ThrowsAsync<ValidationException>(() => world.ChangeHandler().HandleAsync(world.Command("Paused"), Ct));
        Assert.Empty(world.Rows);
    }

    [Fact]
    public async Task TheShiftSummarySubtractsThePausesAndCountsTheClosedTasks()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddHours(2);
        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddHours(3);
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddHours(4);
        world.CompletedTasks = 7;

        var dto = await world.GetHandler().HandleAsync(new GetMyAvailabilityQuery(TaskWorld.Tenant), Ct);

        Assert.NotNull(dto.Shift);
        Assert.Equal(TaskWorld.Start, dto.Shift.StartedAt);
        Assert.Null(dto.Shift.EndedAt);
        Assert.Equal(7, dto.Shift.TasksCompleted);
        Assert.Equal(3600, dto.Shift.PausedSeconds);
        Assert.Equal(3 * 3600, dto.Shift.WorkedSeconds);
    }

    [Fact]
    public async Task AClosedShiftEndsWhenTheMemberLeft()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddHours(8);
        await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);
        world.Tasks.Now = TaskWorld.Start.AddHours(10);

        var dto = await world.GetHandler().HandleAsync(new GetMyAvailabilityQuery(TaskWorld.Tenant), Ct);

        Assert.Equal("OffShift", dto.Status);
        Assert.NotNull(dto.Shift);
        Assert.Equal(TaskWorld.Start.AddHours(8), dto.Shift.EndedAt);
        Assert.Equal(8 * 3600, dto.Shift.WorkedSeconds);
    }
}
