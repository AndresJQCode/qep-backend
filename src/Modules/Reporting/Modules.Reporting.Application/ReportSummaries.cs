namespace Modules.Reporting.Application;

/// <summary>
/// El resumen del reporte de pedidos: lo que hace falta para dibujar el panel entero sin bajarse
/// una sola fila.
///
/// Existe porque el listado paginado **no puede** contestar esto. Sumar 418 pedidos del lado del
/// cliente serían nueve peticiones de 50 filas y seguiría estando mal en cuanto cambie un filtro;
/// y con el tope de <c>MaxPageSize</c> ni siquiera hay forma de pedir el periodo completo. Un
/// total que se calcula sobre la página que se está mirando es un número equivocado con cara de
/// número correcto.
///
/// Toma **exactamente los mismos filtros que el listado**, menos la paginación. Que los dos
/// caminos compartan <see cref="OrdersReportFilter"/> es lo que hace imposible que el panel y la
/// tabla hablen de conjuntos distintos.
///
/// <para>**Desde el spec 2026-10-23 cuenta pedidos y ventas POS.** <c>OrderCount</c>, los importes,
/// <c>Monthly</c>, <c>ByAdvisor</c> (el cajero entra como asesor) y <c>Previous</c> suman las dos
/// fuentes, sin lo anulado: ni el pedido <c>Cancelled</c> ni la venta <c>Voided</c> cuentan. El
/// nombre <c>OrderCount</c> se mantiene porque es el contrato con el frontend; léase «ventas del
/// periodo». <c>BySource</c> dice cuánto aporta cada origen, y <c>WithoutClient</c> explica lo que
/// <c>ByClient</c> no cubre.</para>
/// <para>**Desde la tarjeta 666 cuenta también los cobros facturados de proyectos** (<c>Source = "Project"</c>): un cobro
/// <c>Invoiced</c> o <c>Paid</c> es una venta, una sola vez, en la fecha de su factura, y se cuenta a quien era responsable del proyecto al facturar.
/// Entra en todos los agregados por la misma base del listado, así que el resumen y la tabla cuadran.</para>
/// <para>Subtotals, TaxAmounts and Totals carry one amount per currency with orders in the
/// window (spec, Reports). The counts stay single numbers: an order is one order in any
/// currency.</para>
/// <para>Freight: <c>Total</c> ya incluye el envío cobrado, mientras que <c>Subtotal</c> y <c>TaxAmount</c>
/// son sólo de los productos. El envío viaja en <c>FreightSubtotals</c> y <c>FreightTaxAmounts</c> (una
/// cifra por moneda) para que el panel cierre <c>subtotal + IVA + envío + IVA del envío = total</c> sin
/// restar nada: un total que no cierra se explica con un campo, no con una omisión (spec 2026-10-17 §7).</para>
/// </summary>
public sealed record OrdersReportSummaryDto(
    int OrderCount,
    IReadOnlyList<ReportMoneyDto> Subtotals,
    IReadOnlyList<ReportMoneyDto> TaxAmounts,
    IReadOnlyList<ReportMoneyDto> FreightSubtotals,
    IReadOnlyList<ReportMoneyDto> FreightTaxAmounts,
    IReadOnlyList<ReportMoneyDto> Totals,
    IReadOnlyList<ReportMonthlyPointDto> Monthly,
    IReadOnlyList<ReportRankEntryDto> ByAdvisor,
    IReadOnlyList<ReportRankEntryDto> ByClient,
    IReadOnlyList<ReportSourceSliceDto> BySource,
    ReportWithoutClientDto WithoutClient,
    ReportComparisonDto? Previous);

