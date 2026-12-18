namespace Modules.Purchases.Domain;

/// <summary>
/// Spec 2026-12-18 (rama 2): el envío y las retenciones que el usuario escribe a mano en una orden a un proveedor externo. Son
/// montos, no cuentas: el sistema no calcula el IVA del envío ni la retención, sólo los suma (R2). Se guardan en las mismas
/// columnas y en la misma tabla de desglose que la foto del mayorista en una orden vinculada (rama 1).
/// </summary>
/// <param name="FreightSubtotal">Envío sin IVA, tal como se escribió.</param>
/// <param name="FreightTax">IVA del envío, tal como se escribió.</param>
/// <param name="Withholdings">Desglose por tasa (nombre, %, base, monto) en el orden escrito; vacío si no hay retenciones.</param>
public sealed record ManualCharges(
    decimal FreightSubtotal,
    decimal FreightTax,
    IReadOnlyList<WholesalerWithholding> Withholdings);
