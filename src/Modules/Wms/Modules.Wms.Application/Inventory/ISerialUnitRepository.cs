using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Una serie y dónde está, para resolver lo que escanea la app (spec serie §5.5). La autoridad sigue siendo el ledger, que bloquea
/// las filas y vuelve a verificar el origen: lo que se lee acá es para responder temprano y con el texto.</summary>
public interface ISerialUnitRepository
{
    /// <summary>Las series de esa variante con esos textos (recortados), sin bloquear, incluidas las agregadas con <see cref="Add"/> que
    /// todavía no se guardaron. Las que no existen no aparecen.</summary>
    Task<IReadOnlyList<SerialUnit>> FindAsync(Guid tenantId, Guid variantId, IReadOnlyCollection<string> serials, CancellationToken ct);

    /// <summary>De esas ubicaciones del tenant (de cualquier bodega), las de re-entrada: <c>SUPPLIER</c>, <c>CUSTOMER</c> y
    /// <c>ADJUSTMENT</c>. Una serie ahí fue devuelta, despachada o dada de baja y puede volver a entrar (§5.3, D-8).</summary>
    Task<IReadOnlySet<Guid>> ReentryLocationsAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct);

    void Add(SerialUnit unit);
}
