namespace Modules.Purchases.Domain;

/// <summary>
/// Foto de los totales del pedido del mayorista que llega con la aprobación (spec 2026-12-17 rama 1 R1): envío, excedente
/// de IVA, retenciones y su desglose. Purchases la guarda y no la recalcula (R2): los totales de la orden de compra y del
/// pedido tienen que coincidir, y la fuente es el pedido del mayorista. Una aprobación publicada antes del cambio no trae
/// esta foto y la orden se lee con envío y retenciones en 0 (R6).
/// </summary>
/// <param name="FreightSubtotal">Subtotal del envío del pedido, sin IVA.</param>
/// <param name="FreightTaxAmount">IVA del envío; 0 cuando hay excedente de IVA.</param>
/// <param name="VatSurplus">El cliente del mayorista pidió excedente de IVA: el encabezado lleva el IVA en 0.</param>
/// <param name="RetentionAmount">Total de las retenciones aplicadas.</param>
/// <param name="Withholdings">Desglose por tasa (nombre, base, %, monto); vacío si el pedido no tenía retenciones.</param>
public sealed record WholesalerApprovalHeader(
    decimal FreightSubtotal,
    decimal FreightTaxAmount,
    bool VatSurplus,
    decimal RetentionAmount,
    IReadOnlyList<WholesalerWithholding> Withholdings)
{
    /// <summary>La foto de una aprobación que no la trae: todo en cero y sin desglose (R6).</summary>
    public static WholesalerApprovalHeader Empty { get; } = new(0m, 0m, false, 0m, []);
}

/// <summary>
/// Una retención del desglose que viaja con la aprobación (nombre, base, %, monto), tal cual la reporta
/// <c>Order.WithholdingVerdicts</c> del pedido del mayorista. Se guarda en la orden de compra para el detalle, el PDF y el
/// correo; es foto, no se recalcula.
/// </summary>
public sealed record WholesalerWithholding(string Name, decimal TaxRatePercent, decimal Base, decimal Amount);