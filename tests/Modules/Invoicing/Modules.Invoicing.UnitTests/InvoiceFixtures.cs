using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// El proveedor y los plazos con que nacen las facturas de las pruebas de dominio. Los valores son los que tenían las constantes de la
/// factura antes de que cada proveedor declarara las suyas (24 h, 8 min, 10 min), así que las pruebas movidas siguen esperando los mismos
/// números.
/// </summary>
internal static class InvoiceFixtures
{
    public const string Provider = "fake";

    public static readonly InvoiceTimings Timings =
        new(TimeSpan.FromHours(24), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10));
}
