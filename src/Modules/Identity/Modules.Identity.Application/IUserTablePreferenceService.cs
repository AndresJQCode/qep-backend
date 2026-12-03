using Modules.Identity.Domain;

namespace Modules.Identity.Application;

/// <summary>
/// Spec 2026-12-02 (preferencias de tabla). Las columnas y su orden en una tabla de la consola, por
/// <c>(userId, tenantId, table)</c>.
///
/// <para>Como <see cref="IUserPreferenceService"/>, no verifica membresía: el <c>tenantId</c> sale del claim que
/// <c>ExternalClaimsTransformation</c> sólo emite con una membresía activa. Todos los métodos validan la tabla antes de tocar
/// la base y lanzan <c>IdentityDomainException</c> con <c>identity.preference.table.invalid</c>; el guardado también
/// <c>identity.preference.columns.invalid</c>.</para>
/// </summary>
public interface IUserTablePreferenceService
{
    /// <summary>Lo guardado, en su orden, o <c>null</c> si nunca se guardó (o se restableció). Una lectura no escribe.</summary>
    Task<IReadOnlyList<TableColumn>?> GetAsync(
        Guid userId,
        Guid tenantId,
        string? table,
        CancellationToken cancellationToken);

    /// <summary>Reemplaza la lista entera, en un solo <c>INSERT ... ON CONFLICT</c>: gana la última escritura y dos primeros
    /// guardados a la vez no chocan. Devuelve lo que guardó esta petición.</summary>
    Task<IReadOnlyList<TableColumn>> SaveAsync(
        Guid userId,
        Guid tenantId,
        string? table,
        IReadOnlyList<TableColumnDraft?>? columns,
        CancellationToken cancellationToken);

    /// <summary>Restablece: borra la fila. Idempotente, también si no había nada.</summary>
    Task DeleteAsync(
        Guid userId,
        Guid tenantId,
        string? table,
        CancellationToken cancellationToken);
}
