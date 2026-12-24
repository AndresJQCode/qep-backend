using BuildingBlocks.Application;
using FluentValidation;
using Modules.Messaging.Domain;
using Modules.Tenancy.Application;

namespace Modules.Messaging.Application;

public sealed record TakeConversationCommand(Guid TenantId, Guid ConversationId, long ExpectedVersion) : ICommand<ConversationSummary>;

public sealed record TransferConversationCommand(Guid TenantId, Guid ConversationId, Guid? MemberId, long ExpectedVersion) : ICommand<ConversationSummary>;

public sealed record ReleaseConversationCommand(Guid TenantId, Guid ConversationId, long ExpectedVersion) : ICommand<ConversationSummary>;

public sealed record ChangeConversationCustomerCommand(Guid TenantId, Guid ConversationId, Guid? CustomerId, long ExpectedVersion)
    : ICommand<ConversationSummary>;

public sealed class TransferConversationValidator : AbstractValidator<TransferConversationCommand>
{
    public TransferConversationValidator() =>
        RuleFor(command => command.MemberId).NotNull().NotEqual(Guid.Empty)
            .WithMessage("Elige a quién transferir la conversación.");
}

/// <summary>Spec 2026-10-10 §8.4, el orden de los tres: tenant, permiso y módulo → conversación del tenant (404) →
/// membresía activa de quien llama (403) → [transfer: puede responder (422)] → If-Match (412) → agregado → evento y
/// auditoría en la misma transacción → 200 ConversationSummary. Sin cambio (D-A2, P8): 200 sin subir la versión.</summary>
public sealed class ConversationAssignmentSteps(
    IConversationRepository repository,
    IConversationQueries queries,
    IMessagingUnitOfWork unitOfWork,
    IMessagingAuditRecorder audit,
    IConversationEvents events,
    ConversationSummaryBuilder summaries,
    CallerMembership caller,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IClock clock,
    ConversationChangeNotice notice)
{
    public async Task<(Conversation Conversation, Guid Member)> LoadAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken)
    {
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, tenantId, MessagingPermissions.ConversationManage, cancellationToken);
        var conversation = await repository.FindAsync(tenantId, conversationId, cancellationToken)
            ?? throw MessagingNotFound.Conversation(conversationId);
        var member = await caller.FindAsync(tenantId, cancellationToken)
            ?? throw new RequestForbiddenException("authorization.denied", "The subject does not have an active membership in this tenant.");
        return (conversation, member);
    }

    public DateTimeOffset Now => clock.UtcNow;

    public async Task<ConversationSummary> CommitAsync(
        Guid tenantId, Conversation conversation, IReadOnlyList<ConversationEvent> changes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (changes.Count > 0)
        {
            // Dos eventos del mismo cambio deben leerse en orden; los GUID v7 no lo garantizan dentro del mismo milisegundo,
            // así que el n-ésimo evento lleva n microsegundos más (la precisión de Postgres).
            for (var position = 0; position < changes.Count; position++)
            {
                var change = changes[position];
                events.Record(tenantId, conversation.ConnectionId, conversation.Id, change, now.AddTicks(10 * position));
                audit.Record(tenantId, executionContext.SubjectId, MessagingAuditActions.ForEvent(change.Type), conversation.Id, now);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            // Spec 2026-10-14: después del commit, para que las otras pestañas y el otro asesor relean la asignación.
            // Spec 2026-12-11: el aviso no deshace ni falla un cambio que ya está guardado (ConversationChangeNotice registra el fallo).
            await notice.NotifyAsync(tenantId, conversation.Id);
        }

        return await summaries.BuildOneAsync(tenantId, (await queries.FindAsync(tenantId, conversation.Id, cancellationToken))!, cancellationToken);
    }

    /// <summary>Cuántas veces se aplica el cambio antes de dejar subir el 412 (<see cref="CommitWithRetryAsync"/>).</summary>
    public const int ConflictAttempts = 3;

    /// <summary>Spec 2026-10-26 §3.2: guarda un cambio que un servicio externo ya aceptó (Meta bloqueó el número), así que un conflicto
    /// de versión no se le devuelve al cliente como «recarga»: se descarta lo pendiente, se relee la conversación y se vuelve a
    /// aplicar. Si <paramref name="apply"/> devuelve <c>null</c>, otro request ya dejó ese estado y no hay evento. Agotados los intentos
    /// sube el 412; lo de afuera nunca se deshace.</summary>
    public async Task<ConversationSummary> CommitWithRetryAsync(
        Guid tenantId, Conversation conversation, Func<Conversation, ConversationEvent?> apply, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apply);
        for (var attempt = 1; ; attempt++)
        {
            var change = apply(conversation);
            try
            {
                return await CommitAsync(tenantId, conversation, change is null ? [] : [change], now, cancellationToken);
            }
            catch (RequestConcurrencyException) when (attempt < ConflictAttempts)
            {
                // Sin descartar, la conversación vieja seguiría en el tracker (FindAsync la devolvería tal cual) y el evento y la
                // auditoría del intento fallido se guardarían junto con los del siguiente.
                unitOfWork.DiscardPendingChanges();
                conversation = await repository.FindAsync(tenantId, conversation.Id, cancellationToken)
                    ?? throw MessagingNotFound.Conversation(conversation.Id);
            }
        }
    }

    /// <summary>Spec 2026-10-26 §3.3, dos asesores a la vez: relee la conversación sin el tracker (la entidad cargada al empezar es
    /// la de antes del otro request) y devuelve su resumen sólo si ya quedó bloqueada (<paramref name="blocked"/>) o desbloqueada.
    /// <c>null</c> si no: el rechazo de Meta es de verdad.</summary>
    public async Task<ConversationSummary?> SummaryIfBlockedAsync(Guid tenantId, Guid conversationId, bool blocked, CancellationToken cancellationToken)
    {
        var row = await queries.FindAsync(tenantId, conversationId, cancellationToken);
        return row is not null && row.BlockedAt is not null == blocked ? await summaries.BuildOneAsync(tenantId, row, cancellationToken) : null;
    }
}

