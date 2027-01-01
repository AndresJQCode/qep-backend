using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Control;

public sealed class AdjustmentDtoComposerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Adjustment Propose(TaskWorld world, params AdjustmentLine[] lines) =>
        Adjustment.Propose(
            TaskWorld.Tenant, "ADJ-20261126-0001", world.Owner, world.Warehouse.Id, AdjustmentReason.Found, null, null,
            lines, TaskWorld.Member, TaskWorld.Start);

    // G-6: la pantalla muestra el cambio con su unidad; sale del perfil logístico de la variante.
    [Fact]
    public async Task EachLineCarriesTheBaseUomOfItsVariantProfile()
    {
        var world = new TaskWorld();
        var adjustment = Propose(world, AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Available, 4, null, null));

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal("UND", Assert.Single(dto.Lines).BaseUom);
    }

    // Una variante sin perfil guardado sigue mostrando la unidad por defecto, igual que el historial de movimientos.
    [Fact]
    public async Task ALineWithoutProfileFallsBackToTheDefaultBaseUom()
    {
        var world = new TaskWorld();
        var adjustment = Propose(world, AdjustmentLine.Create(world.From, Guid.NewGuid(), null, StockStatus.Available, 4, null, null));

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal(WmsDefaults.BaseUom, Assert.Single(dto.Lines).BaseUom);
    }

    private const string StaleNote = "El saldo cambió desde el conteo: había 6 y ahora hay 4.";

    // Lo que un conteo del muelle propone cuando falta más de lo que había en la primera clave: dos líneas de la misma ubicación,
    // variante y lote, y después el rechazo automático, cuya nota dice lo esperado.
    private static Adjustment RejectedShortage(TaskWorld world, AdjustmentReason reason)
    {
        var adjustment = Adjustment.Propose(
            TaskWorld.Tenant, "ADJ-20261126-0002", world.Owner, world.Warehouse.Id, reason, "TASK-7", null,
            [
                AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Available, -5, "CJ", 1),
                AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Received, -1, null, null),
            ],
            TaskWorld.Member, TaskWorld.Start);
        adjustment.Reject(Guid.Empty, StaleNote, TaskWorld.Start);
        return adjustment;
    }

    // CA-1: sin wms.stock.read el ajuste de un conteo no dice la diferencia, ni su signo, ni la nota que la cuenta.
    [Fact]
    public async Task WithoutStockReadACountAdjustmentHidesItsQuantities()
    {
        var world = new TaskWorld();
        var adjustment = RejectedShortage(world, AdjustmentReason.CountVariance);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        var line = Assert.Single(dto.Lines);
        Assert.Equal((world.From.Value, TaskWorld.Variant), (line.LocationId, line.VariantId));
        Assert.Equal((null, null, null, null), (line.QuantityDelta, line.Status, line.CapturedUom, line.CapturedQty));
        Assert.Empty(line.Serials);
        Assert.Null(dto.RejectNote);
        Assert.Equal("TASK-7", dto.Note);
    }

    [Fact]
    public async Task WithStockReadACountAdjustmentIsComplete()
    {
        var world = new TaskWorld();
        world.Permissions.Add(WmsPermissions.StockRead);
        var adjustment = RejectedShortage(world, AdjustmentReason.CountVariance);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal(
            [((decimal?)-5, (string?)"Available"), (-1, "Received")],
            dto.Lines.Select(line => (line.QuantityDelta, line.Status)));
        Assert.Equal(StaleNote, dto.RejectNote);
    }

    [Fact]
    public async Task AnotherReasonHidesNothing()
    {
        var world = new TaskWorld();
        var adjustment = RejectedShortage(world, AdjustmentReason.Found);

        var dto = await world.AdjustmentComposer().ComposeAsync(adjustment, world.Warehouse, Ct);

        Assert.Equal([(decimal?)-5, -1], dto.Lines.Select(line => line.QuantityDelta));
        Assert.Equal(StaleNote, dto.RejectNote);
    }

    // La página entera se compone con una sola lectura de perfiles.
    [Fact]
    public async Task APageReadsTheProfilesOnce()
    {
        var world = new TaskWorld();
        var first = Propose(world, AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Available, 1, null, null));
        var second = Propose(world, AdjustmentLine.Create(world.To, TaskWorld.Variant, null, StockStatus.Available, 2, null, null));

        var dtos = await world.AdjustmentComposer().ComposeManyAsync(TaskWorld.Tenant, [first, second], Ct);

        Assert.Equal(2, dtos.Count);
        Assert.Equal(1, world.ProfileReads);
    }
}
