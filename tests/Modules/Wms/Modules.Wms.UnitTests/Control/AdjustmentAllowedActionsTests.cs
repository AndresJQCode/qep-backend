using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Control;

/// <summary>G-7: lo que el estado deja hacer con un ajuste. Como en las tareas, cada acción permitida es una transición que el dominio
/// acepta y cada una que no, una que rechaza.</summary>
public sealed class AdjustmentAllowedActionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid By = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private static Adjustment Build(string state, TaskWorld world)
    {
        var adjustment = Adjustment.Propose(
            TaskWorld.Tenant, "ADJ-20261126-0001", world.Owner, world.Warehouse.Id, AdjustmentReason.Found, null, null,
            [AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Available, 4, null, null)],
            TaskWorld.Member, TaskWorld.Start);
        switch (state)
        {
            case "Approved":
                adjustment.Approve(By, TaskWorld.Start);
                break;
            case "Posted":
                adjustment.Approve(By, TaskWorld.Start);
                adjustment.MarkPosted(Guid.NewGuid(), TaskWorld.Start);
                break;
            case "Rejected":
                adjustment.Reject(By, "no corresponde", TaskWorld.Start);
                break;
        }

        return adjustment;
    }

    public static TheoryData<string, AdjustmentAction[]> Table => new()
    {
        { "Proposed", [AdjustmentAction.Approve, AdjustmentAction.Reject] },
        { "Approved", [AdjustmentAction.Post, AdjustmentAction.Reject] },
        { "Posted", [] },
        { "Rejected", [] },
    };

    private static void Run(Adjustment adjustment, AdjustmentAction action)
    {
        switch (action)
        {
            case AdjustmentAction.Approve: adjustment.Approve(By, TaskWorld.Start); break;
            case AdjustmentAction.Post: adjustment.EnsurePostable(); break;
            case AdjustmentAction.Reject: adjustment.Reject(By, "no corresponde", TaskWorld.Start); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void EachStateOffersTheActionsOfTheContractInOrder(string state, AdjustmentAction[] expected) =>
        Assert.Equal(expected, Build(state, new TaskWorld()).AllowedActions());

    [Theory]
    [MemberData(nameof(Table))]
    public void EveryAllowedActionIsAnAcceptedTransitionAndEveryOtherOneIsRejected(string state, AdjustmentAction[] expected)
    {
        foreach (var action in Enum.GetValues<AdjustmentAction>())
        {
            var adjustment = Build(state, new TaskWorld());
            var accepted = true;
            try
            {
                Run(adjustment, action);
            }
            catch (InvalidTransitionException)
            {
                accepted = false;
            }

            Assert.Equal(expected.Contains(action), accepted);
        }
    }

    [Fact]
    public async Task TheComposerCrossesTheListWithTheApprovePermissionInCamelCase()
    {
        var world = new TaskWorld();
        world.Permissions.Add(WmsPermissions.AdjustmentApprove);
        var adjustment = Build("Approved", world);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal(["post", "reject"], dto.AllowedActions);
    }

    [Fact]
    public async Task WithoutTheApprovePermissionTheListIsEmpty()
    {
        var world = new TaskWorld();
        var adjustment = Build("Proposed", world);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Empty(dto.AllowedActions);
    }
}
