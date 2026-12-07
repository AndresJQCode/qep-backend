namespace Modules.Wms.Domain.Warehousing;

/// <summary>Los tipos de elemento del plano (spec 2026-12-06 §3). Los nombres viajan por la API y viven en <c>CK_layout_elements_kind</c>.</summary>
public enum LayoutElementKind
{
    Rack,
    Zone,
    Dock,

    /// <summary>Una mesa de trabajo (puesto de empaque), atada a un <c>Bin</c> con rol <c>Packing</c> y dibujada dentro de su zona.</summary>
    Station,
}

/// <summary>
/// Un elemento como llega para guardarse (spec 2026-12-06 §2.3): <see cref="Id"/> nulo es un elemento nuevo y el servidor le da el suyo.
/// <see cref="Levels"/> y <see cref="Positions"/> sólo los pone el generador de estanterías; un elemento existente conserva los suyos.
/// </summary>
public sealed record LayoutElementDraft(
    Guid? Id,
    LayoutElementKind Kind,
    Guid? LocationId,
    string Name,
    decimal X,
    decimal Z,
    decimal WidthM,
    decimal DepthM,
    decimal HeightM,
    decimal RotationDeg,
    int? Levels = null,
    int? Positions = null);

/// <summary>
/// El plano de una bodega: las medidas del edificio y sus elementos (spec 2026-12-06). Una fila por bodega; sin fila la bodega no tiene
/// plano. Guarda <see cref="Guid"/> y no los ids de <c>Warehousing</c>: las FKs a bodega y ubicación las crea la migración a mano, como
/// las de <c>HandlingUnit</c>.
/// <para>La rebanada 2 lo escribe, y la geometría (<see cref="LayoutGeometry"/>) es regla de este agregado: <see cref="Replace"/>,
/// <see cref="AddRacks"/> y <see cref="RemoveElement"/> la validan y suben la versión <b>una vez</b>. Los valores se redondean a lo que se guarda
/// <b>antes</b> de comprobar, para que lo comprobado sea lo guardado. Nunca tocan una <c>Location</c>: mover una estantería no cambia sus códigos.</para>
/// </summary>
public sealed class WarehouseLayout
{
    private readonly List<LayoutElement> _elements = [];

    private WarehouseLayout()
    {
    }

    public Guid WarehouseId { get; private set; }

