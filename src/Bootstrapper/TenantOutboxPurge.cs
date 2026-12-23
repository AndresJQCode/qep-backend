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
/// outbox no sirve: <c>OutboxProcessor</c> lo marca en todas. Lee por nombre los inbox de Audit, Identity, Messaging, Buyers y Storage
/// y <c>audit.entries</c>, y repite sus nombres de evento y de consumidor: renombrar uno compila (ver <c>sql-entre-modulos.md</c>).</para>
///
/// <para>Una auditoría que la proyección apartó por ilegible tiene <c>processed_at</c> pero no tiene su entrada en <c>audit.entries</c>
/// (<see cref="SetAsideAudit"/>): el outbox es su única copia. No se borra ni se cuenta, para que la purga termine.</para>
/// </summary>
internal sealed class TenantOutboxPurge(TenancyDbContext tenancy) : ITenantOutboxPurge
{
    private const int BatchSize = 1000;

    // La lectura recorre todo platform.outbox_messages: con el timeout por defecto, en una tabla grande la purga fallaría siempre.
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(5);
    private const string AuditRecorded = "platform.audit.recorded.v1";
    private const string AuditProjection = "audit.projection";

    // Una auditoría apartada: el inbox dice procesada y audit.entries no la tiene. La usan la lectura y el borrado: si discreparan, la
    // purga contaría para siempre filas que no borra. El cruce es por lo que AuditProjectionWorker copia del payload. La fecha va con
    // 1 ms de holgura (el payload trae 100 ns y la columna microsegundos), y las conversiones van en un CASE para que un payload
    // ilegible no lance: sin cruce, la fila se conserva. No lleva llaves: el texto pasa por el formato de parámetros de EF.
    private const string SetAsideAudit = $"""
        (outbox.event_name = '{AuditRecorded}'
         AND EXISTS (
            SELECT 1 FROM audit.inbox_messages AS inbox
             WHERE inbox.consumer = '{AuditProjection}' AND inbox.message_id = outbox.id AND inbox.processed_at IS NOT NULL)
         AND NOT EXISTS (
            SELECT 1 FROM audit.entries AS entry
             WHERE entry.tenant_id = CASE WHEN pg_input_is_valid(outbox.payload->>'tenantId', 'uuid')
                                          THEN (outbox.payload->>'tenantId')::uuid END
               AND entry.occurred_at BETWEEN
                       CASE WHEN pg_input_is_valid(outbox.payload->>'occurredAt', 'timestamptz')
                            THEN (outbox.payload->>'occurredAt')::timestamptz - interval '1 millisecond' END
                   AND CASE WHEN pg_input_is_valid(outbox.payload->>'occurredAt', 'timestamptz')
                            THEN (outbox.payload->>'occurredAt')::timestamptz + interval '1 millisecond' END
               AND entry.actor_id::text = lower(outbox.payload->>'actorId')
               AND entry.action = coalesce(outbox.payload->>'action', '')
               AND entry.resource_type = coalesce(outbox.payload->>'resourceType', '')
               AND entry.resource_id = coalesce(outbox.payload->>'resourceId', '')))
        """;

    private static readonly Hold[] Holds =
    [
        new(AuditRecorded, "audit", AuditProjection),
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
        $"DELETE FROM platform.outbox_messages AS outbox WHERE outbox.id = ANY({{0}}) AND NOT {SetAsideAudit}",
        string.Concat(Holds.Select((hold, index) => string.Create(
            CultureInfo.InvariantCulture,
            $$"""
             AND NOT (outbox.event_name = {{{(2 * index) + 1}}} AND NOT EXISTS (
                SELECT 1 FROM {{hold.Schema}}.inbox_messages AS inbox
                 WHERE inbox.consumer = {{{(2 * index) + 2}}} AND inbox.message_id = outbox.id AND inbox.processed_at IS NOT NULL))
            """))));

    // Una sola lectura de la tabla (no hay índice por empresa) y el borrado por llave primaria.
    private static readonly string FindSql = $$"""
        SELECT outbox.id AS "Value" FROM platform.outbox_messages AS outbox
         WHERE (outbox.payload->>'tenantId' = {0} OR outbox.payload->'tenantId'->>'value' = {0})
           AND NOT {{SetAsideAudit}}
        """;

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var previous = tenancy.Database.GetCommandTimeout();
        tenancy.Database.SetCommandTimeout(CommandTimeout);
        try
        {
            var tenant = tenantId.ToString("D", CultureInfo.InvariantCulture);
            var found = await tenancy.Database.SqlQueryRaw<Guid>(FindSql, tenant).ToListAsync(cancellationToken);

            foreach (var batch in found.Chunk(BatchSize))
            {
                object[] parameters = [batch, .. Holds.SelectMany(hold => new[] { hold.EventName, hold.Consumer })];
                await tenancy.Database.ExecuteSqlRawAsync(DeleteSql, parameters, cancellationToken);
            }

            return found.Count;
        }
        finally
        {
            tenancy.Database.SetCommandTimeout(previous);
        }
    }

    private sealed record Hold(string EventName, string Schema, string Consumer);
}
