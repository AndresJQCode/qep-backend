using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Inventory;

/// <summary>La fila por documento del inventario básico cuando la recepción del WMS la toma (spec T3a §5.6.3).</summary>
public sealed class DocumentStockStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static DocumentStockState NewState() =>
        DocumentStockState.Create(Guid.CreateVersion7(), InventoryDocumentTypes.PurchaseOrder, Guid.CreateVersion7(), Now);

    [Fact]
    public void MarkingReceivedByWmsKeepsTheVersion()
    {
        var state = NewState();
        state.Advance(7, DocumentStockStatus.None, Now);

        state.MarkReceivedByWms(Now.AddMinutes(1));

        Assert.Equal(DocumentStockStatus.ReceivedByWms, state.Status);
        Assert.Equal(7, state.LastVersion);
        Assert.Equal(Now.AddMinutes(1), state.UpdatedAt);
    }

    [Fact]
    public void AnOrderTheBasicInventoryReceivedCannotBeMarked()
    {
        var state = NewState();
        state.Advance(1, DocumentStockStatus.Received, Now);

        Assert.Throws<InvalidOperationException>(() => state.MarkReceivedByWms(Now));
        Assert.Equal(DocumentStockStatus.Received, state.Status);
    }

    [Fact]
    public void MarkingTwiceIsHarmless()
    {
        var state = NewState();

        state.MarkReceivedByWms(Now);
        state.MarkReceivedByWms(Now.AddMinutes(1));

        Assert.Equal(DocumentStockStatus.ReceivedByWms, state.Status);
    }
}
