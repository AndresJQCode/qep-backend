namespace Modules.Tenancy.Application;

/// <summary>
/// Una página de tenants para la consola. <see cref="Summary"/> viaja con la página por la misma razón que
/// <c>/reports/orders/summary</c>: sumarlo en el cliente depende de la página que se mire; cuenta todos
/// los tenants, sin el filtro de búsqueda.
/// </summary>
public sealed record OperatorTenantPageDto(
    IReadOnlyList<OperatorTenantListItemDto> Items, int Total, int Page, int PageSize, OperatorTenantSummaryDto Summary);

/// <param name="Status">El nombre del enum (<c>Active</c>, <c>Suspended</c>): el diccionario lo tiene la SPA.</param>
/// <param name="ActiveModules">Filas activas (contratados), no efectivos (decisión P7 del plan).</param>
/// <param name="TotalModules"><c>TenantModuleKeys.All.Count</c>: la pantalla no conoce la lista del backend
/// para dibujar «n de N».</param>
/// <param name="IsOperator">Marca al operador sin que la SPA conozca la configuración.</param>
/// <param name="Deletion">La eliminación abierta (spec 2026-12-08) o null: la lista pinta «Eliminando…» sin pedir el detalle de
/// cada fila. Al final, para no mover el orden posicional del resto.</param>
public sealed record OperatorTenantListItemDto(
    Guid TenantId, string Slug, string DisplayName, string Status, DateTimeOffset CreatedAt,
    int ActiveModules, int TotalModules, bool IsOperator, OperatorTenantDeletionDto? Deletion);

public sealed record OperatorTenantSummaryDto(int Total, int WithoutModules, int Inactive);

/// <param name="StatusChangedAt">Del último cambio de estado del tenant en el historial; null si nunca cambió.</param>
/// <param name="Version">La del agregado: es el <c>If-Match</c> de <c>POST …/status</c>.</param>
/// <param name="Modules">Siempre todas, en el orden de <c>TenantModuleKeys.All</c>, aunque no tengan fila:
/// si faltara una, la SPA tendría que conocer la lista del backend para dibujarla.</param>
/// <param name="Providers">Siempre todos, en el orden de <c>TenantProviderKeys.All</c>, aunque no tengan fila
/// (plan 2026-10-21): mismo motivo que <paramref name="Modules"/>; un tenant nuevo no tiene ninguna.</param>
/// <param name="WorkspaceCreation">Si los miembros del tenant pueden crear workspaces (spec 2026-12-02). Al final, para no mover
/// el orden posicional del resto.</param>
/// <param name="Deletion">La eliminación abierta (spec 2026-12-08) o null. La pantalla la necesita para pintar «Eliminando…» o
/// «Error al eliminar» con «Reintentar» sin otra lectura. Al final, por la misma razón que
/// <paramref name="WorkspaceCreation"/>.</param>
public sealed record OperatorTenantDetailDto(
    Guid TenantId, string Slug, string DisplayName, DateTimeOffset CreatedAt, string Status,
    DateTimeOffset? StatusChangedAt, string? StatusReason, long Version, bool IsOperator,
    IReadOnlyList<OperatorTenantModuleDto> Modules, IReadOnlyList<OperatorTenantProviderDto> Providers,
    OperatorWorkspaceCreationDto WorkspaceCreation, OperatorTenantDeletionDto? Deletion);

/// <param name="State"><c>Running</c> o <c>Failed</c>. Nunca <c>Completed</c>: esa empresa ya no existe.</param>
public sealed record OperatorTenantDeletionDto(string State, DateTimeOffset RequestedAt);

/// <summary>
/// Lo que se perdería al eliminar la empresa. Los once campos viajan siempre, en cero si no hay nada: la pantalla no conoce la
/// lista de módulos del backend para dibujar el que falte. <paramref name="AccountsDeleted"/> y
/// <paramref name="AccountsLosingAccess"/> son una estimación sobre las membresías: al eliminar, otra referencia al usuario (su
/// historia en otro módulo) puede retener una cuenta que aquí salía como borrada.
/// </summary>
/// <param name="AccountsDeleted">Cuentas de la empresa sin ninguna membresía viva en otra.</param>
/// <param name="AccountsLosingAccess">Cuentas que pierden el acceso a esta empresa y siguen en otra.</param>
public sealed record OperatorTenantDeletionPreviewDto(
    int Invoices, int Orders, int Payments, int PayrollPeriods, int Customers, int Products, int Quotations, int Conversations,
    int Files, int AccountsDeleted, int AccountsLosingAccess);

