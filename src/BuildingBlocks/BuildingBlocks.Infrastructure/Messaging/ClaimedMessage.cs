namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// Un mensaje ya reclamado: el scope en el que se procesa, su <c>DbContext</c>, el registro del outbox, el instante del reclamo y los
/// intentos contando éste (el primer reclamo es 1).
/// </summary>
public sealed record ClaimedMessage<TContext, TRecord>(
    IServiceProvider Services, TContext DbContext, TRecord Record, DateTimeOffset Now, int Attempts);
