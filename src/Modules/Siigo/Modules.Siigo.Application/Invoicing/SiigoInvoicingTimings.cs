namespace Modules.Siigo.Application.Invoicing;

/// <summary>
/// Spec 2026-12-15 §2, «Plazos por proveedor»: los plazos con que Siigo declara su emisión de facturas. Facturación electrónica los copia a
/// cada factura al crearla (<c>InvoiceTimings</c>); Siigo no referencia ese módulo, así que el adaptador de Bootstrapper los traduce.
/// <para>Si subes un plazo de las llamadas a Siigo, <c>SiigoTimeoutBudgetTests</c> falla: ajusta también el lease del worker de las
/// tandas.</para>
/// </summary>
/// <param name="SafeResendWindow">Una factura sin respuesta de más de esto no se reenvía sola: la documentación de Siigo no dice cuánto
/// recuerda la clave de idempotencia y pasado ese tiempo reenviar puede duplicar.</param>
/// <param name="SendLease">Cuánto dura el reclamo de un envío en curso. Cubre el peor caso de un pedido, con cada llamada hasta su plazo
/// (autenticar, buscar y crear el cliente, autenticar, la factura y la del flete).</param>
/// <param name="MissingResolutionDelay">Cuánto hay que esperar desde el último envío sin respuesta para declarar que la factura no
/// existe: Siigo puede seguir procesándola después de que QEP deja de esperar.</param>
public sealed record SiigoInvoicingTimings(TimeSpan SafeResendWindow, TimeSpan SendLease, TimeSpan MissingResolutionDelay)
{
    public static SiigoInvoicingTimings Value { get; } = new(TimeSpan.FromHours(24), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10));
}
