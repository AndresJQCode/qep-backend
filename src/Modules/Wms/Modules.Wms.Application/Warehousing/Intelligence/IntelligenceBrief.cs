using System.Text.Json;
using System.Text.RegularExpressions;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (reubicación asistida por IA) §6.2 y §6.3. Es lo único de la bodega que sale hacia el proveedor: agregados, enums y
// códigos de pasillo y ubicación. Ningún Guid, nombre, número de documento ni texto libre guardado. Un campo nuevo aquí se decide
// contra el criterio 3 de la tarjeta y lleva su prueba.

/// <summary>Los códigos del catálogo de hechos: la pantalla pone el texto, así que no se renombran.</summary>
internal static class IntelligenceFacts
{
    public const string WindowDays = "WindowDays";
    public const string MetersPerLine = "MetersPerLine";
    public const string HoursPerDay = "HoursPerDay";
    public const string ClassAInGoldenZonePct = "ClassAInGoldenZonePct";
    public const string ClassVariants = "ClassVariants";
    public const string ClassPickLinesPct = "ClassPickLinesPct";
    public const string ClassAMisplaced = "ClassAMisplaced";
    public const string ComfortOccupiedPct = "ComfortOccupiedPct";
    public const string ComfortPickLinesPct = "ComfortPickLinesPct";
    public const string AislePickLinesPct = "AislePickLinesPct";
    public const string AisleMetersPerLine = "AisleMetersPerLine";
    public const string AisleOccupiedPct = "AisleOccupiedPct";
    public const string Anomaly = "Anomaly";
}

internal sealed record IntelligenceBriefFact(string Id, string Fact, string? Subject, decimal Value, string Unit);

