using Modules.Reporting.Domain;

namespace Modules.Reporting.Application;

/// <summary>
/// De donde salen los pedidos del reporte.
///
/// **Puerto aca, adaptador en <c>Bootstrapper</c>** — mismo patron que
/// <c>IProductImageLookup</c> (CAT-05) y <c>ICustomerGeographyLookup</c>.
/// <c>Modules.Reporting.Application</c> no puede referenciar a <c>Modules.Quotations.*</c>,
/// <c>Modules.Customers.*</c>, <c>Modules.Catalog.*</c> ni <c>Modules.Identity.*</c>:
/// <c>ReportingLayerTests.ApplicationOnlyReferencesAnotherBusinessModule</c> lo prohibe.
/// Reporting es lectura pura sobre datos de otros modulos, asi que **todos** sus origenes cruzan
/// una frontera y el composition root es el unico lugar donde ese acoplamiento es legitimo.
///
/// El adaptador devuelve el DTO ya armado —incluidos el email del asesor y el nombre del
/// cliente, resueltos en lote para la pagina entera— porque los datos con los que se arma viven
/// del otro lado de la frontera.
/// </summary>
public interface IOrdersReportSource
{
    /// <summary>
    /// La pagina de pedidos, ventas POS y cobros facturados de proyectos (tres fuentes, tarjeta 666), sin pedidos cancelados ni ventas anuladas, ni en las filas
    /// ni en el total (spec 2026-12-08): la tabla tiene que contar lo mismo que las cards del resumen.
    /// </summary>
    Task<(IReadOnlyList<OrdersReportItemDto> Items, int Total)> ListAsync(
        OrdersReportCriteria criteria,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Los agregados del mismo conjunto que <see cref="ListAsync"/> devolveria paginado, resueltos
    /// **en la base**: sumar en memoria exigiria traerse el periodo entero, que es justamente lo
    /// que el resumen existe para evitar.
    ///
    /// <paramref name="rankSize"/> es cuantas entidades nombradas trae cada ranking; todo lo que
    /// queda afuera va plegado en una fila con <c>Id</c> nulo. El tope lo elige el handler.
    ///
    /// Resume la ventana que le pasan y nada mas: si hay un periodo anterior contra el cual
    /// comparar, y cual es, lo decide el handler.
    /// </summary>
    Task<OrdersReportAggregate> SummarizeAsync(
        OrdersReportCriteria criteria,
        int rankSize,
        CancellationToken cancellationToken);
}

/// <summary>Ver <see cref="IOrdersReportSource"/>.</summary>
public interface IQuotationsReportSource
{
    Task<(IReadOnlyList<QuotationsReportItemDto> Items, int Total)> ListAsync(
        QuotationsReportCriteria criteria,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Los agregados del mismo conjunto que <see cref="ListAsync"/> devolveria paginado, resueltos
    /// en la base. Ver <see cref="IOrdersReportSource.SummarizeAsync"/>.
    ///
    /// <paramref name="options"/> trae los topes y **la fecha de hoy**: los tramos de vigencia y
    /// la cola de vencimientos dependen del dia, y el origen no consulta ningun reloj — se lo
    /// pasan, que es lo que permite probarlos con una fecha fija.
    ///
    /// Un <c>RankSize</c> o un <c>ExpiringSize</c> en cero significan "no me traigas eso": la
    /// ventana anterior solo necesita el conteo y el monto.
    /// </summary>
    Task<QuotationsReportAggregate> SummarizeAsync(
        QuotationsReportCriteria criteria,
        QuotationsSummaryOptions options,
        CancellationToken cancellationToken);
}

/// <summary>
/// Ver <see cref="IOrdersReportSource"/>.
///
/// **Este devuelve filas crudas y no el DTO**, a diferencia de los otros tres:
/// <c>Difference</c> es un valor derivado con una regla propia —un lado nulo cuenta como cero,
/// ver <see cref="PriceChangeDifference"/>—, y una regla no se calcula en el composition root,
/// donde ninguna prueba unitaria la alcanza.
/// </summary>
public interface IPriceChangeReportSource
{
    Task<(IReadOnlyList<PriceChangeReportRow> Rows, int Total)> ListAsync(
        PriceChangeReportCriteria criteria,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Los agregados del mismo conjunto que <see cref="ListAsync"/> devolveria paginado, resueltos
    /// en la base. Ver <see cref="IOrdersReportSource.SummarizeAsync"/>.
    ///
    /// **Este si devuelve el resumen ya armado**, a diferencia de <see cref="ListAsync"/>: un
    /// agregado no tiene ninguna regla que calcular fila por fila. La direccion del cambio —que es
    /// lo unico derivado— se resuelve en la consulta con la misma regla que
    /// <c>PriceChangeDifference</c>, porque contarla en memoria exigiria traerse el periodo
    /// entero, que es justamente lo que el resumen existe para evitar.
    ///
    /// Un <paramref name="rankSize"/> en cero significa "no me traigas el ranking": la ventana
    /// anterior solo necesita el conteo.
    /// </summary>
    Task<PriceChangeReportAggregate> SummarizeAsync(
        PriceChangeReportCriteria criteria,
        int rankSize,
        CancellationToken cancellationToken);
}

/// <summary>Una fila del historico tal como esta guardada, sin la diferencia calculada.
/// <c>ProductCode</c> es el codigo de la variante y <c>VariantName</c> su nombre visible: ver
/// <see cref="PriceChangeReportItemDto"/>.</summary>
public sealed record PriceChangeReportRow(
    Guid ChangeId,
    Guid ProductId,
    Guid VariantId,
    string ProductCode,
    string ProductName,
    string VariantName,
    PriceChangeField Field,
    string? Currency,
    int? ScaleFromUnit,
    int? ScaleToUnit,
    decimal? PreviousValue,
    decimal? NewValue,
    Guid ChangedById,
    string? ChangedByName,
    DateTimeOffset ChangedAt);

/// <summary>Ver <see cref="IOrdersReportSource"/>.</summary>
public interface ICustomerReportSource
{
    Task<(IReadOnlyList<CustomerReportItemDto> Items, int Total)> ListAsync(
        CustomerReportCriteria criteria,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Los agregados del mismo conjunto que <see cref="ListAsync"/> devolveria paginado, resueltos
    /// **en la base**. Ver <see cref="IOrdersReportSource.SummarizeAsync"/>.
    ///
    /// <paramref name="rankSize"/> es cuantas entidades nombradas trae cada reparto —clasificacion
    /// y departamento— antes de plegar el resto en una fila con <c>Id</c> nulo. Un cero significa
    /// "no me traigas los repartos": la ventana anterior solo necesita el conteo.
    ///
    /// **El reparto por departamento no se agrupa entero en la base, y no se puede.**
    /// <c>Customer</c> guarda la ciudad de su domicilio y nada mas — el departamento vive
    /// del otro lado de la frontera de <c>Geography</c>. Se agrupa por ciudad en la base, que es
    /// una fila por ciudad y no una por cliente, y el plegado a departamento lo hace el adaptador
    /// sobre ese resultado ya chico.
    /// </summary>
    Task<CustomerReportAggregate> SummarizeAsync(
        CustomerReportCriteria criteria,
        int rankSize,
        CancellationToken cancellationToken);
}

/// <summary>
/// De dónde salen las líneas vendidas del reporte de margen: pedidos pagados y ventas POS
/// completadas. Ver <see cref="IOrdersReportSource"/> para por qué el adaptador vive en
/// <c>Bootstrapper</c>.
///
/// Las dos operaciones agregan **en la base** sobre el mismo conjunto de líneas, así que el resumen y
/// el listado no pueden hablar de ventas distintas.
/// </summary>
public interface IMarginReportSource
{
    Task<(IReadOnlyList<MarginReportProductDto> Items, int Total)> ListAsync(
        MarginReportCriteria criteria,
        int page,
        int pageSize,
        CancellationToken ct);

    Task<IReadOnlyList<MarginReportCurrencyDto>> SummarizeAsync(
        MarginReportCriteria criteria,
        CancellationToken ct);
}
