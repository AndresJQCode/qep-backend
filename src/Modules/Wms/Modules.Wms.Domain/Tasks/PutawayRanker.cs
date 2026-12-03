using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Tasks;

/// <summary>Por qué se sugirió una ubicación. Viaja por nombre al DTO: la pantalla no deriva nada.</summary>
public enum PutawayReason
{
    /// <summary>Ya hay de la misma variante (y el mismo lote) en la ubicación: consolida.</summary>
    HoldsSameProduct,

    /// <summary>La ubicación lista la clase de almacenamiento de la variante.</summary>
    MatchesStorageClass,

    /// <summary>Ninguna de las dos: una ubicación que admite cualquier clase.</summary>
    Default,
}

/// <summary>Una ubicación que podría recibir lo recibido, con lo que el ranker necesita saber de ella. La lee el adaptador de
/// Infrastructure; el ranker es quien decide (spec T4 §5.3). <c>UnitsInLocation</c> sólo se calcula si <c>MaxUnits</c> no es nulo.</summary>
public sealed record PutawayCandidate(
    LocationId Id,
    string Code,
    string Path,
    LocationRole Role,
    LocationStatus Status,
    bool IsVirtual,
    bool AllowsStorage,
    IReadOnlyList<string> StorageClasses,
    int? MaxUnits,
    int PutawayPriority,
    bool HoldsSameProduct,
    decimal UnitsInLocation);

public sealed record PutawaySuggestion(PutawayCandidate Candidate, PutawayReason Reason);

/// <summary>
/// La sugerencia de destino del almacenamiento dirigido (spec T4 §5.3), pura y determinista. Capacidad y clase de almacenamiento son
/// entradas, no frenos: sólo la clase <b>excluye</b> (una ubicación que lista otras clases no admite la de la variante) y la capacidad
/// sólo manda las que no caben al final. Sin candidatas la lista sale vacía: el operario fuerza un bin con motivo (D-5).
/// </summary>
public static class PutawayRanker
{
    public const int MaxSuggestions = 3;

    public static IReadOnlyList<PutawaySuggestion> Rank(
        IEnumerable<PutawayCandidate> candidates,
        string? storageClass,
        decimal quantity,
        LocationId origin,
        IReadOnlySet<LocationId>? excluded = null,
        int take = MaxSuggestions)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var wanted = string.IsNullOrWhiteSpace(storageClass) ? null : storageClass.Trim();

        return
        [
            .. candidates
                .Where(candidate => IsCandidate(candidate, origin, excluded) && AdmitsClass(candidate, wanted))
                .OrderBy(candidate => candidate.HoldsSameProduct ? 0 : 1)
                .ThenBy(candidate => ClassRank(candidate, wanted))
                .ThenBy(candidate => Fits(candidate, quantity) ? 0 : 1)
                .ThenByDescending(candidate => candidate.PutawayPriority)
                .ThenBy(candidate => candidate.Path, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Id.Value)
                .Take(take)
                .Select(candidate => new PutawaySuggestion(candidate, ReasonOf(candidate, wanted))),
        ];
    }

    /// <summary>Por qué esa ubicación sería una buena sugerencia para una variante con esa clase de almacenamiento.</summary>
    public static PutawayReason ReasonOf(PutawayCandidate candidate, string? storageClass)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.HoldsSameProduct)
        {
            return PutawayReason.HoldsSameProduct;
        }

        var wanted = string.IsNullOrWhiteSpace(storageClass) ? null : storageClass.Trim();
        return wanted is not null && Lists(candidate, wanted) ? PutawayReason.MatchesStorageClass : PutawayReason.Default;
    }

    // Física, activa (una bloqueada o en conteo no se sugiere), que admite almacenamiento, de almacenamiento o de picking, y ni el origen
    // ni una que el operario ya reportó llena.
    private static bool IsCandidate(PutawayCandidate candidate, LocationId origin, IReadOnlySet<LocationId>? excluded) =>
        !candidate.IsVirtual
        && candidate.Status == LocationStatus.Active
        && candidate.AllowsStorage
        && candidate.Role is LocationRole.Storage or LocationRole.Picking
        && candidate.Id != origin
        && excluded?.Contains(candidate.Id) != true;

    // Con clase, una ubicación que lista otras no la admite; sin clase nadie se excluye.
    private static bool AdmitsClass(PutawayCandidate candidate, string? wanted) =>
        wanted is null || candidate.StorageClasses.Count == 0 || Lists(candidate, wanted);

    private static int ClassRank(PutawayCandidate candidate, string? wanted)
    {
        if (wanted is null)
        {
            return candidate.StorageClasses.Count == 0 ? 0 : 1;
        }

        return Lists(candidate, wanted) ? 0 : 1;
    }

    private static bool Lists(PutawayCandidate candidate, string wanted) =>
        candidate.StorageClasses.Any(value => string.Equals(value.Trim(), wanted, StringComparison.OrdinalIgnoreCase));

    private static bool Fits(PutawayCandidate candidate, decimal quantity) =>
        candidate.MaxUnits is not { } max || candidate.UnitsInLocation + quantity <= max;
}
