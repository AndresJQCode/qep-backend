namespace Modules.Invoicing.Domain;

/// <summary>
/// Los plazos que cada proveedor de facturación declara y que la factura guarda al nacer (spec 2026-12-15 §2, «Plazos por proveedor»).
/// Viven en el dominio porque <see cref="Invoice"/> los lleva en su fila: la regla de un reenvío vale con los plazos que tenía el
/// proveedor cuando se mandó la clave, aunque la empresa cambie de proveedor después. <see cref="Invoice.PendingFor"/> exige que los
/// tres sean positivos.
/// </summary>
/// <param name="SafeResendWindow">Cuánto tiempo, desde que se creó la fila, un reenvío con la misma clave no puede duplicar. Pasado,
/// la factura no se reenvía sola y la resuelve una persona.</param>
/// <param name="SendLease">Cuánto dura el reclamo de un envío en curso: cubre el peor caso de un pedido, con cada llamada hasta su
/// plazo.</param>
/// <param name="MissingResolutionDelay">Cuánto hay que esperar desde el último envío sin respuesta para aceptar «no existe».</param>
public sealed record InvoiceTimings(TimeSpan SafeResendWindow, TimeSpan SendLease, TimeSpan MissingResolutionDelay);
