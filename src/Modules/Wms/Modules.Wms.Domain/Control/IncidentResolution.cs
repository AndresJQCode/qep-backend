namespace Modules.Wms.Domain.Control;

/// <summary>Cómo se resolvió una novedad (spec §8.3). Se persiste por nombre; no se renombra. Las resoluciones que ponen o sacan
/// stock (devolver, dar de baja, reubicar, contar, ajustar) llegan con su corte.</summary>
public enum IncidentResolution
{
    /// <summary>Se acepta lo que el operario declaró: no cambia nada en el ledger.</summary>
    Accept,

    /// <summary>Se acepta la acción que llegó sin lease y se aplica al ledger.</summary>
    AcceptIntoStock,

    /// <summary>Lo que está en cuarentena o dañado vuelve al proveedor (<c>→ SUPPLIER</c>); exige nota.</summary>
    ReturnToSupplier,

    /// <summary>Lo dañado se da de baja (<c>→ ADJUSTMENT</c>, motivo <c>WriteOff</c>); exige nota.</summary>
    WriteOff,

    /// <summary>Se completa el lote de una <c>LotMissing</c> y la cantidad se asienta.</summary>
    CompleteLot,

    /// <summary>Spec T7 §5.5 (D-5): un pedido de salida que cambió en Quotations rehace su foto con las líneas nuevas; lo que sobra vuelve a
    /// almacenamiento y lo que falta se asigna otra vez.</summary>
    Adjust,
}
