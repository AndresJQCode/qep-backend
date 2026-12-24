namespace Modules.Projects.Application;

// Backend for frontend: el motivo de cada decisión discutible va acá, porque desde el servidor no se ve la pantalla que la obligó.
// Spec 2026-12-22 (tarjeta 645).

/// <summary>
/// El equipo de un proyecto, lo que «Equipo y roles» dibuja. Lo devuelven <c>GET</c> y <c>PUT …/team</c>: la pantalla repinta con lo que el
/// servidor guardó, sin otro viaje. <c>Version</c> es la <b>misma</b> de <c>GET …/billing</c> (la de los ajustes de cobro; 0 sin fila), el
/// <c>If-Match</c> del <c>PUT</c>. Va en el cuerpo y no como <c>ETag</c> porque <c>GET …/billing</c> tampoco lo pone y CORS no lo expone a la
/// SPA; sin ella, la pantalla que lee el equipo y luego pide el plan mandaría una versión más nueva que el equipo que muestra y pisaría en
/// silencio lo que guardó otra persona. La moneda no viaja: es la <c>currency</c> de <c>GET …/billing</c>.
/// </summary>
public sealed record ProjectTeamDto(IReadOnlyList<ProjectTeamMemberDto> Members, long Version);

/// <summary>
/// Una persona del equipo. Salen quienes tienen rol guardado y quienes registraron tiempo, por nombre y luego por <c>MemberId</c>: la pantalla
/// no ordena ni cruza listas. <c>RoleId</c>, <c>RoleName</c>, <c>HourlyRate</c> y <c>RateSource</c> son <c>null</c> juntos si todavía no tiene
/// rol: registró tiempo y nadie se lo puso, y la pantalla avisa en vez de esconderla. <c>RoleName</c> es siempre el nombre actual del rol, no el
/// de cuando se cotizó. <c>HourlyRate</c> es la tarifa del rol en este proyecto (la congelada en la cotización o la de la configuración, según
/// <c>RateSource</c>: <c>Quoted</c> o <c>Settings</c>), siempre en la moneda del proyecto (tarjeta 713), y es <c>null</c> si el rol no se cotizó y la
/// configuración no le tiene tarifa en esa moneda (nunca se muestra la de otra), y también sin <c>projects.billing.manage</c>, aunque se tenga
/// <c>projects.manage</c>: es dinero. <c>RateSource</c> no es una cifra y viaja igual, para que la pantalla marque la tarifa cotizada sin
/// mostrarla.
/// </summary>
public sealed record ProjectTeamMemberDto(
    Guid MemberId, string Name, Guid? RoleId, string? RoleName, decimal? HourlyRate, string? RateSource);

/// <summary>El cuerpo de <c>PUT …/team</c>: la lista entera, que es lo que el formulario repinta (reemplazo, como <c>PUT /projects/roles</c>).
/// Una persona omitida pierde el rol. <c>RoleId</c> <c>null</c> o ausente vale «sin rol» y no se guarda: así la pantalla puede devolver todo lo
/// que leyó, también a quien todavía no tiene rol. <c>members</c> vacío es válido y quita todos los roles, y tiene tope de 500 personas (<c>ProjectBillingSettings.MaxTeamMembers</c>, hallazgo de seguridad: con más, un solo 422 en <c>members</c>). Los campos son anulables para que
/// una ausencia sea un 422 con campo y no un valor por defecto.</summary>
public sealed record ReplaceProjectTeamRequest(IReadOnlyList<ProjectTeamMemberRequest?>? Members);

public sealed record ProjectTeamMemberRequest(Guid? MemberId, Guid? RoleId);
