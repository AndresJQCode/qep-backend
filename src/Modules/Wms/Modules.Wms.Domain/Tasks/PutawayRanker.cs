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

    /// <summary>
    /// Spec T4b §5.3 (D-3): la sugerencia para una placa entera, también mixta. <paramref name="candidatesByKey"/> trae las candidatas de cada
    /// clave <c>(variante, lote)</c> del contenido (una lista por clave: lo que cambia entre ellas es <c>HoldsSameProduct</c>);
    /// <paramref name="classes"/> son las clases de almacenamiento de sus variantes y <paramref name="units"/> la suma del contenido. Orden:
    /// más claves de la placa ya consolidadas → lista todas las clases (sin clases, primero las de lista vacía) → cabe → prioridad descendente →
    /// ruta → id. Una ubicación que lista clases y no las lista todas se excluye; la capacidad sólo manda al final. Para una placa de una sola
    /// clave da lo mismo que <see cref="Rank"/>.
    /// </summary>
    public static IReadOnlyList<PutawaySuggestion> RankForHandlingUnit(
        IReadOnlyList<IReadOnlyList<PutawayCandidate>> candidatesByKey,
        IReadOnlyCollection<string> classes,
        decimal units,
        LocationId origin,
        IReadOnlySet<LocationId>? excluded = null,
        int take = MaxSuggestions)
    {
        ArgumentNullException.ThrowIfNull(candidatesByKey);
        ArgumentNullException.ThrowIfNull(classes);
        var wanted = WantedClasses(classes);

        return
        [
            .. Merge(candidatesByKey)
                .Where(entry => IsCandidate(entry.Candidate, origin, excluded) && AdmitsEveryClass(entry.Candidate, wanted))
                .OrderByDescending(entry => entry.SharedKeys)
                .ThenBy(entry => EveryClassRank(entry.Candidate, wanted))
                .ThenBy(entry => Fits(entry.Candidate, units) ? 0 : 1)
                .ThenByDescending(entry => entry.Candidate.PutawayPriority)
                .ThenBy(entry => entry.Candidate.Path, StringComparer.Ordinal)
                .ThenBy(entry => entry.Candidate.Id.Value)
                .Take(take)
                .Select(entry => new PutawaySuggestion(entry.Candidate, ReasonForHandlingUnit(entry.SharedKeys, entry.Candidate, wanted))),
        ];
    }

    /// <summary>Spec T4b §5.3: por qué esa ubicación sería una buena sugerencia para una placa. <see cref="PutawayReason.HoldsSameProduct"/> si
    /// consolida al menos una clave, <see cref="PutawayReason.MatchesStorageClass"/> si lista todas las clases de la placa, y
    /// <see cref="PutawayReason.Default"/> en otro caso.</summary>
    public static PutawayReason ReasonForHandlingUnit(int sharedKeys, PutawayCandidate candidate, IReadOnlyCollection<string> classes)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(classes);
        if (sharedKeys > 0)
        {
            return PutawayReason.HoldsSameProduct;
        }

        var wanted = WantedClasses(classes);
        return wanted.Count > 0 && wanted.All(value => Lists(candidate, value)) ? PutawayReason.MatchesStorageClass : PutawayReason.Default;
    }

    /// <summary>Junta las listas por clave en una entrada por ubicación, con cuántas claves de la placa ya tiene <c>Available</c>.</summary>
    public static IReadOnlyList<(PutawayCandidate Candidate, int SharedKeys)> Merge(IReadOnlyList<IReadOnlyList<PutawayCandidate>> candidatesByKey)
    {
        ArgumentNullException.ThrowIfNull(candidatesByKey);
        return
        [
            .. candidatesByKey
                .SelectMany(list => list)
                .GroupBy(candidate => candidate.Id)
                .Select(group => (group.First(), group.Count(candidate => candidate.HoldsSameProduct))),
        ];
    }

    private static List<string> WantedClasses(IReadOnlyCollection<string> classes) =>
        [.. classes.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    // Con clases, una ubicación que lista clases tiene que listarlas todas; sin clases nadie se excluye.
    private static bool AdmitsEveryClass(PutawayCandidate candidate, List<string> wanted) =>
        wanted.Count == 0 || candidate.StorageClasses.Count == 0 || wanted.All(value => Lists(candidate, value));

    private static int EveryClassRank(PutawayCandidate candidate, List<string> wanted)
    {
        if (wanted.Count == 0)
        {
            return candidate.StorageClasses.Count == 0 ? 0 : 1;
        }

        return wanted.All(value => Lists(candidate, value)) ? 0 : 1;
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
