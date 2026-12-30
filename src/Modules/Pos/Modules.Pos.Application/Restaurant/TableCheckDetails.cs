using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Arma la cuenta con sus comandas para enviar, cancelar y leer.</summary>
internal static class TableCheckDetails
{
    public static async Task<TableCheckDetailDto> BuildAsync(
        TableCheck check, IFloorRepository floors, ITenantClock tenantClock, CancellationToken cancellationToken)
    {
        var tableName = await TableNameAsync(check, floors, cancellationToken);
        var calendar = await tenantClock.GetAsync(check.TenantId, cancellationToken);

        return new TableCheckDetailDto(
            check.Id.Value,
            check.TableId,
            tableName,
            check.GuestCount,
            check.Status.ToString(),
            check.OpenedAt,
            calendar.ToLocal(check.OpenedAt),
            check.WaiterName,
            check.ItemsCount > 0,
            check.Currency,
            check.Total,
            [.. check.Rounds.Select(round => ToDto(round, calendar))]);
    }

    /// <summary>Abierta, la cuenta muestra el nombre que la mesa tiene hoy; cerrada, la foto.</summary>
    public static async Task<string> TableNameAsync(
        TableCheck check, IFloorRepository floors, CancellationToken cancellationToken) =>
        check.Status == TableCheckStatus.Open
            ? await floors.FindTableNameAsync(check.TenantId, check.TableId, cancellationToken) ?? check.TableName
            : check.TableName;

    private static KitchenRoundDto ToDto(KitchenRound round, TenantCalendar calendar) =>
        new(
            round.Id.Value,
            round.WaiterName,
            round.SentAt,
            calendar.ToLocal(round.SentAt),
            [.. round.Items.Select(item => ToDto(item, calendar))]);

    private static CheckItemDto ToDto(CheckItem item, TenantCalendar calendar) =>
        new(
            item.Id.Value,
            item.VariantId,
            item.ProductName,
            item.Quantity,
            item.UnitPrice,
            item.LineTotal,
            item.Note,
            item.Status.ToString(),
            item.CancelReason,
            item.CancelledAt,
            item.CancelledAt is { } cancelledAt ? calendar.ToLocal(cancelledAt) : null,
            item.SkipsKitchen);
}
