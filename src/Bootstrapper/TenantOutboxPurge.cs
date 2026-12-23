using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tarjeta 720: la purga del outbox de una empresa eliminada (<see cref="ITenantOutboxPurge"/>), en SQL crudo sobre la conexión de
/// <see cref="TenancyDbContext"/>. Una fila es de la empresa si su payload trae el <c>tenantId</c> propio, plano (casi todos los
/// módulos) o como <c>{ "value": … }</c> (los eventos de Tenancy). Un evento de otra empresa que la nombre
/// (<c>buyerTenantId</c>, las ocurrencias de Geography) es de la otra y se queda.
///
/// <para>Los consumidores de <see cref="Holds"/> tienen efecto fuera de los datos de la empresa (la auditoría que sobrevive, las
/// cuentas, los objetos de R2): su mensaje espera hasta tener la fila del inbox con <c>processed_at</c>. El <c>processed_at</c> del
/// outbox no sirve: <c>OutboxProcessor</c> lo marca en todas. Lee por nombre los inbox de Audit, Identity, Messaging y Buyers y
/// repite sus nombres de evento y de consumidor: renombrar uno compila (ver <c>sql-entre-modulos.md</c>).</para>
///
/// <para>Una auditoría que la proyección apartó (<c>audit.inbox_messages.set_aside_at</c>) tiene <c>processed_at</c> pero no está en
/// <c>audit.entries</c>: el outbox es su única copia. No se borra ni se cuenta, para que la purga termine.</para>
/// </summary>
internal sealed class TenantOutboxPurge(TenancyDbContext tenancy) : ITenantOutboxPurge
{
    private const int BatchSize = 1000;

    private static readonly Hold[] Holds =
    [
        new("platform.audit.recorded.v1", "audit", "audit.projection", CanSetAside: true),
        new("tenancy.membership-suspended.v1", "identity", "identity.session-revocation"),
        new("tenancy.membership-removed.v1", "identity", "identity.session-revocation"),
        new("tenancy.membership-removed.v1", "identity", "identity.orphan-user-cleanup"),
        new("customers.customer.media-released.v1", "messaging", "messaging.customer-media-purge"),
        new("store.buyer-signup-requested.v1", "buyers", "buyers.signup-requested"),
        // Su payload es la única referencia a la copia pública en R2 que hay que borrar (ver PaymentProofDetachProcessor).
        new("quotations.order.payment-proofs-detached.v1", "storage", "storage.payment-proof-detach"),
    ];

    // Los esquemas salen de la lista de arriba; los ids, los eventos y los consumidores van como parámetros.
    private static readonly string DeleteSql = string.Concat(
        "DELETE FROM platform.outbox_messages AS outbox WHERE outbox.id = ANY({0})",
        string.Concat(Holds.Select((hold, index) => string.Create(
            CultureInfo.InvariantCulture,
            $$"""
             AND NOT (outbox.event_name = {{{(2 * index) + 1}}} AND NOT EXISTS (
                SELECT 1 FROM {{hold.Schema}}.inbox_messages AS inbox
                 WHERE inbox.consumer = {{{(2 * index) + 2}}} AND inbox.message_id = outbox.id AND inbox.processed_at IS NOT NULL{{(hold.CanSetAside ? " AND inbox.set_aside_at IS NULL" : string.Empty)}}))
            """))));

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Una sola lectura de la tabla (no hay índice por empresa) y el borrado por llave primaria.
        var tenant = tenantId.ToString("D", CultureInfo.InvariantCulture);
        var found = await tenancy.Database.SqlQuery<Guid>(
                $"""
                SELECT outbox.id AS "Value" FROM platform.outbox_messages AS outbox
                 WHERE (outbox.payload->>'tenantId' = {tenant} OR outbox.payload->'tenantId'->>'value' = {tenant})
                   AND NOT EXISTS (
                       SELECT 1 FROM audit.inbox_messages AS inbox
                        WHERE inbox.consumer = 'audit.projection' AND inbox.message_id = outbox.id AND inbox.set_aside_at IS NOT NULL)
                """)
            .ToListAsync(cancellationToken);

        foreach (var batch in found.Chunk(BatchSize))
        {
            object[] parameters = [batch, .. Holds.SelectMany(hold => new[] { hold.EventName, hold.Consumer })];
            await tenancy.Database.ExecuteSqlRawAsync(DeleteSql, parameters, cancellationToken);
        }

        return found.Count;
    }

    /// <param name="CanSetAside">El consumidor puede dar un mensaje por terminado sin haberlo proyectado, y lo marca.</param>
    private sealed record Hold(string EventName, string Schema, string Consumer, bool CanSetAside = false);
}
