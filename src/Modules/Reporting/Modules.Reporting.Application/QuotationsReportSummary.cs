using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Reporting.Application;

/// <summary>
/// El resumen del reporte de cotizaciones. Hermano del de pedidos —mismos filtros que el listado
/// menos la paginación, mismo permiso, mismo motivo para existir— pero con dos cosas propias que
/// un pedido no tiene.
///
/// La primera es <see cref="ByStatus"/>: una cotización vive en cinco estados y un pedido en
/// uno, así que acá el reparto por estado **es** el reporte, no un detalle.
///
/// La segunda es <see cref="Validity"/> y <see cref="Expiring"/>: una cotización enviada tiene
/// fecha de vencimiento, y lo que el negocio necesita saber no es cuántas hay sino **cuánta plata
/// se vence esta semana**. Eso no sale de un listado ordenado por fecha de creación.
///
/// **No hay estado «Aprobada».** Convertir una cotización en pedido la deja en <c>Converted</c>.
/// Las que se convirtieron antes de que ese estado existiera siguen en <c>Sent</c> (no hubo
/// backfill), así que cuántas terminaron en pedido se lee en el reporte de pedidos, no acá.
///
/// <para>Subtotals, TaxAmounts and Totals carry one amount per currency with quotations in the
/// window (spec, Reports). The counts stay single numbers: a quotation is one quotation in any
/// currency.</para>
/// <para>Freight: <c>Total</c> ya incluye el envío cobrado, mientras que <c>Subtotal</c> y <c>TaxAmount</c>
/// son sólo de los productos. El envío viaja en <c>FreightSubtotals</c> y <c>FreightTaxAmounts</c> (una
/// cifra por moneda) para que el panel cierre <c>subtotal + IVA + envío + IVA del envío = total</c> sin
/// restar nada: un total que no cierra se explica con un campo, no con una omisión (spec 2026-10-17 §7).</para>
/// <para>Sin <c>projects.manage</c> las cotizaciones de proyecto con plan no entran en ningún número del resumen (tarjeta 518), y
/// por eso los conteos y montos cuadran entre sí y con el listado.</para>
/// </summary>
public sealed record QuotationsReportSummaryDto(
    int QuotationCount,
    IReadOnlyList<ReportMoneyDto> Subtotals,
    IReadOnlyList<ReportMoneyDto> TaxAmounts,
    IReadOnlyList<ReportMoneyDto> FreightSubtotals,
    IReadOnlyList<ReportMoneyDto> FreightTaxAmounts,
    IReadOnlyList<ReportMoneyDto> Totals,
    IReadOnlyList<ReportMonthlyPointDto> Monthly,
    IReadOnlyList<ReportStatusSliceDto> ByStatus,
    IReadOnlyList<ReportRankEntryDto> ByAdvisor,
    QuotationValidityDto Validity,
    IReadOnlyList<QuotationExpiringDto> Expiring,
    ReportComparisonDto? Previous);