/// <summary>
/// Un origen del reporte de pedidos (<c>Quotation</c>, <c>Manual</c>, <c>Shopify</c>, <c>Pos</c>, <c>Store</c>,
/// <c>Wholesale</c> o <c>Project</c>) con su conteo y su total por moneda, sin lo anulado.
///
/// **Vienen las siete siempre, en ese orden fijo (<c>Project</c> de última), incluso en cero** —también con el filtro
/// <c>source</c> puesto, donde las otras vienen en cero—: un origen que desaparece obliga a
/// la pantalla a conocer el enum del backend para dibujar el que falta (mismo criterio que
/// <see cref="ReportStatusSliceDto"/>). El nombre viaja como el del enum; la etiqueta la pone el
/// frontend.
/// </summary>
public sealed record ReportSourceSliceDto(string Source, int Count, IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>
/// Las ventas POS a **consumidor final**, que no tienen ficha de cliente, con su conteo y total
/// por moneda. Viene siempre, en cero si no hay.
///
/// Existe porque no caben en el ranking por cliente. Como una entrada más, «Consumidor final» lo
/// encabezaría en todo tenant con mostrador y taparía a los clientes reales; dentro de «Otros», el
/// ranking no cerraría con menos de cinco clientes, porque <c>ReportRankFolding</c> no arma el
/// pliegue en ese caso. Por eso <c>ByClient</c> + <c>WithoutClient</c> = total: el resto se explica
/// con un campo y no con una omisión.
/// </summary>
public sealed record ReportWithoutClientDto(int Count, IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>
/// Un mes de la serie, con su año: sin el año, doce puntos de un rango de dos años se pisan de a
/// pares y la serie miente.
///
/// <c>Count</c> y <c>Totals</c> son de pedidos, ventas POS y Cobros de proyecto (facturados o pagados) del mes del
/// tenant, sin lo anulado (spec 2026-10-23 §3): la venta de las 23:00 del último día en Bogotá es de ese mes.
///
/// **Sólo vienen los meses con pedidos, ventas o Cobros.** Rellenar los vacíos con cero es una decisión de
/// presentación —depende del rango que el eje dibuje— y se toma en el frontend, no acá.
/// </summary>
public sealed record ReportMonthlyPointDto(int Year, int Month, int Count, IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>
/// Una fila del ranking por asesor o por cliente.
///
/// <c>Id</c> nulo es **la fila "Otros"**: todo lo que quedó fuera del tope, ya sumado.
///
/// <para>Ordered by the total in the tenant default currency, then by count (plan decision A10):
/// a total across currencies is not a number. Totals lists every currency of that entity; on the
/// "Otros" row it is the per-currency remainder.</para>
/// <c>EntityCount</c> dice cuántas entidades distintas agrupa (1 en una fila normal, el resto en
/// la de "Otros"), que es lo que le permite al frontend escribir "Otros (7)" sin adivinar.
///
/// <c>Label</c> del asesor es su **email**, no un nombre propio — ver
/// <see cref="OrdersReportItemDto"/>. <c>Secondary</c> lleva el CUC en el ranking de clientes y
/// viene nulo en el de asesores: un solo record para los dos porque tienen exactamente la misma
/// forma y ninguna razón para divergir.
/// </summary>
public sealed record ReportRankEntryDto(
    Guid? Id,
    string? Label,
    string? Secondary,
    int EntityCount,
    int Count,
    IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>El mismo cálculo sobre la ventana anterior, recortado a lo que un delta necesita: un
/// panel compara el total y el conteo, no la serie mensual entera.
///
/// <para>The previous window's count and its totals per currency, for a delta per
/// currency.</para></summary>
public sealed record ReportComparisonDto(int Count, IReadOnlyList<ReportMoneyDto> Totals);

/// <summary>
/// Lo que devuelve el origen de datos: el resumen de **una** ventana, sin comparación.
///
/// Separado del DTO a propósito. Comparar contra el periodo anterior es una decisión del handler
/// —qué ventana, con qué filtros, y si existe siquiera—, y el adaptador no decide nada: le pasan
/// un criterio y devuelve números. Ver <see cref="IOrdersReportSource"/>.
/// </summary>
public sealed record OrdersReportAggregate(
    int OrderCount,
    IReadOnlyList<ReportMoneyDto> Subtotals,
    IReadOnlyList<ReportMoneyDto> TaxAmounts,
    IReadOnlyList<ReportMoneyDto> FreightSubtotals,
    IReadOnlyList<ReportMoneyDto> FreightTaxAmounts,
    IReadOnlyList<ReportMoneyDto> Totals,
    IReadOnlyList<ReportMonthlyPointDto> Monthly,
    IReadOnlyList<ReportRankEntryDto> ByAdvisor,
    IReadOnlyList<ReportRankEntryDto> ByClient,
    IReadOnlyList<ReportSourceSliceDto> BySource,
    ReportWithoutClientDto WithoutClient);

/// <summary>Los topes del resumen, que los fija el handler y nunca el llamador.</summary>
public static class ReportSummaryRules
{
    /// <summary>
    /// Cuántas entidades nombradas trae cada ranking antes de plegar el resto en "Otros".
    ///
    /// Es un tope, no una preferencia de diseño: sin él, un tenant con dos mil clientes devuelve
    /// dos mil filas en lo que se supone que es un resumen. Cinco es lo que entra legible en la
    /// tarjeta y deja la fila de "Otros" a la vista, que es la que dice cuánto no se está viendo.
    /// </summary>
    public const int RankSize = 5;

    /// <summary>
    /// Qué tan cerca tiene que estar un vencimiento para entrar en la cola de trabajo del panel
    /// de cotizaciones.
    ///
    /// Siete días y no treinta porque la lista existe para decidir a quién llamar **esta semana**;
    /// con treinta se vuelve un listado y deja de ser una cola. El horizonte largo se mira en los
    /// tramos de <see cref="QuotationValidityDto"/>, que sí llegan hasta más de 30 días.
    /// </summary>
    public const int ExpiringWithinDays = 7;

    /// <summary>Cuántos vencimientos trae la cola. Mismo criterio de tope que
    /// <see cref="RankSize"/>: un resumen no devuelve listados.</summary>
    public const int ExpiringSize = 5;
}

/// <summary>
/// La ventana contra la que se compara un resumen: la de **la misma longitud, inmediatamente
/// anterior**, con las dos puntas inclusivas igual que el filtro.
///
/// Vive suelto y no dentro del handler porque es la regla que le da sentido al "vs. periodo
/// anterior" de cada KPI, y hay más de una razonable: el mes calendario anterior daría otro
/// número. Elegida ésta porque es la única que compara periodos comparables — febrero contra los
/// 28 días previos, no contra los 31 de enero.
/// </summary>
public static class ReportComparisonWindow
{
    /// <summary>
    /// Devuelve la ventana anterior, o <c>null</c> cuando no hay ninguna que tenga sentido: sin
    /// las dos puntas no hay longitud, y un rango dado vuelto no tiene ninguna — el validador ya
    /// lo rechaza antes, y acá no se inventa una ventana negativa por las dudas.
    /// </summary>
    public static (DateOnly From, DateOnly To)? Preceding(DateOnly? from, DateOnly? to)
    {
        if (from is not { } start || to is not { } end || end < start)
        {
            return null;
        }

        var length = end.DayNumber - start.DayNumber + 1;
        var precedingTo = start.AddDays(-1);

        return (precedingTo.AddDays(-(length - 1)), precedingTo);
    }
}
