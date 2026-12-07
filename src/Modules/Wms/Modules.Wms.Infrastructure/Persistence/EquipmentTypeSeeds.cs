using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Siembra los seis tipos de equipo de nacimiento una sola vez por tenant (spec 2026-12-07 §4.3). La marca en
/// <c>wms.equipment_type_seeds</c> es lo que impide que un tipo renombrado o borrado reaparezca: sin ella habría que sembrar con
/// <c>ON CONFLICT</c> sobre el nombre y un tipo borrado volvería en la siguiente lectura (mismo criterio que
/// <c>authorization.role_template_seeds</c>). Una sola sentencia con la marca y los tipos: es atómica sin abrir transacción, y dos
/// primeras lecturas a la vez esperan la PK de la marca, una siembra y la otra no hace nada. SQL crudo para no arrastrar cambios
/// rastreados, como <see cref="WmsProvisioner"/>.
/// </summary>
internal sealed class EquipmentTypeSeeds(WmsDbContext dbContext, IClock clock) : IEquipmentTypeSeeds
{
    /// <summary>Los nombres de nacimiento, en el orden en que la pantalla los ofrecía (el listado los reordena por nombre).</summary>
    internal static readonly string[] Names =
    [
        "Carro de picking",
        "Estibador manual",
        "Transpaleta eléctrica",
        "Canastilla",
        "Contenedor",
        "Montacargas",
    ];

    public async Task EnsureAsync(Guid tenantId, CancellationToken ct)
    {
        // El camino caliente: casi toda llamada es de un tenant ya sembrado.
        if (await dbContext.Set<EquipmentTypeSeedMark>().AsNoTracking().AnyAsync(mark => mark.TenantId == tenantId, ct))
        {
            return;
        }

        var now = clock.UtcNow;
        var ids = Names.Select(_ => Guid.CreateVersion7()).ToArray();
        await dbContext.Database.ExecuteSqlAsync($"""
            WITH marked AS (
                INSERT INTO wms.equipment_type_seeds (tenant_id, seeded_at) VALUES ({tenantId}, {now})
                ON CONFLICT (tenant_id) DO NOTHING
                RETURNING tenant_id)
            INSERT INTO wms.equipment_types (id, tenant_id, name, is_seed, version, created_at, updated_at)
            SELECT v.id, {tenantId}, v.name, TRUE, 1, {now}, {now}
            FROM marked CROSS JOIN (VALUES
                ({ids[0]}::uuid, {Names[0]}::text), ({ids[1]}::uuid, {Names[1]}::text), ({ids[2]}::uuid, {Names[2]}::text),
                ({ids[3]}::uuid, {Names[3]}::text), ({ids[4]}::uuid, {Names[4]}::text), ({ids[5]}::uuid, {Names[5]}::text))
                AS v(id, name)
            ON CONFLICT DO NOTHING
            """, ct);
    }
}
