using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Spec 982: <c>pos.check-item.ready.v1</c> en la proyección de outbox, en el mismo <c>SaveChanges</c> que el plato marcado.
/// Notifications lo consume para avisar al celular del mesero.
/// </summary>
public interface ICheckItemEventPublisher
{
    /// <summary>Se llama sólo cuando el plato pasa a listo, antes del guardado del caso de uso.</summary>
    void PublishReady(KitchenRound round, CheckItem item, DateTimeOffset occurredAt);
}

/// <summary>El contrato del evento. Los nombres en camelCase son el payload (System.Text.Json usa el nombre del parámetro).</summary>
public static class CheckItemEvents
{
    public const string ReadyEventName = "pos.check-item.ready.v1";

    /// <summary>El mesero es quien envió la comanda de ese plato, no quien abrió la mesa.</summary>
    public static CheckItemReadyEvent Ready(KitchenRound round, CheckItem item, DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(round);
        ArgumentNullException.ThrowIfNull(item);
        return new CheckItemReadyEvent(round.TenantId, round.CheckId.Value, item.Id.Value, round.WaiterId.Value, occurredAt);
    }
}

public sealed record CheckItemReadyEvent(Guid tenantId, Guid checkId, Guid itemId, Guid waiterId, DateTimeOffset occurredAt);