    public Guid TenantId { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal LengthM { get; private set; }

    public decimal HeightM { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public LayoutBuilding Building => new(WidthM, LengthM, HeightM);

    public IReadOnlyList<LayoutElement> Elements => _elements;

    /// <summary>Un plano nuevo con sus elementos, ya validados. Nace con versión 1: no pasa por <see cref="Replace"/> para no subirla.</summary>
    public static WarehouseLayout Create(
        Guid tenantId, Guid warehouseId, LayoutBuilding building, IReadOnlyList<LayoutElementDraft> drafts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        var rounded = RoundBuilding(building);
        var planned = Normalize(drafts);
        EnsureValid(rounded, planned, []);

        var layout = new WarehouseLayout
        {
            TenantId = tenantId,
            WarehouseId = warehouseId,
            WidthM = rounded.WidthM,
            LengthM = rounded.LengthM,
            HeightM = rounded.HeightM,
            Version = 1,
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime(),
        };
        layout._elements.AddRange(planned.Select(draft => LayoutElement.Create(tenantId, warehouseId, draft)));
        return layout;
    }

    public LayoutElement? FindElement(Guid id) => _elements.FirstOrDefault(element => element.Id == id);

    /// <summary>Los elementos como las comprobaciones de geometría los necesitan.</summary>
    public IReadOnlyList<LayoutPlacedElement> Placed() =>
        [.. _elements.Select(element => new LayoutPlacedElement(element.Id, element.Name, element.Kind, element.Footprint))];

    /// <summary>
    /// Reemplaza el edificio y los elementos enteros (spec §2.3). Un elemento con id lo conserva y se mueve; uno sin id es nuevo; uno que no
    /// viene sale del plano. Valida la geometría sobre el resultado y, si algo lanza, no deja nada a medias. Devuelve <c>false</c> y no toca
    /// la versión si no cambia nada (repetir el mismo <c>PUT</c> es un 200 sin auditar). Un id que no es de este plano, un id repetido o un
    /// cambio de <c>kind</c> son errores del llamador (<see cref="ArgumentException"/>): el validador y el handler ya los dan con su campo.
    /// </summary>
    public bool Replace(LayoutBuilding building, IReadOnlyList<LayoutElementDraft> drafts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        var rounded = RoundBuilding(building);
        var planned = Normalize(drafts);
        var current = _elements.ToDictionary(element => element.Id);
        for (var index = 0; index < drafts.Count; index++)
        {
            if (drafts[index].Id is not { } id)
            {
                continue;
            }

            if (!current.TryGetValue(id, out var existing))
            {
                throw new ArgumentException("An element id must belong to this layout.", nameof(drafts));
            }

            if (existing.Kind != drafts[index].Kind)
            {
                throw new ArgumentException("An element keeps its kind.", nameof(drafts));
            }
        }

        EnsureValid(rounded, planned, []);

        var changed = rounded != Building;
        WidthM = rounded.WidthM;
        LengthM = rounded.LengthM;
        HeightM = rounded.HeightM;
        var kept = new HashSet<Guid>();
        foreach (var draft in planned)
        {
            kept.Add(draft.Id!.Value);
            if (current.TryGetValue(draft.Id.Value, out var existing))
            {
                changed |= existing.Apply(draft);
            }
            else
            {
                _elements.Add(LayoutElement.Create(TenantId, WarehouseId, draft));
                changed = true;
            }
        }

        changed |= _elements.RemoveAll(element => !kept.Contains(element.Id)) > 0;

        if (changed)
        {
            Bump(now);
        }

        return changed;
    }

    /// <summary>
    /// Primer paso del reemplazo cuando una ubicación pasa de un elemento a otro: el índice único <c>IX_layout_elements_location</c> puede chocar
    /// a mitad del guardado, y EF no sabe ordenar un intercambio. Suelta la ubicación de los elementos que otro va a recibir; quien llama guarda
    /// este paso sin confirmar y después aplica <see cref="Replace"/>. Devuelve <c>false</c> si no hay nada que soltar.
    /// </summary>
    public bool ReleaseLocations(IReadOnlyList<LayoutElementDraft> drafts)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        var wanted = drafts
            .Where(draft => draft.LocationId is not null)
            .ToDictionary(draft => draft.LocationId!.Value, draft => draft.Id);

        var released = false;
        foreach (var element in _elements)
        {
            if (element.LocationId is { } location && wanted.TryGetValue(location, out var wantedBy) && wantedBy != element.Id)
            {
                element.ClearLocation();
                released = true;
            }
        }

        return released;
    }

    /// <summary>Agrega las estanterías que genera un bloque colgado de una zona existente (spec §2.4).</summary>
    public void AddRacks(IReadOnlyList<LayoutElementDraft> racks, DateTimeOffset now) => AddRacks(racks, zone: null, now);

    /// <summary>
    /// Agrega las estanterías que genera un bloque (spec §2.4) y, si el bloque crea su zona, la geometría de la zona. Revalida la geometría
    /// contra el plano y entre ellas, aunque el plan ya la comprobó: el agregado no se fía de quien lo llama. Sube la versión una vez.
    /// </summary>
    public void AddRacks(IReadOnlyList<LayoutElementDraft> racks, LayoutElementDraft? zone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(racks);
        if (racks.Any(draft => draft.Kind != LayoutElementKind.Rack))
        {
            throw new ArgumentException("A generated block only adds racks.", nameof(racks));
        }

        if (zone is not null && zone.Kind != LayoutElementKind.Zone)
        {
            throw new ArgumentException("The zone of a generated block must be a zone.", nameof(zone));
        }

        var planned = Normalize(zone is null ? racks : [zone, .. racks]);
        if (planned.Any(draft => _elements.Any(element => element.Id == draft.Id)))
        {
            throw new ArgumentException("A generated element needs an id that is not in the layout yet.", nameof(racks));
        }

        EnsureValid(Building, planned, Placed());
        _elements.AddRange(planned.Select(draft => LayoutElement.Create(TenantId, WarehouseId, draft)));
        Bump(now);
    }

    /// <summary>Quita un elemento del plano y sube la versión. Las ubicaciones no se tocan: borrarlas es del agregado de la bodega.</summary>
    public LayoutElement RemoveElement(Guid id, DateTimeOffset now)
    {
        var element = FindElement(id) ?? throw new InvalidOperationException($"Element {id} does not belong to layout {WarehouseId}.");
        _elements.Remove(element);
        Bump(now);
        return element;
    }

    private void Bump(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }

    private static LayoutBuilding RoundBuilding(LayoutBuilding building)
    {
        var rounded = new LayoutBuilding(
            LayoutGeometry.RoundMeters(building.WidthM), LayoutGeometry.RoundMeters(building.LengthM), LayoutGeometry.RoundMeters(building.HeightM));
        if (new[] { rounded.WidthM, rounded.LengthM, rounded.HeightM }.Any(value => value is < LayoutGeometry.MinSizeM or > LayoutGeometry.MaxMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(building), "The building dimensions must be positive and fit numeric(9,3).");
        }

        return rounded;
    }

    /// <summary>Las medidas redondeadas a lo que se guarda y un id para cada elemento (el de un elemento nuevo lo da el servidor).</summary>
    private static List<LayoutElementDraft> Normalize(IReadOnlyList<LayoutElementDraft> drafts)
    {
        var planned = drafts
            .Select(draft => draft with
            {
                Id = draft.Id ?? Guid.CreateVersion7(),
                Name = draft.Name.Trim(),
                X = LayoutGeometry.RoundMeters(draft.X),
                Z = LayoutGeometry.RoundMeters(draft.Z),
                WidthM = LayoutGeometry.RoundMeters(draft.WidthM),
                DepthM = LayoutGeometry.RoundMeters(draft.DepthM),
                HeightM = LayoutGeometry.RoundMeters(draft.HeightM),
                RotationDeg = LayoutGeometry.RoundDegrees(draft.RotationDeg),
            })
            .ToList();
        if (planned.Select(draft => draft.Id).Distinct().Count() != planned.Count)
        {
            throw new ArgumentException("An element appears twice.", nameof(drafts));
        }

        if (planned.Any(draft => draft.WidthM < LayoutGeometry.MinSizeM || draft.DepthM < LayoutGeometry.MinSizeM || draft.HeightM < LayoutGeometry.MinSizeM))
        {
            throw new ArgumentOutOfRangeException(nameof(drafts), "An element needs a positive size.");
        }

        return planned;
    }

    /// <summary>
    /// La geometría de <paramref name="subjects"/>: cada uno cabe en el edificio, y ninguno se cruza con uno de <paramref name="others"/> ni con
    /// uno anterior de la misma lista (el nombrado es el posterior). Primero lo que se sale, después los cruces. Una caja alineada a los ejes
    /// descarta los pares lejanos antes del SAT: un bloque trae miles de estanterías.
    /// </summary>
    private static void EnsureValid(LayoutBuilding building, List<LayoutElementDraft> subjects, IReadOnlyList<LayoutPlacedElement> others)
    {
        var footprints = subjects.Select(Footprint).ToList();
        for (var index = 0; index < subjects.Count; index++)
        {
            if (!LayoutGeometry.FitsIn(building, footprints[index]))
            {
                throw new LayoutOutOfBuildingException(subjects[index].Id, subjects[index].Name);
            }
        }

        var bounds = footprints.Select(LayoutGeometry.BoundsOf).ToList();
        var otherBounds = others.Select(other => LayoutGeometry.BoundsOf(other.Footprint)).ToList();
        for (var index = 0; index < subjects.Count; index++)
        {
            var subject = subjects[index];
            for (var other = 0; other < others.Count; other++)
            {
                if (LayoutGeometry.Collides(subject.Kind, others[other].Kind)
                    && bounds[index].Meets(otherBounds[other])
                    && LayoutGeometry.Overlaps(footprints[index], others[other].Footprint))
                {
                    throw new LayoutOverlapException(subject.Id!.Value, subject.Name, others[other].Id, others[other].Name);
                }
            }

            for (var earlier = 0; earlier < index; earlier++)
            {
                if (LayoutGeometry.Collides(subject.Kind, subjects[earlier].Kind)
                    && bounds[index].Meets(bounds[earlier])
                    && LayoutGeometry.Overlaps(footprints[index], footprints[earlier]))
                {
                    throw new LayoutOverlapException(subject.Id!.Value, subject.Name, subjects[earlier].Id!.Value, subjects[earlier].Name);
                }
            }
        }
    }

    private static LayoutFootprint Footprint(LayoutElementDraft draft) =>
        new(draft.X, draft.Z, draft.WidthM, draft.DepthM, draft.HeightM, draft.RotationDeg);
}

/// <summary>Un elemento del plano: posición en metros desde la esquina del edificio, tamaño y giro. <c>LocationId</c> lo ata a una ubicación.</summary>
public sealed class LayoutElement
{
    /// <summary>El largo del nombre, el de la columna <c>name</c>.</summary>
    public const int NameMaxLength = 80;

