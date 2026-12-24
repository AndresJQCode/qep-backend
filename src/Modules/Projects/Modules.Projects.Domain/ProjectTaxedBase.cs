namespace Modules.Projects.Domain;

/// <summary>Una tasa gravada y la base que le toca (tarjeta 731): el gemelo de la de Cotizaciones, congelada en el plan al aprobar y en el cobro
/// al marcarlo. La exenta no se guarda.</summary>
public sealed record ProjectTaxedBase(int TaxPercentage, decimal Base);
