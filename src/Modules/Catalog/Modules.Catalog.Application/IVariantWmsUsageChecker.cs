namespace Modules.Catalog.Application;

/// <summary>
/// ¿Alguna tabla de WMS guarda esta variante? (spec 2026-12-11). Es la misma pregunta que <see cref="IVariantUsageChecker"/> sin las
/// líneas de cotizaciones, pedidos y POS: el borrado de un producto sólo se frena por WMS, porque esas líneas se congelan con su
/// código y su nombre (spec 2026-11-08, D-5), mientras que el ledger de WMS es inmutable y no puede quedar apuntando a una variante
/// que no existe.
///
/// Un puerto por pregunta, de sólo lectura. Una sola implementación (<c>Bootstrapper.CatalogVariantUsageChecker</c>) sirve a los
/// dos y comparte con <see cref="IVariantUsageChecker"/> el mismo SQL de WMS, así que la lista de tablas de WMS no se duplica.
/// El adaptador corre sobre la conexión del <c>CatalogDbContext</c> de la petición: dentro de una transacción abierta con
/// <see cref="ICatalogUnitOfWork.BeginTransactionAsync"/>, la consulta es parte de esa transacción.
/// </summary>
public interface IVariantWmsUsageChecker
{
    /// <summary>
    /// Los ids de <paramref name="variantIds"/> con uso en WMS en el tenant. Los que no aparecen no están en uso en WMS. Con una
    /// colección vacía devuelve vacío sin consultar.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindUsedByWmsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken);
}
