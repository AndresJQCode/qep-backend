using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Pipeline.Application;
using Modules.Pipeline.Infrastructure.Messaging;

namespace Modules.Pipeline.Infrastructure.Persistence;

/// <summary>
/// Tarjeta 719: candado de transacción por pedido y la marca persistente de «eliminado», que es el <c>quotations.order.deleted.v1</c>
/// del outbox de plataforma: se confirma junto con el borrado y Pipeline no lo purga. La consulta va <b>después</b> del candado y en otra
/// sentencia, así que con READ COMMITTED ve lo que se confirmó mientras esperaba.
/// </summary>
internal sealed class OrderDeletionGate(PipelineDbContext dbContext) : IOrderDeletionGate
{
    public async Task<bool> EnterAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        // Sin transacción el candado se soltaría al terminar su sentencia y no ordenaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("IOrderDeletionGate.EnterAsync exige una transacción en curso.");
        }

        // El tenantId como lo serializa el publicador en el payload: formato «D» en minúsculas.
        var tenant = tenantId.ToString("D");
        // El mismo formato con el que QuotationLifecycleEventPublisher escribe correlation_id.
        var key = orderId.ToString("D");
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({AdvisoryLockNamespaces.PipelineOrder}, hashtext({key}))", cancellationToken);
        return await dbContext.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (
                    SELECT 1 FROM platform.outbox_messages
                    WHERE correlation_id = {key} AND event_name = {QuotationEventsProcessor.OrderDeletedEvent}
                        AND payload->>'tenantId' = {tenant}) AS "Value"
                """)
            .SingleAsync(cancellationToken);
    }
}
