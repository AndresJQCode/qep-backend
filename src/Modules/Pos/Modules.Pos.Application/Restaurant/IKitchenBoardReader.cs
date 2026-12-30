using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

public interface IKitchenBoardReader
{
    /// <summary>
    /// Las comandas de la cocina (spec 909), de la más antigua a la más nueva y con sus platos: las que tienen algún plato de
    /// cocina por preparar, o uno cancelado desde <paramref name="cancelledSince"/> que no se había entregado.
    /// </summary>
    Task<IReadOnlyList<KitchenBoardRound>> ListAsync(
        Guid tenantId, DateTimeOffset cancelledSince, CancellationToken cancellationToken);
}

/// <param name="TableName">El de hoy si la cuenta sigue abierta; la foto si ya se cerró.</param>
public sealed record KitchenBoardRound(KitchenRound Round, string TableName);