/// <summary>Spec 2026-11-03 D-6: tomar una conversación con asistente encola la señal que suelta la corrida viva, en el mismo guardado.</summary>
public sealed class TakeConversationHandler(ConversationAssignmentSteps steps, IAutomationInbox inbox, IBotDelegationRepository delegations)
    : ICommandHandler<TakeConversationCommand, ConversationSummary>
{
    public async Task<ConversationSummary> HandleAsync(TakeConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (conversation, member) = await steps.LoadAsync(command.TenantId, command.ConversationId, cancellationToken);
        ConversationConcurrency.EnsureVersion(conversation, command.ExpectedVersion);
        var now = steps.Now;
        var before = conversation.AutomationStatus;
        var beforeBot = conversation.AutomationBotKind;
        var beforeDelegation = conversation.AutomationDelegationId;
        var changes = conversation.Take(member, now);
        await inbox.EnqueueIfAssistedAsync(delegations, conversation, before, beforeBot, beforeDelegation, changes.Count, now, cancellationToken);
        return await steps.CommitAsync(command.TenantId, conversation, changes, now, cancellationToken);
    }
}

public sealed class TransferConversationHandler(
    ConversationAssignmentSteps steps, IMessagingAssignees assignees, IValidator<TransferConversationCommand> validator, IAutomationInbox inbox,
    IBotDelegationRepository delegations)
    : ICommandHandler<TransferConversationCommand, ConversationSummary>
{
    public async Task<ConversationSummary> HandleAsync(TransferConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var (conversation, member) = await steps.LoadAsync(command.TenantId, command.ConversationId, cancellationToken);
        var target = command.MemberId!.Value;
        // §11: una membresía de otro tenant responde igual que una inexistente o sin manage; no confirma nada.
        if (!await assignees.CanReplyAsync(command.TenantId, target, cancellationToken))
        {
            throw new MessagingDomainException(MessagingErrorCodes.AssigneeCannotReply, "That member cannot answer conversations in this tenant.");
        }

        ConversationConcurrency.EnsureVersion(conversation, command.ExpectedVersion);
        var now = steps.Now;
        var before = conversation.AutomationStatus;
        var beforeBot = conversation.AutomationBotKind;
        var beforeDelegation = conversation.AutomationDelegationId;
        var changes = conversation.TransferTo(member, target, now);
        await inbox.EnqueueIfAssistedAsync(delegations, conversation, before, beforeBot, beforeDelegation, changes.Count, now, cancellationToken);
        return await steps.CommitAsync(command.TenantId, conversation, changes, now, cancellationToken);
    }
}