/// <summary>Un código de la bodega es dato del tenant: sólo viaja si es «plano»; si no, un alias por su posición, para que no pueda
/// cargar instrucciones ni un id (DV-10).</summary>
internal static partial class IntelligenceBriefText
{
    public static string Code(string code, string aliasPrefix, int position) =>
        Plain().IsMatch(code) && !GuidLike().IsMatch(code) ? code : $"{aliasPrefix}-{position}";

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9 ._/-]{0,39}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Plain();

    [GeneratedRegex(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.None,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex GuidLike();
}

/// <param name="InputJson">El objeto que viaja entre las marcas de datos.</param>
/// <param name="Facts">Los mismos hechos del JSON: la evidencia de una respuesta sale de aquí, no del modelo.</param>
internal sealed record IntelligenceBrief(
    string InputJson, IReadOnlyList<IntelligenceBriefFact> Facts, IReadOnlyList<IntelligenceSourceDto> Sources)
{
    private const int MaxProposalMoves = 50;

    private static readonly string[] Classes = [RelocationAbc.A, RelocationAbc.B, RelocationAbc.C];

    // El codificador por defecto escapa < y >: el puerto no escapa InputJson, así que un dato no puede cerrar la marca </datos>.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IntelligenceBrief ForWarehouse(RelocationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var facts = FactsOf(snapshot);
        var json = JsonSerializer.Serialize(
            new
            {
                Warehouse = new
                {
                    snapshot.WindowDays,
                    snapshot.TravelOrigin,
                    snapshot.LayoutVersion,
                    snapshot.ProfileVersion,
                },
                Facts = facts,
                Catalog = Catalog(),
            },
            JsonOptions);

        List<IntelligenceSourceDto> sources = [new("Layout", snapshot.LayoutVersion, null, null, null)];
        if (snapshot.ProfileVersion is { } profileVersion)
        {
            sources.Add(new("OperatingProfile", profileVersion, null, null, null));
        }

        sources.Add(new("PickHistory", null, null, snapshot.WindowFrom, snapshot.WindowTo));
        sources.Add(new("Stock", null, null, null, null));

        return new IntelligenceBrief(json, facts, sources);
    }

    /// <param name="layoutVersion">La versión del plano con que se calculó: la respuesta de la propuesta no la trae.</param>
    public static IntelligenceBrief ForProposal(RelocationProposalDto proposal, long layoutVersion)
    {
        ArgumentNullException.ThrowIfNull(proposal);

        var moves = proposal.Moves.Take(MaxProposalMoves).ToList();
        var positions = moves
            .SelectMany(move => new[] { move.FromLocationId, move.ToLocationId })
            .Distinct()
            .Select((id, index) => (id, Position: index + 1))
            .ToDictionary(entry => entry.id, entry => entry.Position);
        string Location(Guid id, string code) => IntelligenceBriefText.Code(code, "ubicacion", positions[id]);

        var json = JsonSerializer.Serialize(
            new
            {
                Warehouse = new
                {
                    proposal.WindowDays,
                    proposal.TravelOrigin,
                    LayoutVersion = layoutVersion,
                    ProfileVersion = proposal.BasedOnProfileVersion,
                },
                Facts = Array.Empty<IntelligenceBriefFact>(),
                Catalog = Catalog(),
                Proposal = new
                {
                    proposal.Status,
                    proposal.Origin,
                    proposal.Params,
                    proposal.Rules,
                    proposal.ValidCount,
                    proposal.Before,
                    proposal.After,
                    // El orden de la respuesta es el del motor: la posición es el ordinal. Sin nombres de producto ni de variante.
                    Moves = moves.Select((move, index) => new
                    {
                        Ordinal = index + 1,
                        From = Location(move.FromLocationId, move.FromLocationCode),
                        To = Location(move.ToLocationId, move.ToLocationCode),
                        move.AbcClass,
                        move.Units,
                        move.SavedMetersPerDay,
                        move.Valid,
                        move.Rejection,
                    }),
                },
            },
            JsonOptions);

        return new IntelligenceBrief(
            json,
            [],
            [
                new("RelocationProposal", null, proposal.Id, null, null),
                new("Layout", layoutVersion, null, null, null),
                new("OperatingProfile", proposal.BasedOnProfileVersion, null, null, null),
            ]);
    }

    private static object Catalog() => new
    {
        Objectives = Enum.GetNames<RelocationObjective>(),
        Scopes = Enum.GetNames<RelocationScope>(),
        Rules = new[] { "comfortLevelsOnly", "sameAisleOnly" },
        MaxMoves = new { Min = 1, Max = RelocationProposal.MaxMovesLimit },
    };

    // El orden es el del catálogo (§6.3) y los ids f1…fN salen de él; un valor que no se puede medir no viaja.
    private static List<IntelligenceBriefFact> FactsOf(RelocationSnapshot snapshot)
    {
        var summary = RelocationMetricsCalculator.Summarize(snapshot);
        var facts = new List<IntelligenceBriefFact>();
        void Add(string fact, string? subject, decimal? value, string unit)
        {
            if (value is { } measured)
            {
                facts.Add(new IntelligenceBriefFact($"f{facts.Count + 1}", fact, subject, measured, unit));
            }
        }

        Add(IntelligenceFacts.WindowDays, null, summary.WindowDays, "days");
        Add(IntelligenceFacts.MetersPerLine, null, summary.MetersPerLine, "m");
        Add(IntelligenceFacts.HoursPerDay, null, summary.HoursPerDay, "h");
        Add(IntelligenceFacts.ClassAInGoldenZonePct, null, summary.ClassA.InGoldenZonePct, "%");

        foreach (var abc in Classes)
        {
            Add(IntelligenceFacts.ClassVariants, abc, snapshot.ClassByVariant.Values.Count(value => value == abc), "count");
        }

        var totalLines = snapshot.Picks.Sum(pick => pick.Lines);
        if (totalLines > 0)
        {
            var linesByClass = snapshot.Picks.ToLookup(
                pick => snapshot.ClassByVariant.GetValueOrDefault(pick.VariantId, RelocationAbc.C), pick => pick.Lines);
            foreach (var abc in Classes)
            {
                Add(
                    IntelligenceFacts.ClassPickLinesPct, abc,
                    Math.Round(linesByClass[abc].Sum() * 100m / totalLines, 1, MidpointRounding.AwayFromZero), "%");
            }
        }

        Add(IntelligenceFacts.ClassAMisplaced, null, summary.ClassA.Misplaced, "count");
        Add(IntelligenceFacts.ComfortOccupiedPct, null, summary.ComfortLevels.OccupiedPct, "%");
        Add(IntelligenceFacts.ComfortPickLinesPct, null, summary.ComfortLevels.PickLinesPct, "%");

        // El resumen ya ordena los pasillos por código, con el grupo sin pasillo al final.
        var aisles = summary.Aisles
            .Select((aisle, index) => (
                Aisle: aisle,
                Subject: aisle.Code is null ? null : IntelligenceBriefText.Code(aisle.Code, "pasillo", index + 1)))
            .ToList();
        foreach (var (aisle, subject) in aisles)
        {
            Add(IntelligenceFacts.AislePickLinesPct, subject, aisle.SharePct, "%");
        }

        foreach (var (aisle, subject) in aisles)
        {
            Add(IntelligenceFacts.AisleMetersPerLine, subject, aisle.MetersPerLine, "m");
        }

        var bins = snapshot.Bins.ToLookup(bin => bin.AisleId);
        foreach (var (aisle, subject) in aisles)
        {
            var total = bins[aisle.AisleLocationId].Count();
            var occupied = bins[aisle.AisleLocationId].Count(bin => bin.HasStock);
            Add(
                IntelligenceFacts.AisleOccupiedPct, subject,
                total == 0 ? null : Math.Round(occupied * 100m / total, 1, MidpointRounding.AwayFromZero), "%");
        }

        // De las anomalías viaja el conteo, nunca la muestra de ubicaciones (son ids).
        foreach (var anomaly in summary.Anomalies)
        {
            Add(IntelligenceFacts.Anomaly, anomaly.Code, anomaly.Count, "count");
        }

        return facts;
    }
}
