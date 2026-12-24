using Modules.Invoicing.Infrastructure.Persistence;

namespace Modules.Invoicing.UnitTests;

/// <summary>El candado de factura usa un espacio propio (20261118 ya es de Shopify) y la clave es el uuid del pedido tal como lo formatea
/// Postgres, así un candado tomado desde SQL crudo con <c>order_id::text</c> es el mismo. El número no cambió al mudarse de módulo: no hay
/// ventana en que dos versiones tomen candados distintos para el mismo pedido.</summary>
public sealed class InvoiceLockTests
{
    [Fact]
    public void TheNamespaceIsItsOwn() => Assert.Equal(20261119, InvoiceLock.Namespace);

    [Fact]
    public void TheKeyIsThePostgresTextOfTheOrderId()
    {
        var orderId = Guid.Parse("0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b");

        Assert.Equal("0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b", InvoiceLock.Key(orderId));
    }
}
