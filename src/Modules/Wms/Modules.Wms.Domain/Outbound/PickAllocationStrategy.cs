using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Outbound;

/// <summary>Dónde está un saldo candidato: una ubicación de picking o una de reserva (de donde sólo se reabastece, T5d).</summary>
public enum AllocationLocationKind
{
    Pickable,
    Reserve,
}

/// <summary>Un saldo que podría apartarse, ya leído de la base. La estrategia filtra y ordena; no consulta nada.</summary>
public sealed record AllocationCandidate(
    Guid LocationId,
    string LocationPath,
    AllocationLocationKind Kind,
    LocationStatus LocationStatus,
    Guid? LotId,
    DateOnly? ExpirationDate,
    DateOnly? ManufacturedAt,
    DateTimeOffset? LotCreatedAt,
    Guid OwnerId,
    StockStatus StockStatus,
    decimal Available);

/// <summary>Una porción del plan: cuánto apartar de qué ubicación y lote.</summary>
public sealed record AllocationSlice(Guid LocationId, Guid? LotId, decimal Quantity, AllocationLocationKind Kind);

public sealed record AllocationPlan(IReadOnlyList<AllocationSlice> Slices)
{
    public decimal PickableQuantity => Slices.Where(slice => slice.Kind == AllocationLocationKind.Pickable).Sum(slice => slice.Quantity);

    public decimal ReserveQuantity => Slices.Where(slice => slice.Kind == AllocationLocationKind.Reserve).Sum(slice => slice.Quantity);

    public decimal TotalQuantity => PickableQuantity + ReserveQuantity;

    /// <summary>Lo que ni picking ni reserva cubren.</summary>
    public decimal MissingFor(decimal requested) => Math.Max(0m, requested - TotalQuantity);
}

/// <summary>El orden de la asignación (spec T5 §5.4), determinístico y sin lógica en el handler.</summary>
public interface IPickAllocationStrategy
{
    /// <summary>Arma el plan de <paramref name="quantity"/> unidades de una variante del dueño <paramref name="ownerId"/>. <paramref name="today"/>
    /// es la fecha de la empresa (su huso, no UTC): un lote con <c>ExpirationDate &lt; today</c> nunca se aparta, vigile o no la variante el vencimiento.</summary>
    AllocationPlan Plan(decimal quantity, bool tracksExpiry, Guid ownerId, IReadOnlyList<AllocationCandidate> candidates, DateOnly today);
}

/// <summary>
/// FEFO para la variante que vence (vencimiento ascendente, nulos al final, luego fabricación y ruta); FIFO por fabricación para la que no
/// (luego creación del lote y ruta); sin lote cae a la ruta de la ubicación (la serpentina de T6). Sólo stock <c>Available</c> del dueño, en
/// ubicaciones <c>Active</c> y reales. Picking se agota antes de tocar la reserva. Nunca mezcla dueños.
/// </summary>
public sealed class PickAllocationStrategy : IPickAllocationStrategy
{
    public AllocationPlan Plan(decimal quantity, bool tracksExpiry, Guid ownerId, IReadOnlyList<AllocationCandidate> candidates, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantity, 0m);

        // Un lote que vence hoy aún se aparta; el de ayer no (owner, 2026-11-29). Sin vencimiento siempre sirve.
        var eligible = candidates
            .Where(candidate => candidate.OwnerId == ownerId
                && candidate.StockStatus == StockStatus.Available
                && candidate.LocationStatus == LocationStatus.Active
                && candidate.Available > 0m
                && (candidate.ExpirationDate is null || candidate.ExpirationDate >= today))
            .ToList();

        var slices = new List<AllocationSlice>();
        var remaining = quantity;
        foreach (var kind in new[] { AllocationLocationKind.Pickable, AllocationLocationKind.Reserve })
        {
            foreach (var candidate in Order(eligible.Where(candidate => candidate.Kind == kind), tracksExpiry))
            {
                if (remaining <= 0m)
                {
                    break;
                }

                var take = Math.Min(remaining, candidate.Available);
                slices.Add(new AllocationSlice(candidate.LocationId, candidate.LotId, take, kind));
                remaining -= take;
            }
        }

        return new AllocationPlan(slices);
    }

    private static IEnumerable<AllocationCandidate> Order(IEnumerable<AllocationCandidate> candidates, bool tracksExpiry)
    {
        // Los nulos van al final: DateOnly.MaxValue / DateTimeOffset.MaxValue como clave.
        return tracksExpiry
            ? candidates
                .OrderBy(candidate => candidate.ExpirationDate ?? DateOnly.MaxValue)
                .ThenBy(candidate => candidate.ManufacturedAt ?? DateOnly.MaxValue)
                .ThenBy(candidate => candidate.LocationPath, StringComparer.Ordinal)
            : candidates
                .OrderBy(candidate => candidate.ManufacturedAt ?? DateOnly.MaxValue)
                .ThenBy(candidate => candidate.LotCreatedAt ?? DateTimeOffset.MaxValue)
                .ThenBy(candidate => candidate.LocationPath, StringComparer.Ordinal);
    }
}
