using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;

namespace Modules.Messaging.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-10-11 decisión 9 y §5.2: abre (o encuentra) la conversación de un cliente en una conexión, en SQL como la ingesta
/// (<c>InboundIngestion.ResolveConversationAsync</c>) y respetando sus mismos índices únicos. Busca por BSUID, por el teléfono de una conversación
/// con BSUID, por <c>customer_id</c> y, al final, por el teléfono de una fila vieja sin BSUID (orden en <c>FindAsync</c>); si no existe inserta con <c>ON CONFLICT DO NOTHING</c> y, si perdió
/// una carrera, vuelve a buscar. Una conversación creada sólo con teléfono (<c>user_id NULL</c>) la adopta la ingesta cuando llega el
/// BSUID (paso 1a del spec 2026-10-10 §8.1): no hay duplicado. El envío de la cotización abre por teléfono, sin cliente en la búsqueda
/// (<see cref="OpenByPhoneAsync"/>, spec 2026-10-21 D16b).
/// </summary>
internal sealed class ConversationOpener(
    MessagingDbContext dbContext, IMessagingAuditRecorder audit, IMessagingCustomerReferenceLock customerReferences) : IConversationOpener
{
    public async Task<OpenedConversation> OpenAsync(
        Guid tenantId, Guid connectionId, MessagingCustomerContact contact, Guid? assignedMemberId, Guid? actorUserId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var userId = contact.WhatsAppUserId;
        var waId = DigitsOf(contact.PhoneE164);
        if (userId is null && waId is null)
        {
            throw new InvalidOperationException("A contact needs a phone number or a WhatsApp user id to open a conversation.");
        }

        if (await FindAsync(tenantId, connectionId, contact.CustomerId, userId, waId, cancellationToken) is { } existing)
        {
            return new OpenedConversation(existing, false);
        }

        var at = now.ToUniversalTime();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        // Borrar y fusionar clientes (A-12, P4 y tarjeta 602): el candado compartido del cliente antes del INSERT que lo referencia, en
        // esta transacción. El INSERT lleva el cliente que quedó sostenido: si lo fusionaron mientras esperaba, el que queda.
        var customerId = await HoldOrNotFoundAsync(tenantId, contact.CustomerId, cancellationToken);
        var id = Guid.CreateVersion7();
        // El blanco del ON CONFLICT es el índice que protege la clave con la que se inserta: el BSUID, o el teléfono de una fila sin él.
        var inserted = userId is not null
            ? await dbContext.Database.SqlQuery<Guid>(
                $"""
                INSERT INTO messaging.conversations (id, tenant_id, connection_id, user_id, wa_id, profile_name, customer_id, assigned_member_id, assigned_at,
                                                     status, unread_count, last_activity_at, created_at, updated_at, version)
                VALUES ({id}, {tenantId}, {connectionId}, {userId}, {waId}, {contact.Name}, {customerId}, {assignedMemberId},
                        CASE WHEN {assignedMemberId}::uuid IS NULL THEN NULL ELSE {at} END, 'Open', 0, {at}, {at}, {at}, 1)
                ON CONFLICT (connection_id, user_id) WHERE user_id IS NOT NULL DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(cancellationToken)
            : await dbContext.Database.SqlQuery<Guid>(
                $"""
                INSERT INTO messaging.conversations (id, tenant_id, connection_id, user_id, wa_id, profile_name, customer_id, assigned_member_id, assigned_at,
                                                     status, unread_count, last_activity_at, created_at, updated_at, version)
                VALUES ({id}, {tenantId}, {connectionId}, NULL, {waId}, {contact.Name}, {customerId}, {assignedMemberId},
                        CASE WHEN {assignedMemberId}::uuid IS NULL THEN NULL ELSE {at} END, 'Open', 0, {at}, {at}, {at}, 1)
                ON CONFLICT (connection_id, wa_id) WHERE user_id IS NULL DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(cancellationToken);
        if (inserted.Count == 0)
        {
            // Otro request o la ingesta la creó entre el SELECT y el INSERT. El SELECT va en una sentencia aparte: así ve lo commiteado.
            await transaction.RollbackAsync(cancellationToken);
            var raced = await FindAsync(tenantId, connectionId, contact.CustomerId, userId, waId, cancellationToken)
                ?? throw new InvalidOperationException("The conversation that blocked the insert could not be found.");
            return new OpenedConversation(raced, false);
        }

        if (assignedMemberId is { } member)
        {
            // Como `take`: el evento queda en el hilo y la acción en la auditoría, en la misma transacción que la fila.
            await Webhook.ConversationEventRows.InsertAsync(dbContext, tenantId, connectionId, id,
                new ConversationEvent(ConversationEventType.Taken, Actor: member), at, at, cancellationToken);
            if (actorUserId is { } actor)
            {
                audit.Record(tenantId, actor, MessagingAuditActions.Started, id, at);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new OpenedConversation(id, true);
    }

    /// <summary>
    /// Spec 2026-10-21 D16b: la del teléfono, sin <c>customer_id</c> en la búsqueda. Pasarlo encontraría la conversación del cliente,
    /// que con destinatario de facturación es otro número. Un solo <c>INSERT</c>, sin evento ni auditoría (nace sin
    /// asignar).
    /// </summary>
    public async Task<OpenedConversation> OpenByPhoneAsync(
        Guid tenantId, Guid connectionId, string waId, Guid? customerId, string profileName, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(waId) || waId.Length > Conversation.WaIdMaxLength || !waId.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("A wa_id is 1 to 20 digits.", nameof(waId));
        }

        if (await FindByPhoneAsync(dbContext, tenantId, connectionId, waId, cancellationToken) is { } existing)
        {
            return new OpenedConversation(existing, false);
        }

        var at = now.ToUniversalTime();
        var id = Guid.CreateVersion7();
        var name = string.IsNullOrWhiteSpace(profileName) ? null
            : profileName.Length <= Conversation.ProfileNameMaxLength ? profileName : profileName[..Conversation.ProfileNameMaxLength];
        // Borrar clientes (A-12 y P4): con cliente, el INSERT lo referencia, así que va con su candado compartido tomado, y el candado
        // necesita una transacción que dure hasta el commit: la de quien llama si ya hay una, si no una propia solo para esto.
        if (customerId is not { } holder)
        {
            return await InsertByPhoneAsync(tenantId, connectionId, waId, id, name, null, at, cancellationToken);
        }

        if (dbContext.Database.CurrentTransaction is not null)
        {
            var held = await HoldOrNotFoundAsync(tenantId, holder, cancellationToken);
            return await InsertByPhoneAsync(tenantId, connectionId, waId, id, name, held, at, cancellationToken);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var heldHere = await HoldOrNotFoundAsync(tenantId, holder, cancellationToken);
        var opened = await InsertByPhoneAsync(tenantId, connectionId, waId, id, name, heldHere, at, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return opened;
    }

    private async Task<OpenedConversation> InsertByPhoneAsync(
        Guid tenantId, Guid connectionId, string waId, Guid id, string? name, Guid? customerId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        // Sin BSUID, el blanco del ON CONFLICT es el índice del teléfono de una fila vieja (IX_conversations_connection_wa_legacy).
        var inserted = await dbContext.Database.SqlQuery<Guid>(
            $"""
            INSERT INTO messaging.conversations (id, tenant_id, connection_id, user_id, wa_id, profile_name, customer_id, status, unread_count,
                                                 last_activity_at, created_at, updated_at, version)
            VALUES ({id}, {tenantId}, {connectionId}, NULL, {waId}, {name}, {customerId}, 'Open', 0, {at}, {at}, {at}, 1)
            ON CONFLICT (connection_id, wa_id) WHERE user_id IS NULL DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        if (inserted.Count == 1)
        {
            return new OpenedConversation(id, true);
        }

        // Otro envío la creó entre el SELECT y el INSERT; el SELECT va en una sentencia aparte, así ve lo commiteado.
        var raced = await FindByPhoneAsync(dbContext, tenantId, connectionId, waId, cancellationToken)
            ?? throw new InvalidOperationException("The conversation that blocked the insert could not be found.");
        return new OpenedConversation(raced, false);
    }

    /// <summary>A-12 y P4: el cliente que quedó sostenido (el pedido, o el que queda si lo fusionaron), que es el que se escribe. Si se
    /// borró mientras esto esperaba el candado, el mismo 404 <c>messaging.customer.not_found</c> que responde iniciar una conversación
    /// con un cliente que no existe (<c>StartConversationHandler</c>).</summary>
    private async Task<Guid> HoldOrNotFoundAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        await customerReferences.HoldAsync(tenantId, customerId, cancellationToken)
            ?? throw new ResourceNotFoundException(MessagingErrorCodes.CustomerNotFound, $"Customer '{customerId}' was not found.");

    public Task<Guid?> FindByPhoneAsync(Guid tenantId, Guid connectionId, string waId, CancellationToken cancellationToken) =>
        FindByPhoneAsync(dbContext, tenantId, connectionId, waId, cancellationToken);

    /// <summary>Los pasos (2) y (4) de <see cref="FindAsync"/>: la conversación con BSUID de ese número y, si no, la fila vieja. Spec
    /// 2026-10-29: la importación del historial busca igual (<c>CoexistenceIngestion</c>).</summary>
    internal static async Task<Guid?> FindByPhoneAsync(
        MessagingDbContext dbContext, Guid tenantId, Guid connectionId, string waId, CancellationToken cancellationToken)
    {
        var byPhone = await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM messaging.conversations
            WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND user_id IS NOT NULL AND wa_id = {waId}
            ORDER BY last_activity_at DESC, id DESC LIMIT 1
            """).ToListAsync(cancellationToken);
        if (byPhone.Count == 1)
        {
            return byPhone[0];
        }

        var legacy = await dbContext.Database.SqlQuery<Guid>(
            $"""SELECT id AS "Value" FROM messaging.conversations WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND user_id IS NULL AND wa_id = {waId}""")
            .ToListAsync(cancellationToken);
        return legacy.Count == 1 ? legacy[0] : null;
    }

    /// <summary>
    /// Orden (spec 2026-10-24 §4.3): (1) por BSUID del cliente; (2) la conversación con BSUID de la conexión que tiene ese <c>wa_id</c>, la
    /// de actividad más reciente: es la que recibe las respuestas, y va antes que (3) porque una huérfana de <c>customer_id</c> del defecto
    /// anterior no puede ganarle; (3) por <c>customer_id</c>, la más reciente; (4) la fila vieja sin BSUID con ese teléfono. El
    /// <c>customer_id</c> de la encontrada no cambia (cambiarlo es <c>PUT …/customer</c>) y las huérfanas existentes no se tocan.
    /// </summary>
    private async Task<Guid?> FindAsync(
        Guid tenantId, Guid connectionId, Guid customerId, string? userId, string? waId, CancellationToken cancellationToken)
    {
        if (userId is not null)
        {
            var byUser = await dbContext.Database.SqlQuery<Guid>(
                $"""SELECT id AS "Value" FROM messaging.conversations WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND user_id = {userId}""")
                .ToListAsync(cancellationToken);
            if (byUser.Count == 1)
            {
                return byUser[0];
            }
        }

        if (waId is not null)
        {
            // La conversación con BSUID de ese número es la que recibe las respuestas: gana a una huérfana de `customer_id` (CD-10).
            var byPhone = await dbContext.Database.SqlQuery<Guid>(
                $"""
                SELECT id AS "Value" FROM messaging.conversations
                WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND user_id IS NOT NULL AND wa_id = {waId}
                ORDER BY last_activity_at DESC, id DESC LIMIT 1
                """).ToListAsync(cancellationToken);
            if (byPhone.Count == 1)
            {
                return byPhone[0];
            }
        }

        var byCustomer = await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM messaging.conversations
            WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND customer_id = {customerId}
            ORDER BY last_activity_at DESC, id DESC LIMIT 1
            """).ToListAsync(cancellationToken);
        if (byCustomer.Count == 1)
        {
            return byCustomer[0];
        }

        if (waId is not null)
        {
            var legacy = await dbContext.Database.SqlQuery<Guid>(
                $"""SELECT id AS "Value" FROM messaging.conversations WHERE tenant_id = {tenantId} AND connection_id = {connectionId} AND user_id IS NULL AND wa_id = {waId}""")
                .ToListAsync(cancellationToken);
            if (legacy.Count == 1)
            {
                return legacy[0];
            }
        }

        return null;
    }

    /// <summary>Los dígitos del E.164 (el <c>wa_id</c> de Meta no lleva «+»); <c>null</c> si no hay ninguno.</summary>
    private static string? DigitsOf(string? phoneE164)
    {
        var digits = phoneE164 is null ? string.Empty : new string(phoneE164.Where(char.IsAsciiDigit).ToArray());
        return digits.Length == 0 ? null : digits;
    }
}
