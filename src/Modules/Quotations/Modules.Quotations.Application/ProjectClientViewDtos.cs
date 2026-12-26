namespace Modules.Quotations.Application;

// Spec 2026-12-15 de precio. Las APIs de este repo se construyen como backend for frontend: cada forma se decide por lo que la pantalla
// necesita dibujar, y el motivo se escribe en el DTO.

/// <summary>
/// Lo que ve el cliente de una cotización con plan: la pantalla 5 del prototipo, el PDF y, en la rebanada 6, la página pública. Notas
/// BFF:
/// <list type="bullet">
/// <item>Es lo que el backend manda y nada más: **nunca** tarifas, sugerido, roles, comentarios, lo que pidió el cliente, el estimador,
/// las tareas ni los tipos de servicio. Esconderlos en la pantalla no alcanza porque el cliente vería la respuesta, así que este DTO ni
/// siquiera tiene dónde ponerlos.</item>
/// <item><c>Phases[].Price</c> y <c>Phases[].Hours</c> son <c>null</c> cuando <c>Settings</c> los oculta, salvo el precio de una fase
/// opcional, que viaja siempre: el cliente lo necesita para aceptarla. <c>Items[].Hours</c> sigue a <c>ShowHours</c>.
/// <c>Phases[].DurationBusinessDays</c> y <c>Totals.TotalBusinessDays</c> son <c>null</c> mientras <c>ShowSchedule</c> esté apagado.</item>
/// <item>Los hitos traen su base, su IVA y su total ya calculados; <c>Support</c> viaja siempre (en cero sin soporte) y
/// <c>Totals.TotalWithOptional</c> es antes de IVA con las fases opcionales, mientras <c>Totals.Total</c> es con IVA y sin ellas.</item>
/// <item>Sin logo (D-11): la consola ya lo dibuja en su marco y el PDF lo toma del tenant; lo suma la página pública.</item>
/// </list>
/// </summary>
public sealed record ProjectClientViewDto(
    Guid QuotationId,
    string QuotationNumber,
    string ProjectName,
    string CompanyName,
    string? CustomerName,
    DateOnly? ValidUntil,
    string Currency,
    string PricingMode,
    string BillingMode,
    IReadOnlyList<ProjectClientPhaseDto> Phases,
    IReadOnlyList<ProjectClientItemDto> Items,
    string Assumptions,
    string Exclusions,
    IReadOnlyList<ProjectClientMilestoneDto> Milestones,
    ProjectClientSupportDto Support,
    ProjectClientTotalsDto Totals,
    ProjectClientViewSettingsDto Settings,
    long Version);

/// <param name="DurationBusinessDays">Los días hábiles que dura la fase; nulo con <c>Settings.ShowSchedule</c> apagado o sin duración.
/// Una opcional sin elegir la trae igual: el cliente la necesita para decidir.</param>
public sealed record ProjectClientPhaseDto(
    Guid Id, string Name, bool Optional, decimal? Price, decimal? Hours, IReadOnlyList<ProjectClientItemDto> Items,
    int? DurationBusinessDays);

public sealed record ProjectClientItemDto(Guid Id, string Text, string? Detail, decimal? Hours);

/// <summary>Un cobro del plan de pagos. <c>Trigger</c> viaja por nombre (<c>Approval</c>, <c>PhaseDelivery</c>, <c>Closing</c>,
/// <c>Date</c>) y <c>PhaseName</c> es el nombre de la fase de una entrega, para que la pantalla no la busque.</summary>
public sealed record ProjectClientMilestoneDto(
    Guid Id,
    string Name,
    string Trigger,
    string? PhaseName,
    DateOnly? Date,
    decimal Base,
    decimal TaxAmount,
    decimal Total);

public sealed record ProjectClientSupportDto(int Days, decimal? Price, decimal TaxAmount);

/// <summary><c>TotalBusinessDays</c> va dentro de los totales porque <c>preview</c> devuelve sólo este objeto y la página lo reemplaza
/// cada vez que el cliente marca una fase. Es la suma de las fases incluidas, una tras otra; nulo (nunca 0 ni una suma parcial) con
/// <c>Settings.ShowSchedule</c> apagado, si falta la duración de una incluida o si no hay ninguna.</summary>
public sealed record ProjectClientTotalsDto(
    decimal Base, decimal Tax, decimal Total, decimal TotalWithOptional, int? TotalBusinessDays);

public sealed record ProjectClientViewSettingsDto(bool ShowPhasePrices, bool ShowHours, bool ShowSchedule);
