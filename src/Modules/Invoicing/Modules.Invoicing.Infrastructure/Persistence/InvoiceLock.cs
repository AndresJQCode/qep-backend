namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>La clave de dos partes del candado de factura por pedido (los namespaces de dos claves están en
/// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>). Es el mismo par que tomaba el módulo anterior de las facturas
/// (<c>20261119</c>, <c>hashtext(orderId)</c>): ninguna ventana en que dos versiones del backend tomen candados distintos para el mismo
/// pedido.</summary>
internal static class InvoiceLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.OrderInvoice;

    /// <summary>El texto que entra en <c>hashtext</c>: el uuid como lo formatea Postgres.</summary>
    public static string Key(Guid orderId) => orderId.ToString("D");
}
