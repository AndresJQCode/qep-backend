using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Spec 982: lo que a un mesero le queda listo sin entregar en una cuenta. Lo consulta el push antes de enviar.</summary>
public interface IReadyItemsReader
{
    /// <summary>El nombre de hoy de la mesa si a ese mesero le queda algún plato listo en esa cuenta abierta; <c>null</c> si no.</summary>
    Task<string?> FindTableNameAsync(Guid tenantId, TableCheckId checkId, MemberId waiter, CancellationToken cancellationToken);
}
