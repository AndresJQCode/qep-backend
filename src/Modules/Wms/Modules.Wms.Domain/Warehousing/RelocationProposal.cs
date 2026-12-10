namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-07 (reubicación de placas) §3.4. Los enums viajan por la API y se guardan por nombre: no se renombran y un valor
// nuevo va al final (y al CHECK de la tabla).

public enum RelocationProposalStatus
{
    Draft,
    Approved,
    Discarded,
    Stale,
}

public enum RelocationOrigin
{
    Rules,
    AiAssisted,
}

/// <summary>De qué recomendación de la IA nació una propuesta (spec 2026-12-07, reubicación asistida por IA, §7.3): la fila del
/// registro y los párrafos que la persona vio. Los parámetros no van aquí: mandan los que la persona confirmó (DV-9).</summary>
public sealed record RelocationAiOrigin(Guid RequestId, IReadOnlyList<string> Paragraphs);

public enum RelocationObjective
{
    LessTravel,
    Ergonomics,
    Balance,
}

public enum RelocationScope
{
    ClassA,
    ClassAB,
    All,
}

/// <summary>Las reglas que el supervisor prende. Se guardan como <c>jsonb</c>: una regla nueva es un <c>bool</c> más con
/// <c>false</c> por defecto y no pide migración.</summary>
public sealed record RelocationRules(bool ComfortLevelsOnly, bool SameAisleOnly);

/// <summary>Los indicadores de antes y después; <c>null</c> es «no se puede medir» (sin picking o sin contenidos de clase A).</summary>
public sealed record RelocationMetrics(decimal? MetersPerLine, decimal? HoursPerDay, decimal? ClassAInGoldenZonePct);

/// <summary>Un lote del contenido que se mueve: de aquí salen las líneas de la tarea <c>Move</c> y lo que se revalida al aprobar.</summary>
public sealed record RelocationMoveLine(Guid? LotId, decimal Quantity);

/// <summary>
/// Un movimiento de la propuesta. La unidad es el contenido de una variante de un dueño en una ubicación (DV-1): el WMS desarma la
/// placa al almacenarla, así que <see cref="HandlingUnitId"/> hoy es siempre <c>null</c>. Sólo cambia <see cref="TaskId"/>, que
/// pone <see cref="RelocationProposal.Approve"/>.
/// </summary>
public sealed class RelocationMove
{
    private RelocationMove()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>El orden del motor, desde 1.</summary>
    public int Ordinal { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid VariantId { get; private set; }

    public Guid? HandlingUnitId { get; private set; }

    public Guid FromLocationId { get; private set; }

    public Guid ToLocationId { get; private set; }

    /// <summary><c>A</c>, <c>B</c> o <c>C</c>.</summary>
    public string AbcClass { get; private set; } = string.Empty;

    /// <summary>Líneas de picking de esa variante desde la ubicación de origen en la ventana.</summary>
    public int PickLines { get; private set; }

    public decimal Units { get; private set; }

    /// <summary>El contenido al calcular, por lote (sin lote primero).</summary>
    public IReadOnlyList<RelocationMoveLine> Lines { get; private set; } = [];

    public bool Valid { get; private set; }

    public string? Rejection { get; private set; }

    public decimal SavedMetersPerDay { get; private set; }

    public Guid? TaskId { get; private set; }

    public static RelocationMove Create(
        int ordinal,
        Guid ownerId,
        Guid variantId,
        Guid fromLocationId,
        Guid toLocationId,
        string abcClass,
        int pickLines,
        IReadOnlyList<RelocationMoveLine> lines,
        string? rejection,
        decimal savedMetersPerDay)
    {
        ArgumentNullException.ThrowIfNull(abcClass);
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            throw new ArgumentException("A move carries at least one line.", nameof(lines));
        }

        return new RelocationMove
        {
            Id = Guid.CreateVersion7(),
            Ordinal = ordinal,
            OwnerId = ownerId,
            VariantId = variantId,
            FromLocationId = fromLocationId,
            ToLocationId = toLocationId,
            AbcClass = abcClass,
            PickLines = pickLines,
            Units = lines.Sum(line => line.Quantity),
            Lines = [.. lines.OrderBy(line => line.LotId.HasValue).ThenBy(line => line.LotId)],
            Valid = rejection is null,
            Rejection = rejection,
            SavedMetersPerDay = savedMetersPerDay,
        };
    }

    internal void AssignTask(Guid taskId) => TaskId = taskId;
}

/// <summary>
/// Una propuesta de reubicación (spec 2026-12-07): la foto de lo que el motor recomendó. No hay método que cambie parámetros,
/// movimientos ni métricas; un cálculo nuevo es otra propuesta. Guarda <see cref="Guid"/> y no los ids de <c>Warehousing</c>: la FK
/// a bodega la crea la migración a mano.
/// </summary>
public sealed class RelocationProposal
{
    public const int MaxMovesLimit = 200;

    // Una respuesta del analista trae hasta 6 párrafos y también puede originar la propuesta.
    private const int MaxAiParagraphs = 6;

    /// <summary>La vigencia de una propuesta (§6.10).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private readonly List<RelocationMove> _moves = [];

    private RelocationProposal()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public RelocationProposalStatus Status { get; private set; }

    public RelocationOrigin Origin { get; private set; }

    /// <summary>Los párrafos de la recomendación con que se confirmó; <c>null</c> en <c>Rules</c>.</summary>
    public IReadOnlyList<string>? AiExplanation { get; private set; }

    /// <summary>La fila del registro de esa recomendación; <c>null</c> en <c>Rules</c>. Sin FK.</summary>
    public Guid? AiRequestId { get; private set; }

    public RelocationObjective Objective { get; private set; }

    public RelocationScope Scope { get; private set; }