/// <param name="Status"><c>active</c> o <c>inactive</c>, nunca <c>none</c>: es una columna del tenant y siempre tiene valor.</param>
/// <param name="Since">Del último cambio en el historial; null si la consola nunca lo tocó.</param>
/// <param name="LastReason">Del mismo cambio que <paramref name="Since"/>.</param>
public sealed record OperatorWorkspaceCreationDto(string Status, DateTimeOffset? Since, string? LastReason);

/// <param name="Status"><c>active</c>, <c>inactive</c> o <c>none</c> (sin fila): «nunca se activó» y «se
/// desactivó» se dibujan distinto.</param>
/// <param name="Enabled">El efectivo, con las dependencias cerradas.</param>
/// <param name="Dependencies">Directas: la consola calcula la cascada sin duplicar el grafo del backend.</param>
/// <param name="Since"><c>status_changed_at</c>; null sin fila.</param>
/// <param name="LastReason">Del último cambio de este módulo en el historial; null si nunca lo tocó la consola.</param>
/// <param name="HiddenInMenu">Spec 2026-12-05: la entrada del módulo se esconde del menú del tenant. <c>false</c> sin fila.
/// Sólo presentación: no cambia <paramref name="Enabled"/>.</param>
public sealed record OperatorTenantModuleDto(
    string Key, string Status, bool Enabled, IReadOnlyList<string> Dependencies,
    DateTimeOffset? Since, string? Source, string? LastReason, bool HiddenInMenu)
{
    public const string NoRowStatus = "none";
}

/// <param name="Status"><c>active</c>, <c>inactive</c> o <c>none</c> (sin fila,
/// <see cref="OperatorTenantModuleDto.NoRowStatus"/>): «nunca se habilitó» y «se deshabilitó» se dibujan
/// distinto. Sin <c>Enabled</c> ni dependencias: un proveedor no depende de nada, así que el estado ya es el
/// efectivo.</param>
/// <param name="Since"><c>status_changed_at</c>; null sin fila.</param>
/// <param name="LastReason">Del último cambio de este proveedor en el historial; null si nunca lo tocó la
/// consola (el backfill de la migración no escribe historial).</param>
public sealed record OperatorTenantProviderDto(string Key, string Status, DateTimeOffset? Since, string? LastReason);

/// <summary>Lotes del más reciente al más antiguo, paginados <b>por lote</b> y no por fila: la cascada de
/// una operación se dibuja junta. El historial es inmutable: no hay endpoint para editarlo ni borrarlo.</summary>
public sealed record OperatorHistoryPageDto(IReadOnlyList<OperatorHistoryBatchDto> Items, int Total, int Page, int PageSize);

/// <param name="Kind"><c>module</c>, <c>tenant_status</c>, <c>provider</c> o <c>workspaces</c> (el interruptor de creación de
/// workspaces), el mismo texto que la columna.</param>
/// <param name="ActorEmail">Resuelto por Identity; null si el usuario ya no existe y la UI muestra el id corto.</param>
public sealed record OperatorHistoryBatchDto(
    Guid BatchId, string Kind, DateTimeOffset OccurredAt, Guid ActorUserId, string? ActorEmail, string Reason,
    string? Note, IReadOnlyList<OperatorHistoryChangeDto> Changes);

/// <param name="ModuleKey">Sólo en un cambio de módulo.</param>
/// <param name="FromStatus">null = la fila del módulo o del proveedor no existía.</param>
/// <param name="ProviderKey">Sólo en un cambio de proveedor. Al final, para no mover el orden posicional del
/// resto.</param>
public sealed record OperatorHistoryChangeDto(string? ModuleKey, string? FromStatus, string ToStatus, string? ProviderKey);

/// <summary>Spec 2026-12-07: la vista previa de la copia de módulos. Claves en el orden de <c>TenantModuleKeys.All</c>.
/// <paramref name="ToActivate"/> y <paramref name="ToDeactivate"/> dicen además qué motivos tiene que pedir la pantalla;
/// los dos vacíos es una respuesta válida: deshabilita «Copiar» en vez de mandar un POST que daría
/// <c>tenancy.modules.no_changes</c>.</summary>
/// <param name="SourceDisplayName">Para titular el diálogo sin pedir el detalle del origen.</param>
/// <param name="ToDeactivate">Lo que la copia apaga en el destino: sus usuarios pierden el acceso.</param>
/// <param name="Unchanged">Activos en el destino que se conservan.</param>
public sealed record OperatorModuleCopyPreviewDto(
    Guid SourceTenantId, string SourceDisplayName, IReadOnlyList<string> ToActivate, IReadOnlyList<string> ToDeactivate,
    IReadOnlyList<string> Unchanged);
