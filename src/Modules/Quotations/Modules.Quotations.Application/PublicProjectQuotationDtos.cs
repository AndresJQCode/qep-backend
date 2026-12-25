namespace Modules.Quotations.Application;

/// <summary>
/// Lo que la página pública del cliente muestra de una cotización de proyecto (spec 2026-12-15 de envío, D-7). Notas BFF:
/// <list type="bullet">
/// <item><c>Quotation</c> es la misma vista del cliente de la consola y del PDF (<see cref="ProjectClientViewDto"/>): por construcción
/// no tiene dónde poner tarifas, sugerido, roles, comentarios, lo que pidió el cliente, el estimador ni los tipos de servicio. Con la
/// aprobación hecha lee los montos congelados.</item>
/// <item><c>State</c> es <c>Open</c> (se puede aprobar, pedir cambios o rechazar), <c>Approved</c> (sólo lectura, con
/// <c>Approval</c>) o <c>Rejected</c> (sólo lectura, el cliente la rechazó por este enlace): la página decide qué botón dibuja sin
/// conocer el estado del backend. Una cotización cerrada (editada, reenviada, anulada, vencida) no llega acá: es el 409
/// <c>quotation.approval.closed</c>, que no dice por qué. Con <c>Open</c>, pedir cambios todavía puede responder 409
/// <c>quotation.approval.changes_limit_reached</c> si el enlace llegó a su tope (tarjeta 813): el cupo no viaja aquí porque un cliente
/// normal no lo alcanza, y la página sigue sirviendo para aprobar o rechazar.</item>
/// <item><c>ClientResponse</c> es la última respuesta vigente del cliente (spec 792), o <c>null</c>: con cambios pedidos la página
/// sigue en <c>Open</c> y la muestra; aprobada siempre es <c>null</c>.</item>
/// <item><c>Approval</c> no lleva el medio ni quién la registró: en esta página siempre fue el enlace. <c>AcceptedOptionalPhaseIds</c>
/// viaja siempre, vacía si no aceptó ninguna.</item>
/// <item><c>LogoUrl</c> es la URL pública del logo de la empresa, o <c>null</c> sin logo publicado.</item>
/// <item><c>Regional</c> es el formato regional guardado de la empresa (zona, patrón de fecha y separadores de número): la página no
/// tiene sesión ni <c>/auth/me</c>, y sin esto formatearía fechas y montos con los defaults colombianos aunque la empresa use otro. Siempre
/// viaja: una empresa cuya fila no existe no tiene página que servir (404 uniforme), así que la página no necesita defaults. No lleva la moneda por
/// defecto: la del documento viaja en <c>Quotation.Currency</c> y la por defecto sería la equivocada en una cotización en otra moneda.</item>
/// </list>
/// </summary>
public sealed record PublicProjectQuotationDto(
    string TenantName,
    string? LogoUrl,
    string State,
    ProjectClientViewDto Quotation,
    PublicProjectApprovalDto? Approval,
    ProjectClientResponseDto? ClientResponse,
    PublicProjectRegionalFormatDto Regional);

/// <summary>El formato regional de la empresa tal como está guardado: zona horaria IANA, patrón de fecha (<c>dd/MM/yyyy</c>) y formato
/// de número (<c>1.234,56</c>). Sin respaldo propio: publica lo guardado.</summary>
public sealed record PublicProjectRegionalFormatDto(string TimeZone, string DateFormat, string NumberFormat);

public sealed record PublicProjectApprovalDto(DateOnly ApprovedOn, IReadOnlyList<Guid> AcceptedOptionalPhaseIds);

/// <summary>El cuerpo de consultar: el token va en el cuerpo, nunca en la ruta (no queda en los logs de acceso).</summary>
public sealed record PublicProjectLookupRequest(string? Token);

/// <summary>El cuerpo de aprobar y el de su vista previa (la vista previa calcula lo que quedaría al aprobar con esa selección): el token y
/// las fases opcionales que el cliente acepta (vacía si ninguna; viaja siempre).</summary>
public sealed record PublicProjectApproveRequest(string? Token, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds);

/// <summary>El cuerpo de pedir cambios: el token y el texto del cliente, obligatorio (422 en <c>comment</c>).</summary>
public sealed record PublicProjectChangesRequest(string? Token, string? Comment);

/// <summary>El cuerpo de rechazar: el token y el motivo, opcional.</summary>
public sealed record PublicProjectRejectRequest(string? Token, string? Reason);

/// <summary>
/// El total que quedaría al aprobar por el enlace con las fases opcionales que el cliente marcó, sin escribir nada (tarjeta 529). Nota BFF:
/// <c>Totals</c> es el <see cref="ProjectClientTotalsDto"/> de la página (<c>base</c>, <c>tax</c>, <c>total</c>, <c>totalWithOptional</c> y
/// <c>totalBusinessDays</c>, que suma las opcionales marcadas) y no el de la consola con IVA gravado y sugerido: la página la dibuja y reemplaza un objeto por otro de la misma forma cada vez que el
/// cliente marca o desmarca una casilla, sin calcular el IVA por fase en el navegador y sin que salga a un anónimo nada interno (tarifas
/// ni sugerido).
/// </summary>
public sealed record PublicProjectQuotationPreviewDto(ProjectClientTotalsDto Totals);
