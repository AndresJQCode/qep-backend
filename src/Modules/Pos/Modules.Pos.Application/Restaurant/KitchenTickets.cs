using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Arma la comanda de la cocina, para la lista y para «listo».</summary>
internal static class KitchenTickets
{
    public static KitchenTicketDto ToDto(KitchenRound round, string tableName, TenantCalendar calendar) =>
        new(
            round.Id.Value,
            round.CheckId.Value,
            tableName,
            round.WaiterName,
            round.SentAt,
            calendar.ToLocal(round.SentAt),
            [.. round.KitchenItems.Select(item => new KitchenTicketItemDto(
                item.Id.Value, item.ProductName, item.Quantity, item.Note, item.Status.ToString()))]);
}