    public int MaxMoves { get; private set; }

    public RelocationRules Rules { get; private set; } = default!;

    public int BasedOnProfileVersion { get; private set; }

    public long LayoutVersion { get; private set; }

    public DateTimeOffset WindowFrom { get; private set; }

    public DateTimeOffset WindowTo { get; private set; }

    public int WindowDays { get; private set; }

    public string TravelOrigin { get; private set; } = string.Empty;

    public RelocationMetrics Before { get; private set; } = default!;

    public RelocationMetrics After { get; private set; } = default!;

    public int ValidCount { get; private set; }

    /// <summary>Membresía de quien calculó.</summary>
    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>Membresía de quien aprobó o descartó; <c>null</c> si la marcó vencida el sistema.</summary>
    public Guid? ResolvedBy { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public long Version { get; private set; }

    public IReadOnlyList<RelocationMove> Moves => _moves;

    /// <summary>Las violaciones son defectos de quien llama (el validador ya respondió 422 antes): lanzan
    /// <see cref="ArgumentException"/>.</summary>
    public static RelocationProposal CreateDraft(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        RelocationObjective objective,
        RelocationScope scope,
        int maxMoves,
        RelocationRules rules,
        int profileVersion,
        long layoutVersion,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        int windowDays,
        string travelOrigin,
        RelocationMetrics before,
        RelocationMetrics after,
        IReadOnlyList<RelocationMove> moves,
        Guid createdBy,
        DateTimeOffset now,
        RelocationAiOrigin? ai = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(travelOrigin);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(moves);
        if (maxMoves is < 1 or > MaxMovesLimit)
        {
            throw new ArgumentException($"maxMoves goes from 1 to {MaxMovesLimit}.", nameof(maxMoves));
        }

        if (moves.Where((move, index) => move.Ordinal != index + 1).Any())
        {
            throw new ArgumentException("The ordinals must be consecutive from 1.", nameof(moves));
        }

        var validCount = moves.Count(move => move.Valid);
        if (validCount > maxMoves)
        {
            throw new ArgumentException("There are more valid moves than maxMoves.", nameof(moves));
        }

        if (ai is not null
            && (ai.RequestId == Guid.Empty
                || ai.Paragraphs.Count is < 1 or > MaxAiParagraphs
                || ai.Paragraphs.Any(string.IsNullOrWhiteSpace)))
        {
            throw new ArgumentException(
                $"An AI origin carries its request and 1 to {MaxAiParagraphs} non-blank paragraphs.", nameof(ai));
        }

        var proposal = new RelocationProposal
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Status = RelocationProposalStatus.Draft,
            Origin = ai is null ? RelocationOrigin.Rules : RelocationOrigin.AiAssisted,
            AiExplanation = ai is null ? null : [.. ai.Paragraphs],
            AiRequestId = ai?.RequestId,
            Objective = objective,
            Scope = scope,
            MaxMoves = maxMoves,
            Rules = rules,
            BasedOnProfileVersion = profileVersion,
            LayoutVersion = layoutVersion,
            WindowFrom = windowFrom,
            WindowTo = windowTo,
            WindowDays = windowDays,
            TravelOrigin = travelOrigin,
            Before = before,
            After = after,
            ValidCount = validCount,
            CreatedBy = createdBy,
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
            Version = 1,
        };
        proposal._moves.AddRange(moves);

        return proposal;
    }

    public bool IsExpired(DateTimeOffset now) => Status == RelocationProposalStatus.Draft && now >= ExpiresAt;

    /// <summary>Lo que una lectura muestra sin escribir (§6.10): un borrador vencido, o cuyo plano o perfil activo ya no son los del
    /// cálculo, sale <c>Stale</c>.</summary>
    public RelocationProposalStatus EffectiveStatus(DateTimeOffset now, long currentLayoutVersion, int? activeProfileVersion) =>
        Status == RelocationProposalStatus.Draft
        && (IsExpired(now) || currentLayoutVersion != LayoutVersion || activeProfileVersion != BasedOnProfileVersion)
            ? RelocationProposalStatus.Stale
            : Status;

    /// <summary>Exige exactamente un id de tarea por cada movimiento válido, por ordinal.</summary>
    public void Approve(Guid by, DateTimeOffset now, IReadOnlyDictionary<int, Guid> taskIdByOrdinal)
    {
        ArgumentNullException.ThrowIfNull(taskIdByOrdinal);
        EnsureDraft();
        var valid = _moves.Where(move => move.Valid).ToList();
        if (taskIdByOrdinal.Count != valid.Count || valid.Any(move => !taskIdByOrdinal.ContainsKey(move.Ordinal)))
        {
            throw new ArgumentException("There must be exactly one task per valid move.", nameof(taskIdByOrdinal));
        }

        foreach (var move in valid)
        {
            move.AssignTask(taskIdByOrdinal[move.Ordinal]);
        }

        Resolve(RelocationProposalStatus.Approved, by, now);
    }

    public void Discard(Guid by, DateTimeOffset now)
    {
        if (Status is not (RelocationProposalStatus.Draft or RelocationProposalStatus.Stale))
        {
            throw new InvalidOperationException("The proposal is already resolved.");
        }

        Resolve(RelocationProposalStatus.Discarded, by, now);
    }

    public void MarkStale(DateTimeOffset now)
    {
        EnsureDraft();
        Resolve(RelocationProposalStatus.Stale, null, now);
    }

    private void EnsureDraft()
    {
        if (Status != RelocationProposalStatus.Draft)
        {
            throw new InvalidOperationException("Only a draft proposal can change this way.");
        }
    }

    private void Resolve(RelocationProposalStatus status, Guid? by, DateTimeOffset now)
    {
        Status = status;
        ResolvedBy = by;
        ResolvedAt = now;
        Version++;
    }
}