    private LayoutElement()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public LayoutElementKind Kind { get; private set; }

    public Guid? LocationId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public decimal XM { get; private set; }

    public decimal ZM { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal DepthM { get; private set; }

    public decimal HeightM { get; private set; }

    public decimal RotationDeg { get; private set; }

    public int? Levels { get; private set; }

    public int? Positions { get; private set; }

    public LayoutFootprint Footprint => new(XM, ZM, WidthM, DepthM, HeightM, RotationDeg);

    /// <summary>Un elemento nuevo desde un borrador ya normalizado (con id y medidas redondeadas).</summary>
    internal static LayoutElement Create(Guid tenantId, Guid warehouseId, LayoutElementDraft draft) =>
        new()
        {
            Id = draft.Id ?? throw new ArgumentException("A new element needs an id.", nameof(draft)),
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Kind = draft.Kind,
            LocationId = draft.LocationId,
            Name = draft.Name,
            XM = draft.X,
            ZM = draft.Z,
            WidthM = draft.WidthM,
            DepthM = draft.DepthM,
            HeightM = draft.HeightM,
            RotationDeg = draft.RotationDeg,
            Levels = draft.Levels,
            Positions = draft.Positions,
        };

    /// <summary>Mueve, redimensiona y renombra con un borrador ya normalizado, y dice si algo cambió. <c>Kind</c>, <c>Levels</c> y
    /// <c>Positions</c> no se tocan: los dos últimos son del generador.</summary>
    internal bool Apply(LayoutElementDraft draft)
    {
        var changed = LocationId != draft.LocationId
            || Name != draft.Name
            || XM != draft.X
            || ZM != draft.Z
            || WidthM != draft.WidthM
            || DepthM != draft.DepthM
            || HeightM != draft.HeightM
            || RotationDeg != draft.RotationDeg;

        LocationId = draft.LocationId;
        Name = draft.Name;
        XM = draft.X;
        ZM = draft.Z;
        WidthM = draft.WidthM;
        DepthM = draft.DepthM;
        HeightM = draft.HeightM;
        RotationDeg = draft.RotationDeg;
        return changed;
    }

    internal void ClearLocation() => LocationId = null;
}
