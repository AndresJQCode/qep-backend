using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>G-7: lo que el estado deja hacer al supervisor lo calcula el dominio, y cada acción permitida tiene que ser una transición
/// que el dominio de verdad acepta (y cada una que no, una que rechaza): la lista no puede desalinearse de las reglas.</summary>
public sealed class WarehouseTaskAllowedActionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid By = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private static readonly TaskAction[] All = Enum.GetValues<TaskAction>();

    private static WarehouseTask InProgress(TaskWorld world)
    {
        var task = world.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        return task;
    }

    private static WarehouseTask Done(TaskWorld world)
    {
        var task = InProgress(world);
        task.ConfirmLine(
            TaskWorld.Member, task.LeaseToken!.Value, TaskWorld.Device, task.Lines[0].Id, 5, TaskWorld.Start.AddMinutes(1));
        return task;
    }

    private static WarehouseTask Cancelled(TaskWorld world)
    {
        var task = world.AddTask();
        task.Cancel("ya no hace falta", By, TaskWorld.Start);
        return task;
    }

    public static TheoryData<string, TaskAction[]> Table => new()
    {
        { "Planned", [TaskAction.Publish, TaskAction.Assign, TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine] },
        { "PlannedAssigned", [TaskAction.Publish, TaskAction.Assign, TaskAction.Unassign, TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine] },
        { "Ready", [TaskAction.Hold, TaskAction.Assign, TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine] },
        { "Assigned", [TaskAction.Hold, TaskAction.Assign, TaskAction.Unassign, TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine] },
        { "InProgress", [TaskAction.Assign, TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine] },
        { "Done", [] },
        { "Cancelled", [] },
        // T6 §5.3: sólo se reasigna, cambia de prioridad o cancela una línea sin nada en la mano.
        { "NeedsRecovery", [TaskAction.Assign, TaskAction.ChangePriority, TaskAction.CancelLine] },
    };

    /// <summary>Un picking de dos líneas, con 2 tomadas de la segunda y el reclamo vencido: la primera línea no tiene nada en la mano.</summary>
    private static WarehouseTask NeedsRecovery(TaskWorld world)
    {
        var task = world.AddPick(world.PickLine(), world.PickLine());
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        task.TakeLine(TaskWorld.Member, task.LeaseToken!.Value, TaskWorld.Device, task.Lines[1].Id, 2, null, TaskWorld.Start);
        task.ExpireLease(TaskWorld.Start.AddMinutes(16));
        return task;
    }

    private static WarehouseTask Build(string state, TaskWorld world) => state switch
    {
        "NeedsRecovery" => NeedsRecovery(world),
        "Planned" => world.AddTask(publish: false),
        "PlannedAssigned" => world.AddTask(publish: false, assignTo: TaskWorld.Member),
        "Ready" => world.AddTask(),
        "Assigned" => world.AddTask(assignTo: TaskWorld.Member),
        "InProgress" => InProgress(world),
        "Done" => Done(world),
        "Cancelled" => Cancelled(world),
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private static void Run(WarehouseTask task, TaskAction action)
    {
        var now = TaskWorld.Start.AddMinutes(2);
        switch (action)
        {
            case TaskAction.Publish: task.Publish(By, now); break;
            case TaskAction.Hold: task.Hold(By, null, now); break;
            case TaskAction.Assign: task.Assign(TaskWorld.OtherMember, By, "cambio de turno", now); break;
            case TaskAction.Unassign: task.Unassign(By, now); break;
            case TaskAction.ChangePriority: task.ChangePriority(5, false, By, now); break;
            case TaskAction.Cancel: task.Cancel("ya no hace falta", By, now); break;
            case TaskAction.CancelLine: task.CancelLine(task.Lines[0].Id, "ya no hace falta", By, now); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void EachStateOffersTheActionsOfTheContractInOrder(string state, TaskAction[] expected)
    {
        var task = Build(state, new TaskWorld());

        Assert.Equal(expected, task.AllowedActions());
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void EveryAllowedActionIsAnAcceptedTransitionAndEveryOtherOneIsRejected(string state, TaskAction[] expected)
    {
        foreach (var action in All)
        {
            var task = Build(state, new TaskWorld());
            var accepted = true;
            try
            {
                Run(task, action);
            }
            catch (TaskTransitionException)
            {
                accepted = false;
            }
            catch (TaskStockInHandException)
            {
                // Spec T6 §6.2: cancelar una NeedsRecovery (siempre con mercancía en la mano) se rechaza con wms.task.stock_in_hand.
                accepted = false;
            }

            Assert.Equal(expected.Contains(action), accepted);
        }
    }

    [Fact]
    public async Task TheComposerCrossesTheListWithTheTaskManagePermissionInCamelCase()
    {
        var world = new TaskWorld();
        var task = world.AddTask();

        var detail = await world.Composer().ComposeAsync(task, null, withEvents: false, Ct);
        var summary = Assert.Single(await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, [task], Ct));

        string[] expected = ["hold", "assign", "changePriority", "cancel", "cancelLine"];
        Assert.Equal(expected, detail.AllowedActions);
        Assert.Equal(expected, summary.AllowedActions);
    }

    [Fact]
    public async Task WithoutTheTaskManagePermissionTheListIsEmpty()
    {
        var world = new TaskWorld();
        world.Permissions.Remove(WmsPermissions.TaskManage);
        var task = world.AddTask();

        var detail = await world.Composer().ComposeAsync(task, TaskWorld.Member, withEvents: false, Ct);
        var summary = Assert.Single(await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, [task], Ct));

        Assert.Empty(detail.AllowedActions);
        Assert.Empty(summary.AllowedActions);
    }
}
