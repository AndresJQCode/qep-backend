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

    // La página entera se compone con una sola lectura de perfiles.
    [Fact]
    public async Task APageReadsTheProfilesOnce()
    {
        var world = new TaskWorld();
        var first = Propose(world, AdjustmentLine.Create(world.From, TaskWorld.Variant, null, StockStatus.Available, 1, null, null));
        var second = Propose(world, AdjustmentLine.Create(world.To, TaskWorld.Variant, null, StockStatus.Available, 2, null, null));

        var dtos = await world.AdjustmentComposer().ComposeManyAsync(TaskWorld.Tenant, [first, second], Ct);

        Assert.Equal(2, dtos.Count);
        Assert.Equal(1, world.Log.Count(entry => entry == "profiles-read"));
    }
}
