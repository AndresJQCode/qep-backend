using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application;

public interface IPosSaleRepository
{
    /// <summary>Con líneas y pagos, rastreada (la anulación la modifica).</summary>
    Task<PosSale?> FindAsync(Guid tenantId, PosSaleId id, CancellationToken cancellationToken);

    /// <summary>De qué cuenta de mesa salió la venta, o nulo (mostrador o venta que no existe). No rastrea la venta.</summary>
    Task<TableCheckId?> FindTableCheckIdAsync(Guid tenantId, PosSaleId id, CancellationToken cancellationToken);

    void Add(PosSale sale);

    /// <summary>Por creación descendente; sin líneas, con pagos.</summary>
    Task<(IReadOnlyList<PosSaleListRow> Items, int Total)> ListAsync(
        PosSaleFilter filter, CancellationToken cancellationToken);
}
