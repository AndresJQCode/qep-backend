using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Identity.Domain;

namespace Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-02 (preferencias de tabla). Lectura, upsert y borrado de las columnas de una tabla por
/// <c>(userId, tenantId, table)</c>.
/// </summary>
internal sealed class UserTablePreferenceService(IdentityDbContext dbContext, IClock clock)
    : IUserTablePreferenceService
{
    public async Task<IReadOnlyList<TableColumn>?> GetAsync(
        Guid userId,
        Guid tenantId,
        string? table,
        CancellationToken cancellationToken)
    {
        var key = UserTablePreference.ParseTable(table);
        var identifier = new UserId(userId);
        var json = await dbContext.UserTablePreferences
            .AsNoTracking()
            .Where(preference =>
                preference.UserId == identifier && preference.TenantId == tenantId && preference.TableKey == key)
            .Select(preference => preference.ColumnsJson)
            .SingleOrDefaultAsync(cancellationToken);

        return json is null ? null : UserTablePreference.DeserializeColumns(json);
    }

    // Una sola sentencia y no leer-y-luego-insertar (el upsert de /auth/preferences sí lo hace y dos primeros PUT a la vez
    // chocan con la clave primaria y uno sale 500): el contrato es «gana la última escritura». La validación va antes y
    // no deja nada a medias.
    public async Task<IReadOnlyList<TableColumn>> SaveAsync(
        Guid userId,
        Guid tenantId,
        string? table,
        IReadOnlyList<TableColumnDraft?>? columns,
        CancellationToken cancellationToken)
    {
        var key = UserTablePreference.ParseTable(table);
        var validated = UserTablePreference.ValidateColumns(columns);
        var json = UserTablePreference.SerializeColumns(validated);

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO identity.user_table_preferences (user_id, tenant_id, table_key, columns, updated_at)
             VALUES ({userId}, {tenantId}, {key}, {json}::jsonb, {clock.UtcNow})
             ON CONFLICT (user_id, tenant_id, table_key)
             DO UPDATE SET columns = EXCLUDED.columns, updated_at = EXCLUDED.updated_at
             """,
            cancellationToken);

        return validated;
    }

    public async Task DeleteAsync(
        Guid userId,
        Guid tenantId,
        string? table,
        CancellationToken cancellationToken)
    {
        var key = UserTablePreference.ParseTable(table);

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
             DELETE FROM identity.user_table_preferences
             WHERE user_id = {userId} AND tenant_id = {tenantId} AND table_key = {key}
             """,
            cancellationToken);
    }
}
