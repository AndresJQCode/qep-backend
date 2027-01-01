using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El libro es historia inmutable: el usuario no se borra mientras algo suyo siga nombrado. Las columnas guardan la <b>membresía</b>
/// (<c>WmsCaller.RequireAsync</c>): <c>stock_movements.actor_id</c> y las columnas de las tareas (<c>tasks.created_by/assigned_member_id/claimed_by_member_id</c> y
/// <c>task_events.member_id</c>, <c>incidents.reported_by/resolved_by</c>, <c>incident_events.member_id</c> y
/// <c>operator_availability_events.member_id</c>, <c>operator_shifts.member_id</c>, <c>operator_shift_extensions.member_id</c>, y desde T7 <c>handling_units.created_by</c> y
/// <c>outbound_orders.packed_by/shipped_by</c>, y desde el perfil operativo <c>operating_profile_versions.created_by/activated_by/superseded_by</c>;
/// los <c>memberId</c> dentro de su <c>jsonb</c> no retienen, desde la reubicación <c>relocation_proposals.created_by/resolved_by</c>
/// y desde la IA de la reubicación <c>intelligence_ai_requests.member_id</c>, las etiquetas RFID <c>rfid_tags.assigned_by</c> y sus conteos
/// <c>rfid_counts.counted_by</c> y <c>adjustments.proposed_by/approved_by/rejected_by</c>. Por eso la sonda resuelve las membresías
/// del usuario, como <c>PosUserReferenceProbe</c>, y compara cada columna con ellas. Las tres de los ajustes se comparan además con el
/// id del <b>usuario</b>: las filas anteriores a G-5 lo guardaban.
/// </summary>
/// <remarks>
/// Costo: <c>stock_movements</c> está particionada por mes y <c>actor_id</c> no tiene índice (no se agrega uno a una tabla
/// particionada de crecimiento ilimitado), así que el <c>EXISTS</c> recorre las particiones hasta el primer acierto y, si el
/// usuario no tiene movimientos, todas. Las columnas de tareas tampoco tienen un índice que sirva para esta pregunta. La disponibilidad
/// (spec 2026-11-30 §4.3) se mira sólo en su historial: cada fila de <c>operator_availability</c> nace con su evento, y su índice
/// empieza por <c>tenant_id</c>, así que tampoco sirve aquí. La corre el
/// worker de huérfanos, un usuario a la vez y fuera del camino de una petición.
/// </remarks>
internal sealed class WmsUserReferenceProbe(
    WmsDbContext dbContext,
    IMembershipDirectory membershipDirectory) : IUserReferenceProbe
{
    public string Source => "wms";

    public async Task<bool> HasReferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var membershipIds = (await membershipDirectory.ListMembershipIdsByUserAsync(userId, cancellationToken)).ToArray();

        return (await dbContext.Database.SqlQuery<bool>($"""
            SELECT (
                EXISTS (SELECT 1 FROM wms.stock_movements WHERE actor_id = ANY({membershipIds}))
                OR EXISTS (
                    SELECT 1 FROM wms.tasks
                    WHERE created_by = ANY({membershipIds}) OR assigned_member_id = ANY({membershipIds})
                       OR claimed_by_member_id = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.task_events WHERE member_id = ANY({membershipIds}))
                OR EXISTS (
                    SELECT 1 FROM wms.incidents
                    WHERE reported_by = ANY({membershipIds}) OR resolved_by = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.incident_events WHERE member_id = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.operator_availability_events WHERE member_id = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.operator_shifts WHERE member_id = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.operator_shift_extensions WHERE member_id = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.handling_units WHERE created_by = ANY({membershipIds}))
                OR EXISTS (
                    SELECT 1 FROM wms.outbound_orders WHERE packed_by = ANY({membershipIds}) OR shipped_by = ANY({membershipIds}))
                OR EXISTS (
                    SELECT 1 FROM wms.operating_profile_versions
                    WHERE created_by = ANY({membershipIds}) OR activated_by = ANY({membershipIds}) OR superseded_by = ANY({membershipIds}))
                OR EXISTS (
                    SELECT 1 FROM wms.relocation_proposals
                    WHERE created_by = ANY({membershipIds}) OR resolved_by = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.intelligence_ai_requests WHERE member_id = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.rfid_tags WHERE assigned_by = ANY({membershipIds}))
                OR EXISTS (SELECT 1 FROM wms.rfid_counts WHERE counted_by = ANY({membershipIds}))
                OR EXISTS (
                    SELECT 1 FROM wms.adjustments
                    WHERE proposed_by = ANY({membershipIds}) OR approved_by = ANY({membershipIds}) OR rejected_by = ANY({membershipIds})
                       OR proposed_by = {userId} OR approved_by = {userId} OR rejected_by = {userId})) AS "Value"
            """).ToListAsync(cancellationToken)).Single();
    }
}