/// <summary>
/// Un estado del enum con su conteo y su monto.
///
/// <c>Status</c> viaja como el nombre del enum (<c>Sent</c>), igual que en
/// <see cref="QuotationsReportItemDto"/>: la traducción es del frontend, que ya tiene el
/// diccionario. **Vienen los cinco siempre**, incluso en cero: un estado que desaparece de la
/// respuesta obligaría a la pantalla a saber cuáles existen para dibujar el que falta.
/// </summary>
public sealed record ReportStatusSliceDto(string Status, int Count, IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>
/// Cuánta plata se vence y cuándo, sobre las cotizaciones **en estado <c>Sent</c>**: las únicas
/// que todavía pueden convertirse. Un borrador no vence porque no salió, y una anulada ya no
/// interesa.
///
/// Los tramos se cuentan en días contra hoy, con hoy incluido en el primero. <c>Expired</c> son
/// las que ya pasaron de fecha pero el backend todavía no movió a <c>Expired</c> — que es un
/// estado distinto de este tramo, y por eso los números no coinciden con
/// <see cref="QuotationsReportSummaryDto.ByStatus"/>.
///
/// <c>WithoutExpiry</c> son las enviadas sin <c>ValidUntil</c>. El dominio lo permite
/// (<c>DateOnly?</c>), así que existen y no entran en ningún tramo; se cuentan aparte en vez de
/// desaparecer, porque un total que no cierra sin explicación es peor que un número más.
/// </summary>
public sealed record QuotationValidityDto(
    ReportBucketDto Expired,
    ReportBucketDto WithinSevenDays,
    ReportBucketDto WithinThirtyDays,
    ReportBucketDto Beyond,
    int WithoutExpiry);

/// <summary>Un tramo: cuántas y por cuánto. The amount is per currency, like every money
/// figure of the report.</summary>
public sealed record ReportBucketDto(int Count, IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>
/// Una cotización que vence pronto: la única vista de fila que sobrevive en un panel de
/// estadísticas, porque es una **cola de trabajo** — hay algo que hacer con cada renglón antes de
/// una fecha.
///
/// Ordenadas por monto y no por fecha: lo que decide a cuál llamar primero es la plata en juego.
/// Default-currency quotations come first, then by total (plan decision A10): amounts only compare
/// within one currency.
/// </summary>
/// <param name="Currency">The quotation's currency: every amount of this row is in it.</param>
/// <param name="DaysLeft">Días entre hoy y el vencimiento. Cero es «vence hoy»; nunca es
/// negativo, porque lo ya vencido no entra en esta lista.</param>
/// <param name="AdvisorName">El <b>email</b> del asesor, no su nombre. Ver
/// <see cref="OrdersReportItemDto"/>.</param>
public sealed record QuotationExpiringDto(
    Guid QuotationId,
    string QuotationNumber,
    DateOnly ValidUntil,
    int DaysLeft,
    string? ClientName,
    string? ClientCuc,
    string? AdvisorName,
    string Currency,
    decimal Total);

/// <summary>
/// Lo que el handler le fija al origen. Va como un record y no como cuatro parámetros sueltos
/// porque tres de los cuatro son topes que sólo el handler decide, y el cuarto —<c>Today</c>— es
/// el que hace que el resultado dependa del reloj: tenerlo explícito en la firma es lo que
/// permite probar los tramos con una fecha fija en vez de con la de la máquina.
/// </summary>
public sealed record QuotationsSummaryOptions(
    int RankSize,
    DateOnly Today,
    int ExpiringWithinDays,
    int ExpiringSize);

/// <summary>Lo que devuelve el origen: el resumen de **una** ventana, sin comparación. Ver
/// <see cref="OrdersReportAggregate"/>.</summary>
public sealed record QuotationsReportAggregate(
    int QuotationCount,
    IReadOnlyList<ReportMoneyDto> Subtotals,
    IReadOnlyList<ReportMoneyDto> TaxAmounts,
    IReadOnlyList<ReportMoneyDto> FreightSubtotals,
    IReadOnlyList<ReportMoneyDto> FreightTaxAmounts,
    IReadOnlyList<ReportMoneyDto> Totals,
    IReadOnlyList<ReportMonthlyPointDto> Monthly,
    IReadOnlyList<ReportStatusSliceDto> ByStatus,
    IReadOnlyList<ReportRankEntryDto> ByAdvisor,
    QuotationValidityDto Validity,
    IReadOnlyList<QuotationExpiringDto> Expiring);

/// <summary>El resumen agregado del reporte de cotizaciones. Ver
/// <see cref="GetOrdersReportSummaryQuery"/>.</summary>
public sealed record GetQuotationsReportSummaryQuery(QuotationsReportFilter Filter)
    : IQuery<QuotationsReportSummaryDto>;

public sealed class GetQuotationsReportSummaryHandler(
    IQuotationsReportSource source,
    IValidator<QuotationsReportFilter> validator,
    IExecutionContext executionContext,
    ITenantClock tenantClock,
    IMembershipDirectory membershipDirectory)
    : IQueryHandler<GetQuotationsReportSummaryQuery, QuotationsReportSummaryDto>
{
    public async Task<QuotationsReportSummaryDto> HandleAsync(
        GetQuotationsReportSummaryQuery query,
        CancellationToken cancellationToken)
    {
        // Autorizar primero, siempre: antes de validar y antes de tocar ningún origen de datos.
        ReportingAuthorization.EnsureAuthorized(
            executionContext, query.Filter.TenantId, ReportingPermissions.QuotationRead);
        // Sin reporting.all_advisors.read, el asesor lo decide quien llama y no la URL. Se acota
        // el filtro una sola vez, acá arriba, para que el ranking por asesor, la cola de
        // vencimientos y la ventana anterior hereden el mismo alcance.
        var filter = query.Filter with
        {
            AdvisorId = await ReportingAuthorization.ScopeAdvisorAsync(
                executionContext,
                membershipDirectory,
                query.Filter.TenantId,
                query.Filter.AdvisorId,
                cancellationToken),
        };
        await validator.ValidateAndThrowAsync(filter, cancellationToken);

        // El rango y la ventana anterior se cortan con el mismo calendario (spec 2026-09-17, punto 4).
        var calendar = await tenantClock.GetAsync(filter.TenantId, cancellationToken);
        // Sin projects.manage no entran las de proyecto con plan (tarjeta 518); la ventana anterior lo hereda del criterio.
        var criteria = filter.ToCriteria(calendar, ReportingAuthorization.CanSeeProjectPlans(executionContext));
        // "Hoy" es el día del tenant, el mismo en el que se corta el rango (spec 2026-09-17, punto 6):
        // "vencidas", "por vencer" y DaysLeft no pueden adelantarse un día desde las 19:00 en Bogotá.
        var options = new QuotationsSummaryOptions(
            ReportSummaryRules.RankSize,
            calendar.Today,
            ReportSummaryRules.ExpiringWithinDays,
            ReportSummaryRules.ExpiringSize);

        var current = await source.SummarizeAsync(criteria, options, cancellationToken);

        return new QuotationsReportSummaryDto(
            current.QuotationCount,
            current.Subtotals,
            current.TaxAmounts,
            current.FreightSubtotals,
            current.FreightTaxAmounts,
            current.Totals,
            current.Monthly,
            current.ByStatus,
            current.ByAdvisor,
            current.Validity,
            current.Expiring,
            await SummarizePrecedingAsync(filter, criteria, calendar, options, cancellationToken));
    }

    /// <summary>
    /// El período anterior, con los mismos filtros y otra ventana. Ver
    /// <c>GetOrdersReportSummaryHandler.SummarizePrecedingAsync</c>: se copia el criterio entero
    /// cambiando sólo las fechas, para que asesor, cliente, estado y alcance de proyecto viajen igual.
    ///
    /// De la ventana anterior sólo se usan el conteo y el monto, pero se pide el resumen completo:
    /// una segunda firma en el puerto sólo para esto sería un método más que mantener sincronizado
    /// con el primero.
    /// </summary>
    private async Task<ReportComparisonDto?> SummarizePrecedingAsync(
        QuotationsReportFilter filter,
        QuotationsReportCriteria criteria,
        TenantCalendar calendar,
        QuotationsSummaryOptions options,
        CancellationToken cancellationToken)
    {
        if (ReportComparisonWindow.Preceding(filter.From, filter.To) is not { } window)
        {
            return null;
        }

        var preceding = await source.SummarizeAsync(
            criteria with { Period = ReportPeriod.Of(calendar, window.From, window.To) },
            // Sin cola de vencimientos ni ranking en la ventana anterior: de ella sólo se lee el
            // conteo y el monto, y pedirlos serían cuatro consultas que nadie mira.
            options with { RankSize = 0, ExpiringSize = 0 },
            cancellationToken);

        return new ReportComparisonDto(preceding.QuotationCount, preceding.Totals);
    }
}
