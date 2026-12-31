using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Con qué se calcula la propina sugerida de una cuenta.</summary>
/// <param name="EffectiveTax">La tasa que cobraría la caja de quien pregunta para una tasa guardada.</param>
public sealed record TipContext(decimal Percentage, PriceRounding Rounding, Func<int, int> EffectiveTax);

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
        var tip = await TipContextAsync(check, cancellationToken);
        var suggested = Tip.Suggest(check.RemainingNetTotal(tip.EffectiveTax), tip.Percentage, tip.Rounding);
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
            [.. check.Rounds.Select(round => ToDto(check, round, tip, calendar))],
            check.BillRequestedAt is not null,
            tip.Percentage,
            suggested,
            check.Total - check.RemainingTotal,
            check.RemainingTotal);
    }

    /// <summary>
    /// El porcentaje configurado, el redondeo de la moneda de la cuenta y el IVA de la caja abierta de quien pregunta (sin caja, la
    /// tasa guardada de cada plato). Sin comandas no se leen la caja ni el redondeo: no hay nada que sugerir.
    /// </summary>
    public async Task<TipContext> TipContextAsync(TableCheck check, CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(check.TenantId, forUpdate: false, cancellationToken);
        var percentage = stored?.SuggestedTipPercentage ?? RestaurantLimits.DefaultSuggestedTipPercentage;
        if (check.Currency is not { } currency)
        {
            return new TipContext(percentage, TableCheck.FixedPrices, tax => tax);
        }

        var selling = await PosSellingCurrency.ResolveContextAsync(
            sessions, membershipDirectory, tenantDefaultCurrency, executionContext, check.TenantId, cancellationToken);
        var rounding = await priceRounding.GetAsync(check.TenantId, currency, cancellationToken);
        return new TipContext(percentage, rounding, selling.EffectiveTaxPercentage);
    }

    /// <summary>Abierta, la cuenta muestra el nombre que la mesa tiene hoy; cerrada, la foto.</summary>
    public static async Task<string> TableNameAsync(
        TableCheck check, IFloorRepository floors, CancellationToken cancellationToken) =>
        check.Status == TableCheckStatus.Open
            ? await floors.FindTableNameAsync(check.TenantId, check.TableId, cancellationToken) ?? check.TableName
            : check.TableName;

    private static KitchenRoundDto ToDto(TableCheck check, KitchenRound round, TipContext tip, TenantCalendar calendar) =>
        new(
            round.Id.Value,
            round.WaiterName,
            round.SentAt,
            calendar.ToLocal(round.SentAt),
            [.. round.Items.Select(item => ToDto(check, item, tip, calendar))]);

    private static CheckItemDto ToDto(TableCheck check, CheckItem item, TipContext tip, TenantCalendar calendar)
    {
        // Nunca PaidQuantity directo: una cuenta cobrada antes de dividir la cuenta no lo guardó y está pagada por su estado.
        var remaining = check.RemainingQuantityOf(item);
        var paid = item.Status == CheckItemStatus.Cancelled ? 0m : item.Quantity - remaining;
        var unitNet = VatIncludedLine.Compute(
            1m, item.UnitPrice, 0m, tip.EffectiveTax(item.TaxPercentage), TableCheck.FixedPrices).Subtotal;

        return new(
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
            item.SkipsKitchen,
            paid,
            remaining,
            check.RemainingAmountOf(item),
            Tip.Suggest(unitNet, tip.Percentage, TableCheck.FixedPrices));
    }
}
