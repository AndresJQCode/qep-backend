namespace Modules.Quotations.Application;

// Spec 2026-12-15 de precio. Los cuerpos llegan con todos los campos nulos para que un cuerpo incompleto sea un 422 de campo y no un error
// de lectura del JSON. Los enums viajan por nombre (el diccionario lo tiene el frontend).

/// <summary>
/// El precio que guarda el líder y que la vista previa calcula sin escribir (mismo cuerpo, mismas reglas). <c>Phases</c> e <c>Items</c>
/// son exactamente los del alcance: el líder cambia si una fase es opcional y su precio, y el tipo de servicio y el valor de cada ítem;
/// un valor ausente lo reparte el backend en proporción al sugerido. <c>Rates</c> son las tarifas que se congelan (la pantalla las
/// precarga con <c>pricing.rates</c>). <c>PricesCurrency</c> es la moneda en la que el líder escribió los precios: si no es la del
/// documento que queda, es <c>validation.failed</c> en ese campo, porque convertir cambiaría lo que el cliente va a pagar. La empresa
/// facturadora (<c>BillingAccount</c>) es la forma de siempre; sin ella no hay país, IVA ni retenciones, y «lista» la exige.
/// </summary>
public sealed record SaveProjectPricingRequest(
    string? PricingMode,
    decimal? GlobalPrice,
    Guid? DefaultServiceTypeId,
    string? BillingMode,
    IReadOnlyList<ProjectRoleRateRequest?>? Rates,
    IReadOnlyList<ProjectPhasePriceRequest?>? Phases,
    IReadOnlyList<ProjectItemPriceRequest?>? Items,
    ProjectSupportRequest? Support,
    IReadOnlyList<ProjectMilestoneRequest?>? Milestones,
    QuotationBillingAccountRequest? BillingAccount,
    DateOnly? ValidUntil,
    string? PricesCurrency);

public sealed record ProjectRoleRateRequest(Guid? RoleId, decimal? HourlyRate);

public sealed record ProjectPhasePriceRequest(Guid? Id, bool? Optional, decimal? Price);

public sealed record ProjectItemPriceRequest(Guid? Id, Guid? ServiceTypeId, decimal? Value);

public sealed record ProjectSupportRequest(int? Days, decimal? Price, Guid? ServiceTypeId);

/// <summary>Un hito: <c>Trigger</c> es <c>Approval</c>, <c>PhaseDelivery</c> (con <c>PhaseId</c>), <c>Closing</c> o <c>Date</c> (con
/// <c>Date</c>) y <c>Unit</c> es <c>Percent</c> (dos decimales, sobre el total antes de IVA) o <c>Amount</c>.</summary>
public sealed record ProjectMilestoneRequest(
    Guid? Id, string? Name, string? Trigger, Guid? PhaseId, DateOnly? Date, string? Unit, decimal? Amount);

/// <summary>Lo que muestra al cliente la vista que se envía.</summary>
public sealed record SaveProjectClientViewRequest(bool? ShowPhasePrices, bool? ShowHours);
