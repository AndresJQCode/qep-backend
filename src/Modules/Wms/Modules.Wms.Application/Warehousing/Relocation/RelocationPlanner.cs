using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

internal sealed record RelocationPlanParameters(
    RelocationObjective Objective, RelocationScope Scope, int MaxMoves, RelocationRules Rules);

/// <summary>
/// El motor de reglas (spec 2026-12-07 §6.7), sin base. Determinista: no usa reloj ni azar y todo orden tiene desempate total, así
/// que la misma foto y los mismos parámetros dan los mismos movimientos aunque la base entregue las filas en otro orden. No hay
/// cadenas ni intercambios (DV-11): cada tarea que salga de aquí es independiente.
/// </summary>
internal static class RelocationPlanner
{
    public static IReadOnlyList<RelocationMove> Plan(RelocationSnapshot snapshot, RelocationPlanParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(parameters);

        var rotation = new RelocationRotation(snapshot);
        var bins = snapshot.Bins.ToDictionary(bin => bin.Id);
        var ordered = Order(snapshot.Bins, parameters.Objective);
        var loads = new Dictionary<Guid, decimal>();
        foreach (var content in rotation.Contents)
        {
            if (bins.TryGetValue(content.LocationId, out var bin))
            {
                loads[AisleOf(bin)] = loads.GetValueOrDefault(AisleOf(bin)) + rotation.ShareOf(content);
            }
        }

        var moves = new List<RelocationMove>();
        var taken = new HashSet<Guid>(); // orígenes y destinos de movimientos válidos; sólo se pregunta si contiene
        var valid = 0;
        var invalid = 0;
        foreach (var content in Sources(snapshot, parameters, rotation, bins))
        {
            if (valid == parameters.MaxMoves)
            {
                break;
            }

            var from = bins[content.LocationId];
            var share = rotation.ShareOf(content);
            var sourceRejection = RelocationChecks.CheckSource(content, snapshot.OpenLines);
            var variant = snapshot.VariantTraits.GetValueOrDefault(content.VariantId);

            RelocationBin? best = null;
            RelocationBin? chosen = null;
            string? bestRejection = null;
            foreach (var target in Targets(ordered, from, share, parameters, loads, taken))
            {
                best ??= target;
                if (sourceRejection is not null)
                {
                    break;
                }

                var rejection = RelocationChecks.CheckTarget(target, content.Units, variant, snapshot.OpenLines);
                if (rejection is null)
                {
                    chosen = target;
                    break;
                }

                bestRejection ??= rejection;
            }

            if (best is null || (chosen is null && invalid == parameters.MaxMoves))
            {
                continue;
            }

            var to = chosen ?? best;
            moves.Add(RelocationMove.Create(
                moves.Count + 1,
                content.OwnerId,
                content.VariantId,
                from.Id,
                to.Id,
                snapshot.ClassByVariant.GetValueOrDefault(content.VariantId, RelocationAbc.C),
                rotation.LinesOf(content),
                content.Lines,
                chosen is null ? sourceRejection ?? bestRejection : null,
                RelocationMetricsCalculator.SavedMetersPerDay(share, from, to, snapshot.WindowDays)));

            if (chosen is null)
            {
                invalid++;
                continue;
            }

            valid++;
            taken.Add(from.Id);
            taken.Add(chosen.Id);
            loads[AisleOf(from)] -= share;
            loads[AisleOf(chosen)] = loads.GetValueOrDefault(AisleOf(chosen)) + share;
        }

        return moves;
    }

    // Las ubicaciones sin pasillo forman un grupo propio.
    private static Guid AisleOf(RelocationBin bin) => bin.AisleId ?? Guid.Empty;

    // Los que más pesan primero: clase, rotación, lo más lejano y, para no depender del orden de lectura, ruta, variante y dueño.
    private static IEnumerable<RelocationContent> Sources(
        RelocationSnapshot snapshot,
        RelocationPlanParameters parameters,
        RelocationRotation rotation,
        Dictionary<Guid, RelocationBin> bins) =>
        rotation.Contents
            .Where(content =>
                rotation.LinesOf(content) > 0
                && content.Lines.Count <= WarehouseTask.MaxLines
                && bins.TryGetValue(content.LocationId, out var bin)
                && (parameters.Objective != RelocationObjective.Ergonomics || !bin.Comfortable)
                && RelocationAbc.InScope(
                    snapshot.ClassByVariant.GetValueOrDefault(content.VariantId, RelocationAbc.C), parameters.Scope))
            .OrderBy(content => snapshot.ClassByVariant.GetValueOrDefault(content.VariantId, RelocationAbc.C), StringComparer.Ordinal)
            .ThenByDescending(rotation.LinesOf)
            .ThenByDescending(content => bins[content.LocationId].DistanceM)
            .ThenBy(content => bins[content.LocationId].Path, StringComparer.Ordinal)
            .ThenBy(content => content.VariantId)
            .ThenBy(content => content.OwnerId);

    /// <summary>El orden de preferencia de los destinos; con <c>Balance</c> la carga del pasillo va antes y cambia en cada paso.</summary>
    private static List<RelocationBin> Order(IReadOnlyList<RelocationBin> bins, RelocationObjective objective)
    {
        var sorted = objective switch
        {
            RelocationObjective.LessTravel => bins.OrderBy(bin => bin.DistanceM).ThenBy(bin => bin.Comfortable ? 0 : 1),
            RelocationObjective.Ergonomics => bins.OrderBy(bin => bin.DistanceM),
            _ => bins.OrderBy(bin => bin.Comfortable ? 0 : 1).ThenBy(bin => bin.DistanceM),
        };

        return [.. sorted.ThenBy(bin => bin.Path, StringComparer.Ordinal).ThenBy(bin => bin.Id)];
    }

    /// <summary>Los destinos posibles de un origen: mismo tipo de picking, las reglas prendidas, sin usar y que mejoren según el
    /// objetivo.</summary>
    private static IEnumerable<RelocationBin> Targets(
        List<RelocationBin> ordered,
        RelocationBin from,
        decimal share,
        RelocationPlanParameters parameters,
        Dictionary<Guid, decimal> loads,
        HashSet<Guid> taken)
    {
        var rules = parameters.Rules;
        if (rules.SameAisleOnly && from.AisleId is null)
        {
            return [];
        }

        var possible = ordered.Where(target =>
            target.Id != from.Id
            && target.AllowsPicking == from.AllowsPicking
            && (!rules.ComfortLevelsOnly || target.Comfortable)
            && (!rules.SameAisleOnly || target.AisleId == from.AisleId)
            && !taken.Contains(target.Id));

        return parameters.Objective switch
        {
            RelocationObjective.LessTravel => possible.Where(target => target.DistanceM < from.DistanceM),
            RelocationObjective.Ergonomics => possible.Where(target => target.Comfortable),
            _ => possible
                .Where(target => loads.GetValueOrDefault(AisleOf(target)) + share < loads.GetValueOrDefault(AisleOf(from)))
                .OrderBy(target => loads.GetValueOrDefault(AisleOf(target))),
        };
    }
}
