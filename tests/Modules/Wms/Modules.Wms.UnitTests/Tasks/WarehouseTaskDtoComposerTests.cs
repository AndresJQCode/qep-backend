using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

public sealed class WarehouseTaskDtoComposerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheDetailResolvesCodesNamesAndQuantities()
    {
        var world = new TaskWorld();
        var task = world.AddTask(assignTo: TaskWorld.Member);

        var dto = await world.Composer().ComposeAsync(task, null, withEvents: false, Ct);

        Assert.Equal(("Move", "Assigned", 3, 3), (dto.Type, dto.Status, dto.Priority, dto.EffectivePriority));
        Assert.Equal("Ana Operaria", dto.AssignedMemberName);
        Assert.Equal((1, 1), (dto.LineCount, dto.OpenLineCount));
        Assert.Equal("A-01-01", dto.FirstFromLocationCode);
        var line = Assert.Single(dto.Lines);
        Assert.Equal(("V1", "Café", "UND"), (line.VariantCode, line.ProductName, line.BaseUom));
        Assert.Equal(("A-01-01", "A-01-02"), (line.FromLocationCode, line.ToLocationCode));
        Assert.Equal((5m, 0m, 5m), (line.QuantityPlanned, line.QuantityConfirmed, line.QuantityRemaining));
        Assert.Equal(("Open", "Available"), (line.LineStatus, line.StockStatus));
        Assert.Empty(dto.Events);
    }

    // T6 §6.3: lo que hay en la mano lo calcula el servidor, por línea y en total; deliveryKind sólo existe en un Pick.
    [Fact]
    public async Task ThePickDetailShowsWhatIsInHandAndHowItIsDelivered()
    {
        var world = new TaskWorld();
        var pick = world.AddPick(world.PickLine(4), world.PickLine(3));
        pick.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        pick.TakeLine(TaskWorld.Member, pick.LeaseToken!.Value, TaskWorld.Device, pick.Lines[0].Id, 4, null, TaskWorld.Start);
        pick.TakeLine(TaskWorld.Member, pick.LeaseToken!.Value, TaskWorld.Device, pick.Lines[1].Id, 1, null, TaskWorld.Start);
        var move = world.AddTask();

        var dto = await world.Composer().ComposeAsync(pick, TaskWorld.Member, withEvents: false, Ct);
        var summary = (await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, [pick, move], Ct)).ToList();
        var moveDto = await world.Composer().ComposeAsync(move, null, withEvents: false, Ct);

        Assert.Equal((5m, "Packing"), (dto.QuantityInHand, dto.DeliveryKind));
        Assert.Equal(
            [(4m, 4m, 0m), (1m, 1m, 2m)],
            dto.Lines.Select(line => (line.QuantityTaken, line.QuantityInHand, line.QuantityRemaining)));
        Assert.Equal([5m, 0m], summary.Select(item => item.QuantityInHand));
        Assert.Equal((0m, (string?)null), (moveDto.QuantityInHand, moveDto.DeliveryKind));
        Assert.Equal((0m, 0m), (moveDto.Lines[0].QuantityTaken, moveDto.Lines[0].QuantityInHand));
    }

    // M4: la composición corre con la tarea y los saldos bloqueados: sólo lee las ubicaciones de sus líneas, sin la bodega entera.
    [Fact]
    public async Task TheDetailReadsOnlyTheLocationsOfItsLines()
    {
        var world = new TaskWorld();
        var task = world.AddTask();

        var dto = await world.Composer().ComposeAsync(task, null, withEvents: false, Ct);

        Assert.Equal(("A-01-01", "A-01-02"), (dto.Lines[0].FromLocationCode, dto.Lines[0].ToLocationCode));
        // LocationId no es comparable: se compara como conjunto.
        var read = Assert.Single(world.LocationReads);
        Assert.Equal(2, read.Count);
        Assert.True(new HashSet<LocationId> { world.From, world.To }.SetEquals(read));
        Assert.DoesNotContain("warehouse-tree", world.Log);
    }

    [Fact]
    public async Task SummariesReadOnlyTheFirstSourceOfEachTask()
    {
        var world = new TaskWorld();
        var task = world.AddTask(lines: [world.Line(), WarehouseTaskLine.Create(
            TaskWorld.Variant, null, StockStatus.Available, world.Spare, world.To, 1)]);

        var dto = Assert.Single(await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, [task], Ct));

        Assert.Equal("A-01-01", dto.FirstFromLocationCode);
        Assert.Equal([world.From], Assert.Single(world.LocationReads).ToArray());
        Assert.DoesNotContain("warehouse-tree", world.Log);
    }

    // B3: la historia sigue el orden del servidor; la confirmación tardía conserva su hora de escaneo.
    [Fact]
    public async Task ALateConfirmationComesAfterTheExpiryKeepingItsScanTime()
    {
        var world = new TaskWorld();
        var task = world.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start.AddMinutes(1));
        var token = task.LeaseToken!.Value;
        task.ExpireLease(TaskWorld.Start.AddMinutes(20));
        var scanned = TaskWorld.Start.AddMinutes(5);
        task.ConfirmLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 5, TaskWorld.Start.AddMinutes(25), scanned);

        var dto = await world.Composer().ComposeAsync(task, null, withEvents: true, Ct);

        Assert.Equal(
            ["Created", "Published", "Claimed", "LeaseExpired", "LeaseResumed", "LineConfirmed", "Completed"],
            dto.Events.Select(value => value.Kind));
        Assert.Equal(scanned, dto.Events[4].OccurredAt);
    }

    [Fact]
    public async Task OnlyTheClaimerReceivesTheLeaseToken()
    {
        var world = new TaskWorld();
        var task = world.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);

        var mine = await world.Composer().ComposeAsync(task, TaskWorld.Member, withEvents: false, Ct);
        var other = await world.Composer().ComposeAsync(task, TaskWorld.OtherMember, withEvents: false, Ct);
        var nobody = await world.Composer().ComposeAsync(task, null, withEvents: false, Ct);

        Assert.Equal(task.LeaseToken, mine.LeaseToken);
        Assert.Null(other.LeaseToken);
        Assert.Null(nobody.LeaseToken);
        Assert.All([mine, other, nobody], dto =>
        {
            Assert.Equal(TaskWorld.Member, dto.ClaimedByMemberId);
            Assert.Equal("Ana Operaria", dto.ClaimedByMemberName);
            Assert.Equal(task.LeaseExpiresAt, dto.LeaseExpiresAt);
        });
    }

    // Spec 2026-11-30 §7.5 (R4): la oferta del motor viaja con su plazo; la asignación de un supervisor, sin él.
    [Fact]
    public async Task AnAutomaticOfferCarriesItsExpiryAndAManualAssignmentDoesNot()
    {
        var world = new TaskWorld();
        var offered = world.AddTask();
        offered.OfferTo(TaskWorld.Member, TaskWorld.Start);
        var assigned = world.AddTask(assignTo: TaskWorld.Member);

        var offer = await world.Composer().ComposeAsync(offered, TaskWorld.Member, withEvents: false, Ct);
        var manual = await world.Composer().ComposeAsync(assigned, TaskWorld.Member, withEvents: false, Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(3), offer.OfferExpiresAt);
        Assert.Null(manual.OfferExpiresAt);
    }

    // El barrido conserva en la fila quién reclamó y su token para la confirmación tardía: nada de eso se muestra.
    [Fact]
    public async Task AnExpiredClaimIsNotShownToAnyone()
    {
        var world = new TaskWorld();
        var task = world.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        task.ExpireLease(TaskWorld.Start.AddMinutes(16));

        var dto = await world.Composer().ComposeAsync(task, TaskWorld.Member, withEvents: false, Ct);

        Assert.NotNull(task.LeaseToken);
        Assert.Null(dto.LeaseToken);
        Assert.Null(dto.LeaseExpiresAt);
        Assert.Null(dto.ClaimedByMemberId);
        Assert.Null(dto.ClaimedByMemberName);
        var summary = Assert.Single(await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, [task], Ct));
        Assert.Null(summary.ClaimedByMemberId);
    }

    // Los hechos de una transacción comparten fecha: se ordenan por fecha y, dentro de ella, en orden causal (el del enum).
    [Fact]
    public async Task TheEventsComeInCausalOrderWithTheirMemberNames()
    {
        var world = new TaskWorld();
        var task = world.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start.AddMinutes(1));
        task.ConfirmLine(
            TaskWorld.Member, task.LeaseToken!.Value, TaskWorld.Device, task.Lines[0].Id, 5, TaskWorld.Start.AddMinutes(2));

        var dto = await world.Composer().ComposeAsync(task, null, withEvents: true, Ct);

        Assert.Equal(
            ["Created", "Published", "Claimed", "LineConfirmed", "Completed"], dto.Events.Select(value => value.Kind));
        Assert.Equal("Sin nombre", dto.Events[0].MemberName);
        Assert.Equal("Ana Operaria", dto.Events[2].MemberName);
        Assert.Equal(5m, dto.Events[3].Quantity);
    }

    // La app dibuja «Pedido 10233» sin pedir la ficha del pedido de salida (BFF): el número viaja en la tarea.
    [Fact]
    public async Task APickShowsTheOrderNumberOfItsOutboundOrder()
    {
        var world = new TaskWorld();
        var outboundOrderId = Guid.NewGuid();
        world.OutboundNumbers[outboundOrderId] = "10233";
        var pick = world.AddPickOf(outboundOrderId);

        var dto = await world.Composer().ComposeAsync(pick, TaskWorld.Member, withEvents: false, Ct);

        Assert.Equal(("OutboundOrder", "10233"), (dto.SourceType, dto.SourceNumber));
    }

    [Fact]
    public async Task ATaskWithoutADocumentHasNoSourceNumber()
    {
        var world = new TaskWorld();
        var move = world.AddTask();
        var count = world.AddCountOfIncident(Guid.NewGuid());

        var moveDto = await world.Composer().ComposeAsync(move, null, withEvents: false, Ct);
        var countDto = await world.Composer().ComposeAsync(count, null, withEvents: false, Ct);

        Assert.Equal(("Manual", (string?)null), (moveDto.SourceType, moveDto.SourceNumber));
        Assert.Equal(("Incident", (string?)null), (countDto.SourceType, countDto.SourceNumber));
        Assert.Empty(world.OutboundNumberReads);
        Assert.Empty(world.ReceiptNumberReads);
    }

    [Fact]
    public async Task APutawayFromAReceiptShowsTheNumberOfItsInboundDocument()
    {
        var world = new TaskWorld();
        var receiptId = Guid.NewGuid();
        world.ReceiptNumbers[receiptId] = "OC-0042";
        var putaway = world.AddPutawayOf(receiptId);

        var dto = await world.Composer().ComposeAsync(putaway, TaskWorld.Member, withEvents: false, Ct);

        Assert.Equal(("Receipt", "OC-0042"), (dto.SourceType, dto.SourceNumber));
    }

    [Fact]
    public async Task AMissingSourceDocumentLeavesTheNumberNull()
    {
        var world = new TaskWorld();
        var pick = world.AddPickOf(Guid.NewGuid());
        var blankReceipt = Guid.NewGuid();
        world.ReceiptNumbers[blankReceipt] = "  ";
        var putaway = world.AddPutawayOf(Guid.NewGuid());
        var blank = world.AddPutawayOf(blankReceipt);

        var pickDto = await world.Composer().ComposeAsync(pick, null, withEvents: false, Ct);
        var putawayDto = await world.Composer().ComposeAsync(putaway, null, withEvents: false, Ct);
        var blankDto = await world.Composer().ComposeAsync(blank, null, withEvents: false, Ct);

        Assert.Null(pickDto.SourceNumber);
        Assert.Null(putawayDto.SourceNumber);
        Assert.Null(blankDto.SourceNumber);
    }

    // Una página de la lista resuelve los números de todas sus tareas de una vez: una lectura por tipo de origen, no una por fila.
    [Fact]
    public async Task SummariesResolveSourceNumbersWithOneReadPerSourceType()
    {
        var world = new TaskWorld();
        var (orderA, orderB, receiptId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        world.OutboundNumbers[orderA] = "10233";
        world.OutboundNumbers[orderB] = "10234";
        world.ReceiptNumbers[receiptId] = "OC-0042";
        var tasks = new[]
        {
            world.AddPickOf(orderA),
            world.AddPickOf(orderA),
            world.AddPickOf(orderB),
            world.AddPutawayOf(receiptId),
            world.AddTask(),
        };

        var summaries = await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, tasks, Ct);

        Assert.Equal(["10233", "10233", "10234", "OC-0042", null], summaries.Select(item => item.SourceNumber));
        var orders = Assert.Single(world.OutboundNumberReads);
        Assert.Equal(2, orders.Count);
        Assert.True(new HashSet<Guid> { orderA, orderB }.SetEquals(orders));
        Assert.Equal([receiptId], Assert.Single(world.ReceiptNumberReads).ToArray());
    }

    [Fact]
    public async Task UrgencyShowsInTheEffectivePriority()
    {
        var world = new TaskWorld();
        var task = world.AddTask();
        task.ChangePriority(2, true, TaskWorld.OtherMember, TaskWorld.Start);
        world.Now = TaskWorld.Start.AddMinutes(TaskPriority.AgingStepMinutes);

        var dto = Assert.Single(await world.Composer().ComposeSummariesAsync(TaskWorld.Tenant, [task], Ct));

        Assert.Equal(2 + TaskPriority.UrgentBonus + 1, dto.EffectivePriority);
        Assert.Null(dto.AssignedMemberName);
    }
}
