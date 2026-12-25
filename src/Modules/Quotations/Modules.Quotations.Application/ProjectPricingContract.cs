using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Application;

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
    string? PricesCurrency)
{
    /// <summary>
    /// El día del mes en que se corta el cobro por horas (tarjeta 637): de 1 a 28 y sólo con <c>billingMode: "Executed"</c>; <c>null</c>
    /// es el último día del mes y <b>ausente conserva el guardado</b>, que es lo que deja al frontend anterior, que no lo manda, sin
    /// borrar el que ya se acordó. Por eso es un <see cref="JsonElement"/> y propiedad, no un <c>int?</c> ni un parámetro del
    /// constructor (mismo motivo que <c>CreateQuotationRequest.OperationCityId</c>): ausente y <c>null</c> llegarían iguales, y el
    /// exportador de OpenAPI responde 500 con un <see cref="JsonElement"/> por defecto en el constructor. Un valor que no es un
    /// entero, fuera de rango o con un cobro fijo es 422 <c>validation.failed</c> en <c>cutDay</c>. <see cref="JsonFieldTypeAttribute"/>
    /// es lo que hace que el OpenAPI lo publique como entero.
    /// </summary>
    [JsonFieldType(typeof(int))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement CutDay { get; init; }

    /// <summary>
    /// Si el trabajo espera el anticipo, el hito que se cobra al aprobar (tarjeta 637). <c>true</c> sin un hito de ese tipo es 422
    /// <c>validation.failed</c> en <c>advanceRequired</c>; <c>false</c> se acepta siempre. Nulo o ausente conserva el guardado: el
    /// contrato sólo le da significado a <c>null</c> en <c>cutDay</c>.
    /// </summary>
    public bool? AdvanceRequired { get; init; }
}

public sealed record ProjectRoleRateRequest(Guid? RoleId, decimal? HourlyRate);

public sealed record ProjectPhasePriceRequest(Guid? Id, bool? Optional, decimal? Price);

public sealed record ProjectItemPriceRequest(Guid? Id, Guid? ServiceTypeId, decimal? Value);

public sealed record ProjectSupportRequest(int? Days, decimal? Price, Guid? ServiceTypeId);

/// <summary>Un hito: <c>Trigger</c> es <c>Approval</c>, <c>PhaseDelivery</c> (con <c>PhaseId</c>), <c>Closing</c> o <c>Date</c> (con
/// <c>Date</c>) y <c>Unit</c> es <c>Percent</c> (dos decimales, sobre el total antes de IVA) o <c>Amount</c>.</summary>
public sealed record ProjectMilestoneRequest(
    Guid? Id, string? Name, string? Trigger, Guid? PhaseId, DateOnly? Date, string? Unit, decimal? Amount);

/// <summary>Lo que muestra al cliente la vista que se envía.</summary>
public sealed record SaveProjectClientViewRequest(bool? ShowPhasePrices, bool? ShowHours)
{
    /// <summary>Si el cliente ve la duración de cada fase y el total. Ausente o nulo conserva lo guardado (apagado si nunca se prendió):
    /// un cliente anterior que no manda la clave no la apaga.</summary>
    public bool? ShowSchedule { get; init; }
}