public sealed class ReleaseConversationHandler(ConversationAssignmentSteps steps) : ICommandHandler<ReleaseConversationCommand, ConversationSummary>
{
    public async Task<ConversationSummary> HandleAsync(ReleaseConversationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (conversation, member) = await steps.LoadAsync(command.TenantId, command.ConversationId, cancellationToken);
        ConversationConcurrency.EnsureVersion(conversation, command.ExpectedVersion);
        var now = steps.Now;
        return await steps.CommitAsync(command.TenantId, conversation, ReleasedAsList(conversation.Release(member, now)), now, cancellationToken);
    }

    private static IReadOnlyList<ConversationEvent> ReleasedAsList(ConversationEvent? change) => change is null ? [] : [change];
}

public sealed class ChangeConversationCustomerValidator : AbstractValidator<ChangeConversationCustomerCommand>
{
    public ChangeConversationCustomerValidator() =>
        RuleFor(command => command.CustomerId).NotNull().NotEqual(Guid.Empty)
            .WithMessage("Elige el cliente de la conversación.");
}

/// <summary>Spec 2026-10-24 §4.2: cambia el cliente principal de la conversación. Autoriza antes de validar (no copia el orden de
/// transferir): tenant, permiso y módulo → conversación (404) → membresía activa → validación → el cliente existe en el tenant
/// (422, igual si es de otro tenant) → If-Match (412) → agregado → evento y auditoría. Sirve cualquier cliente del tenant, activo
/// o no (D-D7). El mismo cliente responde 200 sin evento, auditoría ni versión nueva.
/// <para>Lo que <b>no</b> se mueve (D-D8): el BSUID (sigue siendo del cliente que lo registró), los negocios y el triage del
/// embudo y los mensajes ya enviados. Lo que sigue a la conversación porque lee <c>customer_id</c>: el opt-out por botón y por
/// 131050, el asignado heredero, la búsqueda y el filtro por etiqueta y el triage pendiente.</para></summary>
public sealed class ChangeConversationCustomerHandler(
    ConversationAssignmentSteps steps,
    IMessagingCustomerDirectory customers,
    IValidator<ChangeConversationCustomerCommand> validator,
    IMessagingUnitOfWork unitOfWork,
    IMessagingCustomerReferenceLock customerReferences)
    : ICommandHandler<ChangeConversationCustomerCommand, ConversationSummary>
{
    public async Task<ConversationSummary> HandleAsync(ChangeConversationCustomerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (conversation, member) = await steps.LoadAsync(command.TenantId, command.ConversationId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        // Spec 2026-10-24 §3.3: nada nuevo se le asigna a un fusionado. Elegirlo desde una pestaña vieja deja la conversación a
        // nombre del que quedó (si ya era ese, responde como «el mismo cliente»).
        var customerId = await customers.ResolveSurvivorAsync(command.TenantId, command.CustomerId!.Value, cancellationToken);
        var found = await customers.FindRefsAsync(command.TenantId, [customerId], cancellationToken);
        if (!found.ContainsKey(customerId))
        {
            throw new MessagingDomainException(MessagingErrorCodes.ConversationCustomerNotFound, "That customer does not exist in this tenant.");
        }

        // Borrar clientes (A-12 y P4): la lectura de arriba va por Customers, sin candado, y el cliente puede estar borrándose. El
        // candado compartido se toma en la transacción que guarda y, ya con él, se vuelve a comprobar el cliente: si el borrado ganó,
        // el mismo 422 de un cliente que no existe, y la conversación se queda con el que tenía.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Fusionar clientes (tarjeta 602): si lo fusionaron mientras esto esperaba el candado, la conversación pasa al que queda.
        var held = await customerReferences.HoldAsync(command.TenantId, customerId, cancellationToken)
            ?? throw new MessagingDomainException(MessagingErrorCodes.ConversationCustomerNotFound, "That customer does not exist in this tenant.");

        ConversationConcurrency.EnsureVersion(conversation, command.ExpectedVersion);
        var now = steps.Now;
        // Volver a elegir al cliente que la conversación ya tenía al cargarla sigue siendo «el mismo cliente» (D-A2) aunque lo hayan
        // fusionado mientras esperaba: la fusión ya movió la conversación al que queda, y registrar un cambio A→B sería un evento, una
        // auditoría y una versión que nadie pidió. La entidad cargada antes del candado aún dice A; por eso se compara con lo pedido.
        var target = conversation.CustomerId == command.CustomerId ? conversation.CustomerId.Value : held;
        var summary = await steps.CommitAsync(command.TenantId, conversation, conversation.ChangeCustomer(target, member, now), now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return summary;
    }
}
