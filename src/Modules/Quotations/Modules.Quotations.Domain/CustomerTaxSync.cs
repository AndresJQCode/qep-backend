namespace Modules.Quotations.Domain;

/// <summary>Lo que cambió al traer los datos tributarios vigentes del cliente, para el historial (spec 901 §3.3).</summary>
/// <param name="VatSurplus">El valor nuevo; null si no cambió.</param>
/// <param name="Added">Las tasas que entraron a la fuente del cliente.</param>
/// <param name="Removed">Las que salieron, con su porcentaje como estaba.</param>
public sealed record CustomerTaxSync(
    bool? VatSurplus, IReadOnlyList<WithholdingRate> Added, IReadOnlyList<WithholdingRate> Removed);
