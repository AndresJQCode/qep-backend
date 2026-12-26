namespace Modules.Projects.Application;

// Las APIs de este módulo son backend for frontend: la forma de cada respuesta es la que la pantalla de configuración dibuja, y el
// motivo de cada decisión discutible va en el DTO, porque desde acá no se ve la pantalla que la obligó.

/// <summary>
/// Una fila de la tabla de roles. <c>HourlyRate</c> viaja <c>null</c> (no se omite) sin <c>projects.manage</c>: la tarifa es dato
/// comercial sensible y la pantalla no debe poder mostrarla aunque quisiera; con <c>null</c> dibuja la celda vacía sin conocer el
/// permiso. <c>Rates</c> (tarjeta 713) son todas las tarifas del rol, una por moneda y en el orden del catálogo de monedas, para que la pantalla dibuje una
/// columna por moneda sin conocer el orden; <c>null</c> sin <c>projects.manage</c>, por la misma razón que <c>HourlyRate</c>. <c>HourlyRate</c> es la tarifa
/// en la moneda de la empresa (lo que la pantalla de antes ya mostraba) y es <c>null</c> si el rol no tiene una en esa moneda: nunca se rellena con
/// la de otra. <c>QuotationCount</c> es cuántas cotizaciones con plan no anuladas usan el rol (spec 2026-12-15, D-17): lo cuenta
/// el servidor porque la pantalla no ve las cotizaciones, y viaja con o sin <c>projects.manage</c> (no es dato comercial). La lista llega en el orden guardado y con los archivados, que son los que se restauran.
/// </summary>
public sealed record ProjectRoleDto(
    Guid Id, string Name, decimal? HourlyRate, IReadOnlyList<RoleRateDto>? Rates, bool Archived, int QuotationCount);

/// <summary>La tarifa por hora de un rol en una moneda.</summary>
public sealed record RoleRateDto(string Currency, decimal HourlyRate);

/// <summary>
/// El cuerpo de <c>PUT /roles</c> tal como llega por el cable: todo anulable para que su ausencia sea un <c>validation.failed</c> con
/// el campo y no un 400 del binding. La lista viaja entera y en orden (es lo que la pantalla repinta); el <c>Id</c> de un rol nuevo lo
/// genera la pantalla, así la fila se identifica antes de guardar.
/// </summary>
public sealed record ReplaceProjectRolesRequest(IReadOnlyList<ProjectRoleRequest?>? Roles);

/// <summary>
/// Un rol del cuerpo de <c>PUT /roles</c>. <c>Rates</c> (tarjeta 713), cuando viene, manda: reemplaza todas las tarifas del rol y <c>HourlyRate</c> se
/// ignora. Sin <c>Rates</c> (la pantalla de antes), <c>HourlyRate</c> es obligatorio, cambia sólo la tarifa en la moneda de la empresa y conserva las
/// demás: así guardar desde esa pantalla no borra las tarifas en otras monedas.
/// </summary>
public sealed record ProjectRoleRequest(
    Guid? Id, string? Name, decimal? HourlyRate, bool? Archived, IReadOnlyList<RoleRateRequest?>? Rates = null);

/// <summary>Una tarifa del cuerpo: todo anulable para que su ausencia sea un 422 con campo y no un valor por defecto.</summary>
public sealed record RoleRateRequest(string? Currency, decimal? HourlyRate);

/// <summary>El cuerpo de <c>POST</c> y <c>PUT /service-types</c>: todo anulable para que su ausencia sea un <c>validation.failed</c> con el campo.</summary>
public sealed record ServiceTypeWriteRequest(string? Name, Guid? VariantId, bool? IsDefault);

/// <summary>
/// Un tipo de servicio tal como la pantalla lo dibuja. El IVA (<c>TaxPercentage</c>, <c>TaxKind</c>) y el código de Siigo son de sólo
/// lectura y salen del catálogo vigente, no de una copia: una copia quedaría vieja al cambiar la tasa o el vínculo, y el formulario no
/// los edita. <c>SiigoCode</c> es <c>null</c> sin el módulo invoicing o sin vínculo. Si la variante ya no existe, nombre y código salen de la
/// foto guardada, el IVA es <c>null</c> y <c>VariantAvailable</c> es <c>false</c>: la pantalla marca el tipo sin buscar la variante.
/// <c>VariantAvailable</c> es falso también con la variante desactivada o que dejó de ser servicio. La lista va por nombre sin distinguir
/// mayúsculas y con los archivados, que son los que se restauran.
/// </summary>
public sealed record ServiceTypeDto(
    Guid Id,
    string Name,
    Guid ProductId,
    Guid VariantId,
    string VariantName,
    string VariantCode,
    int? TaxPercentage,
    string? TaxKind,
    string? SiigoCode,
    bool IsDefault,
    bool VariantAvailable,
    bool Archived);

/// <summary>
/// El cuerpo de <c>POST</c> y <c>PUT /scope-templates</c>. Todo anulable, las listas también: su ausencia es un <c>validation.failed</c>
/// con la ruta del campo (<c>Content.Phases[0].Items[1].Estimates[0].Hours</c>) y no un 400 del binding; las listas ausentes valen vacías.
/// La plantilla se reemplaza entera en cada guardado, como los roles.
/// </summary>
public sealed record ScopeTemplateWriteRequest(string? Name, ScopeTemplateContentRequest? Content);

public sealed record ScopeTemplateContentRequest(
    IReadOnlyList<ScopePhaseRequest?>? Phases,
    IReadOnlyList<ScopeItemRequest?>? Items,
    string? Assumptions,
    string? Exclusions);

/// <summary><c>DurationBusinessDays</c> son los días hábiles de la fase, de 1 a 1000 o nulo. La plantilla se reemplaza entera y sus
/// fases no tienen id con que conservar nada: ausente es nulo.</summary>
public sealed record ScopePhaseRequest(
    string? Name, bool? Optional, IReadOnlyList<ScopeItemRequest?>? Items, int? DurationBusinessDays = null);

public sealed record ScopeItemRequest(string? Text, string? Detail, IReadOnlyList<ScopeEstimateRequest?>? Estimates);

public sealed record ScopeEstimateRequest(Guid? RoleId, decimal? Hours);

/// <summary>
/// Una fila de la lista de plantillas. Trae <c>PhaseCount</c> e <c>ItemCount</c> para que la lista dibuje «3 fases · 12 ítems» sin pedir
/// el detalle de cada una. Nunca precios: la plantilla sólo guarda horas por rol, y el precio sale de la tarifa al cotizar.
/// </summary>
public sealed record ScopeTemplateSummaryDto(Guid Id, string Name, int PhaseCount, int ItemCount);

/// <summary>El detalle: la misma forma del cuerpo, con las listas siempre presentes (vacías, nunca <c>null</c>) y supuestos y
/// exclusiones como texto (<c>""</c> si no hay), para que el formulario repinte sin comprobar nulos.</summary>
public sealed record ScopeTemplateDto(Guid Id, string Name, ScopeTemplateContentDto Content);

public sealed record ScopeTemplateContentDto(
    IReadOnlyList<ScopePhaseDto> Phases,
    IReadOnlyList<ScopeItemDto> Items,
    string Assumptions,
    string Exclusions);

public sealed record ScopePhaseDto(string Name, bool Optional, IReadOnlyList<ScopeItemDto> Items, int? DurationBusinessDays);

public sealed record ScopeItemDto(string Text, string? Detail, IReadOnlyList<ScopeEstimateDto> Estimates);

public sealed record ScopeEstimateDto(Guid RoleId, decimal Hours);
