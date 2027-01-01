using System.Text.Json.Nodes;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary><c>OperatorLineRunner</c> guarda el comando entero en la novedad <c>SyncConflict</c>: ningún texto puede llevar más de lo que
/// midió su validador.</summary>
public sealed class SyncConflictTextTests
{
    private static readonly string Spaces = new(' ', 5000);
    private static readonly DateTimeOffset At = TaskWorld.Start;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Pad(string text) => Spaces + text + Spaces;

    private static object Command(string action, Guid taskId, Guid lineId, Guid lease)
    {
        var tenant = TaskWorld.Tenant;
        var device = Pad("zebra-01");
        var note = Pad("Caja rota");
        IReadOnlyList<string> serials = [Pad("S1"), Pad("S2")];
        var other = Guid.CreateVersion7();

        return action switch
        {
            "confirm" => ConfirmTaskLineCommand.From(
                tenant, taskId, lineId,
                new ConfirmTaskLineRequest(lease, other, other, null, 1, Pad("Bin lleno"), At, device, serials)),
            "short" => ShortTaskLineCommand.From(
                tenant, taskId, lineId,
                new ShortTaskLineRequest(lease, 1, null, "ShortMove", note, At, device, null, serials)),
            "count" => CountTaskLineCommand.From(
                tenant, taskId, lineId, new CountTaskLineRequest(lease, other, null, 1, At, device, Pad("L1"))),
            "location-full" => LocationFullTaskLineCommand.From(
                tenant, taskId, lineId, new LocationFullRequest(lease, other, note, null, At, device)),
            "wrong-item" => WrongItemTaskLineCommand.From(
                tenant, taskId, lineId,
                new WrongItemTaskLineRequest(lease, "7701", other, null, 1, false, note, null, At, device)),
            "take" => TakeTaskLineCommand.From(
                tenant, taskId, lineId, new TakeTaskLineRequest(lease, other, null, 1, At, device, serials)),
            "deliver" => DeliverTaskCommand.From(tenant, taskId, new DeliverTaskRequest(lease, other, At, device)),
            "open-box" => OpenHandlingUnitCommand.From(tenant, taskId, new OpenHandlingUnitRequest(lease, other, At, device)),
            "pack" => PackTaskLineCommand.From(
                tenant, taskId, lineId, new PackTaskLineRequest(lease, other, null, 1, At, device, serials)),
            "unpack" => UnpackTaskLineCommand.From(
                tenant, taskId, lineId, new UnpackTaskLineRequest(lease, other, 1, At, device, serials)),
            "close-box" => CloseHandlingUnitCommand.From(tenant, taskId, other, new CloseHandlingUnitRequest(lease, At, device)),
            "finish" => FinishPackCommand.From(tenant, taskId, new FinishPackRequest(lease, At, device)),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown action."),
        };
    }

    private static async Task<string> LostClaimPayloadAsync(string action)
    {
        var world = new TaskWorld();
        var task = world.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var lease = Guid.NewGuid();
        var command = Command(action, task.Id, task.Lines[0].Id, lease);

        await Assert.ThrowsAsync<TaskLeaseLostException>(() => world.LineRunner().RunTaskAsync(
            new OperatorTaskRequest(TaskWorld.Tenant, task.Id, lease, TaskWorld.Device, At, action, command),
            (_, _) => throw new InvalidOperationException("A lost claim must not run the action."),
            Ct));

        return Assert.Single(world.Incidents).RawPayload!;
    }

    [Theory]
    [InlineData("confirm")]
    [InlineData("short")]
    [InlineData("count")]
    [InlineData("location-full")]
    [InlineData("wrong-item")]
    [InlineData("take")]
    [InlineData("deliver")]
    [InlineData("open-box")]
    [InlineData("pack")]
    [InlineData("unpack")]
    [InlineData("close-box")]
    [InlineData("finish")]
    public async Task NoActionStoresMoreTextThanWasMeasured(string action)
    {
        var raw = await LostClaimPayloadAsync(action);

        Assert.Equal("zebra-01", JsonNode.Parse(raw)!["deviceId"]!.GetValue<string>());
        Assert.DoesNotContain("  ", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheTextsOfAnActionKeepTheirValue()
    {
        var payload = JsonNode.Parse(await LostClaimPayloadAsync("short"))!;

        Assert.Equal("Caja rota", payload["note"]!.GetValue<string>());
        Assert.Equal(["S1", "S2"], payload["serials"]!.AsArray().Select(serial => serial!.GetValue<string>()));
    }
}
