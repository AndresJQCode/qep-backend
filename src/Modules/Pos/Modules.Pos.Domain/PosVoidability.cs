namespace Modules.Pos.Domain;

/// <summary>
/// Describe el estado de la venta, no al que pregunta (spec, endpoint 9): sin pos.sale.void la
/// pantalla no dibuja la acción. La caja no pesa: una venta de una caja cerrada también se anula,
/// sin tocar su arqueo (spec 2026-12-08).
/// </summary>
public static class PosVoidability
{
    public const string AlreadyVoided = "AlreadyVoided";

    public static (bool Voidable, string? BlockedReason) For(PosSaleStatus status) =>
        status == PosSaleStatus.Voided ? (false, AlreadyVoided) : (true, null);
}
