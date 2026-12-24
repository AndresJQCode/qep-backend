using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>
/// El candado de <see cref="CustomerReferenceLock"/> sobre la conexión de <see cref="MessagingDbContext"/> (A-12 y P4). Primero el
/// candado y después la lectura (P1), en sentencias aparte y en READ COMMITTED: al revés se vería un cliente a punto de
/// desaparecer. Las ingestas del webhook son estáticas y reciben el contexto, así que usan las variantes estáticas de aquí.
///
/// No exige que el cliente esté activo: un desactivado a mano conserva su conversación, y con la regla de los demás módulos sus
/// entrantes se reintentarían hasta agotar los intentos y se perderían. Si lo fusionaron, sí lo sigue: sostiene al cliente que queda
/// (<see cref="CustomerReferenceWrites.HoldSurvivorAsync"/>) y quien escribe usa ese id, nunca el que pidió.
/// </summary>
internal sealed class MessagingCustomerReferenceLock(MessagingDbContext dbContext) : IMessagingCustomerReferenceLock
{
    public Task<Guid?> HoldAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        HoldAsync(dbContext, tenantId, customerId, cancellationToken);

    // Sin transacción (o fuera de READ COMMITTED) CustomerReferenceWrites lanza: el candado no protegería nada.
    internal static Task<Guid?> HoldAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        CustomerReferenceWrites.HoldSurvivorAsync(dbContext.Database, tenantId, customerId, cancellationToken);

    /// <summary>
    /// El protocolo del candado de las ingestas del webhook (tarjeta 602), una sola vez: sostiene al cliente que la conversación queda
    /// teniendo (<paramref name="owner"/>, el que ya tenía, o si no <paramref name="resolved"/>, el resuelto afuera) y, si lo fusionaron
    /// mientras esperaba, sigue con el que queda. Si era el dueño de la conversación, ésta pasa a él antes de que quien llama la resuelva
    /// (la adopción de una fila vieja compara <c>customer_id</c>); si no, es el resuelto afuera el que cambia. Devuelve valores y no toca
    /// el estado de nadie: cada ingesta guarda lo suyo. Sin ninguno de los dos no toma candado. Si el cliente ya no existe,
    /// <see cref="CustomerVanishedException"/>.
    /// </summary>
    /// <param name="owner">La conversación que ya tenía cliente y ese cliente; <c>null</c> si no hay conversación o no tenía.</param>
    internal static async Task<HeldThreadCustomer> HoldForThreadAsync(
        MessagingDbContext dbContext, Guid tenantId, ThreadOwner? owner, Guid? resolved, CancellationToken cancellationToken)
    {
        if ((owner?.CustomerId ?? resolved) is not { } heldId)
        {
            return new HeldThreadCustomer(null, null);
        }

        var survivor = await HoldOrVanishAsync(dbContext, tenantId, heldId, cancellationToken);
        if (survivor == heldId)
        {
            return new HeldThreadCustomer(owner?.CustomerId, resolved);
        }

        if (owner is not { } thread)
        {
            return new HeldThreadCustomer(null, survivor);
        }

        await RepointMergedAsync(dbContext, tenantId, thread.ConversationId, heldId, survivor, cancellationToken);
        return new HeldThreadCustomer(survivor, resolved);
    }

    /// <summary>La conversación que ya tenía cliente y ese cliente: lo que hay que repuntar si lo fusionan.</summary>
    internal readonly record struct ThreadOwner(Guid ConversationId, Guid CustomerId);

    /// <summary>Owner: el cliente que la conversación ya tenía. Resolved: el resuelto afuera. Cambia sólo el que se sostuvo: el dueño, o el resuelto si no hay dueño.</summary>
    internal readonly record struct HeldThreadCustomer(Guid? Owner, Guid? Resolved)
    {
        /// <summary>El cliente cuyo candado quedó tomado: el que se le pasa a <see cref="EnsureAttachedIsHeld"/>.</summary>
        public Guid? Held => Owner ?? Resolved;
    }

    /// <summary>El cliente que queda sostenido (el pedido, o el que queda si lo fusionaron). Si ya no existe,
    /// <see cref="CustomerVanishedException"/>, que deshace la transacción de la ingesta y el procesador traduce a reintento.</summary>
    private static async Task<Guid> HoldOrVanishAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        await HoldAsync(dbContext, tenantId, customerId, cancellationToken)
            ?? throw new CustomerVanishedException($"Customer '{customerId}' was deleted while a webhook delivery was attaching a conversation to it.");

    /// <summary>
    /// La conversación que el webhook iba a escribir era del cliente que se fusionó: pasa al que queda. Lo mismo que hace la fusión
    /// (<c>CustomerMergeReferences</c>), que tampoco sube la versión ni deja evento. Va después del candado y antes de resolver la
    /// conversación, porque la adopción de una fila vieja compara <c>customer_id</c>. Cero filas es normal: la fusión ya la movió.
    /// </summary>
    private static Task<int> RepointMergedAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid conversationId, Guid mergedId, Guid survivorId, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"UPDATE messaging.conversations SET customer_id = {survivorId} WHERE id = {conversationId} AND tenant_id = {tenantId} AND customer_id = {mergedId}",
            cancellationToken);

    /// <summary>
    /// Para el webhook: el cliente de una conversación, leído sin candado. Si la fila ya no está (el borrado se la llevó entre la búsqueda
    /// y esta lectura), <see cref="CustomerVanishedException"/>: lo mismo que si el cliente hubiera desaparecido.
    /// </summary>
    internal static async Task<Guid?> OwnerOfAsync(MessagingDbContext dbContext, Guid conversationId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<Guid?>(
            $"""SELECT customer_id AS "Value" FROM messaging.conversations WHERE id = {conversationId}""")
            .ToListAsync(cancellationToken);
        return rows is [var owner]
            ? owner
            : throw new CustomerVanishedException($"Conversation '{conversationId}' was deleted while a webhook delivery was writing to it.");
    }

    /// <summary>
    /// Orden de candados frente al borrado (P1 y P5): el borrado toma los exclusivos ordenados por id y después bloquea con
    /// <c>FOR UPDATE</c> las conversaciones de esos clientes. El webhook, en cambio, toma un solo candado de cliente y lo toma antes de
    /// cualquier fila, así que nunca espera un candado teniendo algo que el borrado necesite. Ese único candado es el del cliente que la
    /// conversación queda teniendo: el que ya tenía (el <c>COALESCE</c> lo conserva) o, si no tenía, el resuelto afuera. Si después de
    /// tomarlo la conversación resulta colgar de otro (otro request se la cambió o la creó entretanto), no se escribe sin su candado: se
    /// reintenta la entrega.
    /// </summary>
    internal static void EnsureAttachedIsHeld(Guid? attached, Guid? held)
    {
        if (attached is { } customerId && customerId != held)
        {
            throw new CustomerVanishedException(
                $"The conversation moved to customer '{customerId}' while a webhook delivery held the lock of another one.");
        }
    }
}

/// <summary>
/// El cliente al que el webhook iba a colgar un mensaje se borró mientras esperaba el candado (A-12). No es un fallo: la entrega se
/// reintenta, y el reintento ya no encuentra al cliente ni su conversación y crea los nuevos (D-4).
/// </summary>
internal sealed class CustomerVanishedException(string message) : Exception(message);
