using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Control;

public sealed class StockQuantityVisibilityTests
{
    // CA-1: a quien no puede ver el saldo se le dice dónde y de qué falta, no cuánto queda.
    [Fact]
    public void WithoutAvailableKeepsTheRest()
    {
        var variant = Guid.Parse("66666666-6666-6666-6666-666666666666");
        var complete = new StockInsufficientException("A-01-02", variant, "L-1", 2);

        var cut = complete.WithoutAvailable();

        Assert.Equal("wms.stock.insufficient", cut.Code);
        Assert.Equal("No hay suficiente saldo en la ubicación de origen.", cut.Message);
        Assert.Equal(["locationCode", "lotCode", "variantId"], cut.ProblemExtensions.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("A-01-02", cut.ProblemExtensions["locationCode"]);
        Assert.Equal(variant, cut.ProblemExtensions["variantId"]);
        Assert.Equal("L-1", cut.ProblemExtensions["lotCode"]);
    }
}
