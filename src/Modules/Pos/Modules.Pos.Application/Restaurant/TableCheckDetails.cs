using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Arma la cuenta con sus comandas para enviar, cancelar, entregar y leer, con la propina sugerida ya calculada (spec 911): la
/// pantalla no puede calcular impuestos, y la configuración pide <c>restaurant.layout.manage</c>, que ni el cajero ni el mesero
/// tienen.
/// </summary>
public sealed class TableCheckDetails(
    IFloorRepository floors,
    IRestaurantSettingsRepository settings,
    ICashSessionRepository sessions,
    IMembershipDirectory membershipDirectory,
    ITenantDefaultCurrency tenantDefaultCurrency,
    ITenantPriceRounding priceRounding,
    ITenantClock tenantClock,
    IExecutionContext executionContext)
{
    public async Task<TableCheckDetailDto> BuildAsync(TableCheck check, CancellationToken cancellationToken)
    {
        var (percentage, suggested) = await SuggestTipAsync(check, cancellationToken);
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
            [.. check.Rounds.Select(round => ToDto(round, calendar))],
            check.BillRequestedAt is not null,
            percentage,
            suggested);
    }

    /// <summary>
    /// La sugerencia sobre el valor sin impuestos, con el IVA de la caja abierta de quien pregunta (sin caja, la tasa guardada de
    /// cada plato) y hacia abajo. Sin comandas es 0 y no se leen la caja ni el redondeo.
    /// </summary>
    private async Task<(decimal Percentage, decimal Amount)> SuggestTipAsync(
        TableCheck check, CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(check.TenantId, forUpdate: false, cancellationToken);
        var percentage = stored?.SuggestedTipPercentage ?? RestaurantLimits.DefaultSuggestedTipPercentage;
        if (check.Currency is not { } currency)
        {
            return (percentage, 0m);
        }

        var selling = await PosSellingCurrency.ResolveContextAsync(
            sessions, membershipDirectory, tenantDefaultCurrency, executionContext, check.TenantId, cancellationToken);
        var rounding = await priceRounding.GetAsync(check.TenantId, currency, cancellationToken);
        return (percentage, Tip.Suggest(check.RemainingNetTotal(selling.EffectiveTaxPercentage), percentage, rounding));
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
