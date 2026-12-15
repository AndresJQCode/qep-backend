namespace Modules.Projects.Application;

// Las APIs de este módulo son backend for frontend: la forma de cada respuesta es la que la pantalla de configuración dibuja, y el
// motivo de cada decisión discutible va en el DTO, porque desde acá no se ve la pantalla que la obligó.

/// <summary>
/// Una fila de la tabla de roles. <c>HourlyRate</c> viaja <c>null</c> (no se omite) sin <c>projects.manage</c>: la tarifa es dato
/// comercial sensible y la pantalla no debe poder mostrarla aunque quisiera; con <c>null</c> dibuja la celda vacía sin conocer el
/// permiso. <c>QuotationCount</c> vale 0 hasta la rebanada 2 (cotización de proyecto): la pantalla ya dibuja la columna y no se
/// entera de qué rebanada la llena. La lista llega en el orden guardado y con los archivados, que son los que se restauran.
/// </summary>
public sealed record ProjectRoleDto(Guid Id, string Name, decimal? HourlyRate, bool Archived, int QuotationCount);

/// <summary>
/// El cuerpo de <c>PUT /roles</c> tal como llega por el cable: todo anulable para que su ausencia sea un <c>validation.failed</c> con
/// el campo y no un 400 del binding. La lista viaja entera y en orden (es lo que la pantalla repinta); el <c>Id</c> de un rol nuevo lo
/// genera la pantalla, así la fila se identifica antes de guardar.
/// </summary>
public sealed record ReplaceProjectRolesRequest(IReadOnlyList<ProjectRoleRequest?>? Roles);

public sealed record ProjectRoleRequest(Guid? Id, string? Name, decimal? HourlyRate, bool? Archived);

/// <summary>El cuerpo de <c>POST</c> y <c>PUT /service-types</c>: todo anulable para que su ausencia sea un <c>validation.failed</c> con el campo.</summary>
public sealed record ServiceTypeWriteRequest(string? Name, Guid? VariantId, bool? IsDefault);

/// <summary>
/// Un tipo de servicio tal como la pantalla lo dibuja. El IVA (<c>TaxPercentage</c>, <c>TaxKind</c>) y el código de Siigo son de sólo
/// lectura y salen del catálogo vigente, no de una copia: una copia quedaría vieja al cambiar la tasa o el vínculo, y el formulario no
/// los edita. <c>SiigoCode</c> es <c>null</c> sin el módulo siigo o sin vínculo. Si la variante ya no existe, nombre y código salen de la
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
