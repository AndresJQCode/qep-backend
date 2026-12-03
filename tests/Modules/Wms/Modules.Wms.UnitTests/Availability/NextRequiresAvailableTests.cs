using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 D-8 (R5): con <c>Wms:Availability:NextRequiresAvailable</c> prendido, «Siguiente tarea» exige estar
/// <c>Available</c> (422 <c>wms.availability.not_available</c>), mirado bajo el candado del operario. Apagado (el default hasta desplegar
/// Android 1/5), todo sigue como antes.</summary>
public sealed class NextRequiresAvailableTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<NextTaskResultDto> NextAsync(AvailabilityWorld world, bool required) =>
        new NextTaskHandler(
                world.Tasks.Context(),
                world.Tasks.Authorization,
                world.Tasks.Warehouses(),
                world.Tasks.Caller(),
                world.Tasks.UnitOfWork(),
                world.Tasks.Repository(),
                world.Tasks.AssignmentModeRepository(),
                world.Tasks.Clock(),
                world.Tasks.Composer(),
                world.Tasks.ClaimedNotifier(),
                new NextTaskValidator(),
                world.Repository(),
                new WmsAvailabilityOptions { NextRequiresAvailable = required })
            .HandleAsync(new NextTaskCommand(TaskWorld.Tenant, world.WarehouseId, TaskWorld.Device), Ct);

    [Theory]
    [InlineData(null)]
    [InlineData("Paused")]
    [InlineData("OffShift")]
    public async Task NextWhileNotAvailableIs422(string? state)
    {
        var world = new AvailabilityWorld();
        world.Tasks.AddTask();
        if (state is not null)
        {
            await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
            await world.ChangeHandler().HandleAsync(world.Command(state, state == "Paused" ? "Meal" : null), Ct);
        }

        world.Tasks.Log.Clear();

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => NextAsync(world, required: true));

        Assert.Equal(WmsErrorCodes.AvailabilityNotAvailable, error.Code);
        Assert.Equal(["begin", $"lock task-member:{TaskWorld.Member:D}"], world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    [Fact]
    public async Task NextWhileAvailableBehavesAsToday()
    {
        var world = new AvailabilityWorld();
        var task = world.Tasks.AddTask();
        world.Tasks.Candidate = task.Id;
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        var result = await NextAsync(world, required: true);

        Assert.Equal(task.Id, result.Task!.Id);
    }

    [Fact]
    public async Task WithTheSwitchOffAnOperatorWithoutShiftStillGetsWork()
    {
        var world = new AvailabilityWorld();
        var task = world.Tasks.AddTask();
        world.Tasks.Candidate = task.Id;

        var result = await NextAsync(world, required: false);

        Assert.Equal(task.Id, result.Task!.Id);
    }
}
