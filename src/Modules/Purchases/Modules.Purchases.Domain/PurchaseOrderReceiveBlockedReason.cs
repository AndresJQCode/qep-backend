namespace Modules.Purchases.Domain;

/// <summary>
/// Por qué una orden confirmada no ofrece «Recibir» (tarjeta 613). Viaja por su nombre en <c>receiveBlockedReason</c>. Hoy hay un
/// solo motivo; el recibir con el WMS no es uno de ellos: ese lo dice <c>allowedActions</c>.
/// </summary>
public enum PurchaseOrderReceiveBlockedReason
{
    /// <summary>La orden tiene líneas confirmadas sin producto propio: se vinculan antes de recibir.</summary>
    UnlinkedLines,
}
