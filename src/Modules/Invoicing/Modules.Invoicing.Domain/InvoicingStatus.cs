namespace Modules.Invoicing.Domain;

/// <summary>El estado de facturación de una empresa tal como la pantalla lo pinta. Viaja con su nombre.</summary>
public enum InvoicingStatus
{
    /// <summary>Tiene proveedor y no le falta ningún paso: «Lista para facturar».</summary>
    Ready,

    /// <summary>Tiene proveedor y le faltan pasos: «Faltan N pasos».</summary>
    Incomplete,

    /// <summary>No tiene proveedor: «No factura».</summary>
    NotInvoicing,
}

/// <summary>La regla del estado: sin proveedor no factura (aunque haya pasos pendientes de una conexión vieja); con pasos faltantes
/// está incompleta; si no, lista.</summary>
public static class InvoicingStatusRule
{
    public static InvoicingStatus Of(bool invoices, IReadOnlyList<string> missingSteps)
    {
        ArgumentNullException.ThrowIfNull(missingSteps);
        if (!invoices)
        {
            return InvoicingStatus.NotInvoicing;
        }

        return missingSteps.Count > 0 ? InvoicingStatus.Incomplete : InvoicingStatus.Ready;
    }
}
