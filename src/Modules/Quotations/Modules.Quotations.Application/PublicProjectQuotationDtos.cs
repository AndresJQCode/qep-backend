namespace Modules.Quotations.Application;

/// <summary>
/// Lo que la página pública del cliente muestra de una cotización de proyecto (spec 2026-12-15 de envío, D-7). Notas BFF:
/// <list type="bullet">
/// <item><c>Quotation</c> es la misma vista del cliente de la consola y del PDF (<see cref="ProjectClientViewDto"/>): por construcción
/// no tiene dónde poner tarifas, sugerido, roles, comentarios, lo que pidió el cliente, el estimador ni los tipos de servicio. Con la
/// aprobación hecha lee los montos congelados.</item>
/// <item><c>State</c> es <c>Open</c> (se puede aprobar) o <c>Approved</c> (sólo lectura, con <c>Approval</c>): la página decide qué
/// botón dibuja sin conocer el estado del backend. Una cotización cerrada (editada, reenviada, anulada, vencida) no llega acá: es el
/// 409 <c>quotation.approval.closed</c>, que no dice por qué.</item>
/// <item><c>Approval</c> no lleva el medio ni quién la registró: en esta página siempre fue el enlace. <c>AcceptedOptionalPhaseIds</c>
/// viaja siempre, vacía si no aceptó ninguna.</item>
/// <item><c>LogoUrl</c> es la URL pública del logo de la empresa, o <c>null</c> sin logo publicado.</item>
/// <item><c>Regional</c> es el formato regional guardado de la empresa (zona, patrón de fecha y separadores de número): la página no
/// tiene sesión ni <c>/auth/me</c>, y sin esto formatearía fechas y montos con los defaults colombianos aunque la empresa use otro. Es
/// <c>null</c> sólo si la empresa no tiene fila de configuración, y entonces la página cae a sus defaults. No lleva la moneda por
/// defecto: la del documento viaja en <c>Quotation.Currency</c> y la por defecto sería la equivocada en una cotización en otra moneda.</item>
/// </list>
/// </summary>
public sealed record PublicProjectQuotationDto(
    string TenantName,
    string? LogoUrl,
    string State,
    ProjectClientViewDto Quotation,
    PublicProjectApprovalDto? Approval,
    PublicProjectRegionalFormatDto? Regional = null);

/// <summary>El formato regional de la empresa tal como está guardado: zona horaria IANA, patrón de fecha (<c>dd/MM/yyyy</c>) y formato
/// de número (<c>1.234,56</c>). Sin respaldo propio: publica lo guardado.</summary>
public sealed record PublicProjectRegionalFormatDto(string TimeZone, string DateFormat, string NumberFormat);

public sealed record PublicProjectApprovalDto(DateOnly ApprovedOn, IReadOnlyList<Guid> AcceptedOptionalPhaseIds);

/// <summary>El cuerpo de consultar: el token va en el cuerpo, nunca en la ruta (no queda en los logs de acceso).</summary>
public sealed record PublicProjectLookupRequest(string? Token);

/// <summary>El cuerpo de aprobar: el token y las fases opcionales que el cliente acepta (vacía si ninguna; viaja siempre).</summary>
public sealed record PublicProjectApproveRequest(string? Token, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds);

/// <summary>El cuerpo de la vista previa: el mismo que aprobar, porque calcula lo que quedaría al aprobar con esa selección.</summary>
public sealed record PublicProjectPreviewRequest(string? Token, IReadOnlyList<Guid>? AcceptedOptionalPhaseIds);

/// <summary>
/// El total que quedaría al aprobar por el enlace con las fases opcionales que el cliente marcó, sin escribir nada (tarjeta 529). Nota BFF:
/// <c>Totals</c> es el <see cref="ProjectClientTotalsDto"/> de la página (<c>base</c>, <c>tax</c>, <c>total</c>, <c>totalWithOptional</c>) y
/// no el de la consola con IVA gravado y sugerido: la página la dibuja y reemplaza un objeto por otro de la misma forma cada vez que el
/// cliente marca o desmarca una casilla, sin calcular el IVA por fase en el navegador y sin que salga a un anónimo nada interno (tarifas
/// ni sugerido).
/// </summary>
public sealed record PublicProjectQuotationPreviewDto(ProjectClientTotalsDto Totals);
