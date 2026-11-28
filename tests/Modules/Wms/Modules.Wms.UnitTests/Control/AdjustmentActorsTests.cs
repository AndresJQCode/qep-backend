using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Control;

/// <summary>G-5: quién propuso, aprobó y rechazó un ajuste, con su nombre, y el nombre del dueño. Los textos son los de movimientos y
/// novedades: <c>Guid.Empty</c> es «Sistema» y una membresía que no resuelve es «Sin nombre».</summary>
public sealed class AdjustmentActorsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Adjustment Propose(TaskWorld world, Guid by, string number = "ADJ-20261126-0001") =>
        Adjustment.Propose(
            TaskWorld.Tenant, number, world.Owner, world.Warehouse.Id, AdjustmentReason.Found, null, null,
            [AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Available, 4, null, null)],
            by, TaskWorld.Start);

    [Fact]
    public async Task ProposerAndOwnerComeNamedAndTheRestIsNull()
    {
        var world = new TaskWorld();
        var adjustment = Propose(world, TaskWorld.Member);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal((TaskWorld.Member, "Ana Operaria"), (dto.ProposedBy, dto.ProposedByName));
        Assert.Equal("Casa matriz", dto.OwnerName);
        Assert.Null(dto.ApprovedBy);
        Assert.Null(dto.ApprovedByName);
        Assert.Null(dto.RejectedBy);
        Assert.Null(dto.RejectedByName);
    }

    [Fact]
    public async Task AnApproverWithoutAResolvableNameIsSinNombre()
    {
        var world = new TaskWorld();
        var adjustment = Propose(world, TaskWorld.Member);
        adjustment.Approve(TaskWorld.OtherMember, TaskWorld.Start);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal((TaskWorld.OtherMember, "Sin nombre"), (dto.ApprovedBy, dto.ApprovedByName));
    }

    [Fact]
    public async Task ARejectionBySystemIsSistemaAndOneByAPersonIsHerName()
    {
        var world = new TaskWorld();
        var bySystem = Propose(world, TaskWorld.Member, "ADJ-20261126-0001");
        bySystem.Reject(Guid.Empty, "el saldo cambió", TaskWorld.Start);
        var byPerson = Propose(world, TaskWorld.Member, "ADJ-20261126-0002");
        byPerson.Reject(TaskWorld.Member, "no corresponde", TaskWorld.Start);

        var dtos = await world.AdjustmentComposer().ComposeManyAsync(TaskWorld.Tenant, [bySystem, byPerson], Ct);

        Assert.Equal((Guid.Empty, "Sistema"), (dtos[0].RejectedBy!.Value, dtos[0].RejectedByName));
        Assert.Equal((TaskWorld.Member, "Ana Operaria"), (dtos[1].RejectedBy!.Value, dtos[1].RejectedByName));
    }

    // Una lectura del directorio y una de dueños por página, no una por ajuste.
    [Fact]
    public async Task APageReadsTheDirectoryAndTheOwnersOnce()
    {
        var world = new TaskWorld();
        var first = Propose(world, TaskWorld.Member, "ADJ-20261126-0001");
        var second = Propose(world, TaskWorld.Member, "ADJ-20261126-0002");

        await world.AdjustmentComposer().ComposeManyAsync(TaskWorld.Tenant, [first, second], Ct);

        Assert.Equal(1, world.NameReads);
        Assert.Equal(1, world.OwnerReads);
    }
}
