namespace Modules.Pos.Domain.Restaurant;

/// <summary>
/// El salón de un tenant (spec 905): se reemplaza entero y cada cambio sube <see cref="Version"/>. Abrir o mover una
/// cuenta no lo toca.
/// </summary>
public sealed class Floor
{
    private const int MetreDecimals = 3;
    private const int DegreeDecimals = 2;

    private readonly List<DiningZone> _zones = [];
    private readonly List<DiningTable> _tables = [];
    private readonly List<FloorElement> _elements = [];

    private Floor()
    {
    }

    public Guid TenantId { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal LengthM { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<DiningZone> Zones => [.. _zones.OrderBy(zone => zone.Position)];

    public IReadOnlyList<DiningTable> Tables => [.. _tables.OrderBy(table => table.Position)];

    public IReadOnlyList<FloorElement> Elements => [.. _elements.OrderBy(element => element.Position)];

    /// <summary>El salón de quien nunca guardó: 18 × 12, vacío y en versión 0. No se persiste por sí solo (D-5).</summary>
    public static Floor CreateDefault(Guid tenantId) =>
        new()
        {
            TenantId = tenantId,
            WidthM = RestaurantLimits.DefaultWidthM,
            LengthM = RestaurantLimits.DefaultLengthM,
        };

    public DiningTable? FindTable(Guid tableId) => _tables.SingleOrDefault(table => table.Id == tableId);

    /// <summary>
    /// Normaliza, valida todo y sólo entonces cambia el salón. Devuelve <c>false</c>, sin subir la versión, si lo
    /// recibido es lo que ya está guardado (D-7).
    /// </summary>
    public bool Replace(FloorLayoutInput layout, IReadOnlySet<Guid> occupiedTableIds, DateTimeOffset now)
    {
        var next = Normalize(layout);

        EnsureUniqueTableNames(next.Tables);
        EnsureOccupiedTablesRemain(next.Tables, occupiedTableIds);
        EnsureInside(next);
        EnsureNoOverlap(next);

        if (IsSameAsStored(next))
        {
            return false;
        }

        WidthM = next.WidthM;
        LengthM = next.LengthM;
        Sync(
            _zones,
            next.Zones,
            zone => zone.Id,
            input => input.Id,
            (input, position) => new DiningZone(TenantId, input, position),
            (zone, input, position) => zone.Apply(input, position));
        Sync(
            _tables,
            next.Tables,
            table => table.Id,
            input => input.Id,
            (input, position) => new DiningTable(TenantId, input, position),
            (table, input, position) => table.Apply(input, position));
        Sync(
            _elements,
            next.Elements,
            element => element.Id,
            input => input.Id,
            (input, position) => new FloorElement(TenantId, input, position),
            (element, input, position) => element.Apply(input, position));
        Version++;
        UpdatedAt = now;
        return true;
    }

    // Lo que se valida es lo que se guarda y lo que vuelve (spec 905, «Normalización»).
    private static FloorLayoutInput Normalize(FloorLayoutInput layout) =>
        new(
            Metres(layout.WidthM),
            Metres(layout.LengthM),
            [.. layout.Zones.Select(zone => zone with
            {
                Name = zone.Name.Trim(),
                X = Metres(zone.X),
                Z = Metres(zone.Z),
                WidthM = Metres(zone.WidthM),
                DepthM = Metres(zone.DepthM),
            })],
            [.. layout.Tables.Select(table => table with
            {
                Name = table.Name.Trim(),
                X = Metres(table.X),
                Z = Metres(table.Z),
                WidthM = Metres(table.WidthM),
                DepthM = Metres(table.DepthM),
                RotationDeg = Degrees(table.RotationDeg),
            })],
            [.. layout.Elements.Select(element => element with
            {
                Name = string.IsNullOrWhiteSpace(element.Name) ? null : element.Name.Trim(),
                X = Metres(element.X),
                Z = Metres(element.Z),
                WidthM = Metres(element.WidthM),
                DepthM = Metres(element.DepthM),
                RotationDeg = Degrees(element.RotationDeg),
            })]);

    private static decimal Metres(decimal value) => Math.Round(value, MetreDecimals, MidpointRounding.AwayFromZero);

    // En [0, 360). Se redondea antes del módulo: 359.999 es 0, no 360.
    private static decimal Degrees(decimal value)
    {
        var turn = Math.Round(value, DegreeDecimals, MidpointRounding.AwayFromZero) % 360m;
        return turn < 0 ? turn + 360m : turn;
    }

    private static void EnsureUniqueTableNames(IReadOnlyList<DiningTableInput> tables)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < tables.Count; index++)
        {
            if (!names.Add(tables[index].Name))
            {
                throw RestaurantLayoutException.NameTaken(index, tables[index].Id);
            }
        }
    }

    private void EnsureOccupiedTablesRemain(IReadOnlyList<DiningTableInput> tables, IReadOnlySet<Guid> occupiedTableIds)
    {
        var remaining = tables.Select(table => table.Id).ToHashSet();
        var removed = Tables.FirstOrDefault(table => occupiedTableIds.Contains(table.Id) && !remaining.Contains(table.Id));
        if (removed is not null)
        {
            throw RestaurantLayoutException.TableInUse(removed.Id);
        }
    }

    private static void EnsureInside(FloorLayoutInput layout)
    {
        void Ensure(Guid id, FloorRect piece, decimal toleranceM)
        {
            if (!FloorGeometry.IsInside(piece, layout.WidthM, layout.LengthM, toleranceM))
            {
                throw RestaurantLayoutException.OutOfBounds(id);
            }
        }

        foreach (var zone in layout.Zones)
        {
            Ensure(zone.Id, new FloorRect(zone.X, zone.Z, zone.WidthM, zone.DepthM, 0m), RestaurantLimits.ContactToleranceM);
        }

        foreach (var table in layout.Tables)
        {
            Ensure(table.Id, RectOf(table), RestaurantLimits.ContactToleranceM);
        }

        foreach (var element in layout.Elements)
        {
            var onEdge = element.Kind is FloorElementKind.Wall or FloorElementKind.Door or FloorElementKind.Window;
            Ensure(
                element.Id,
                RectOf(element),
                onEdge ? RestaurantLimits.EdgeToleranceM : RestaurantLimits.ContactToleranceM);
        }
    }

    // Sólo las mesas chocan (D-11): contra otras mesas y contra lo que ocupa piso.
    private static void EnsureNoOverlap(FloorLayoutInput layout)
    {
        var obstacles = layout.Elements
            .Where(element => element.Kind is FloorElementKind.Wall or FloorElementKind.Bar
                or FloorElementKind.Column or FloorElementKind.Plant)
            .Select(element => (element.Id, Rect: RectOf(element)))
            .ToList();

        for (var index = 0; index < layout.Tables.Count; index++)
        {
            var table = layout.Tables[index];
            var rect = RectOf(table);
            for (var other = index + 1; other < layout.Tables.Count; other++)
            {
                if (FloorGeometry.Overlaps(rect, RectOf(layout.Tables[other])))
                {
                    throw RestaurantLayoutException.Overlap(table.Id, layout.Tables[other].Id);
                }
            }

            foreach (var (obstacleId, obstacle) in obstacles)
            {
                if (FloorGeometry.Overlaps(rect, obstacle))
                {
                    throw RestaurantLayoutException.Overlap(table.Id, obstacleId);
                }
            }
        }
    }

    private static FloorRect RectOf(DiningTableInput table) =>
        new(table.X, table.Z, table.WidthM, table.DepthM, table.RotationDeg);

    private static FloorRect RectOf(FloorElementInput element) =>
        new(element.X, element.Z, element.WidthM, element.DepthM, element.RotationDeg);

    private bool IsSameAsStored(FloorLayoutInput next) =>
        next.WidthM == WidthM
        && next.LengthM == LengthM
        && next.Zones.SequenceEqual(Zones.Select(zone => zone.ToInput()))
        && next.Tables.SequenceEqual(Tables.Select(table => table.ToInput()))
        && next.Elements.SequenceEqual(Elements.Select(element => element.ToInput()));

    // La pieza que sigue se actualiza en su instancia: EF la rastrea por clave y no admite otra con el mismo id.
    private static void Sync<TPiece, TInput>(
        List<TPiece> pieces,
        IReadOnlyList<TInput> inputs,
        Func<TPiece, Guid> pieceId,
        Func<TInput, Guid> inputId,
        Func<TInput, int, TPiece> create,
        Action<TPiece, TInput, int> apply)
    {
        var current = pieces.ToDictionary(pieceId);
        var next = new List<TPiece>(inputs.Count);
        for (var position = 0; position < inputs.Count; position++)
        {
            var input = inputs[position];
            if (current.TryGetValue(inputId(input), out var piece))
            {
                apply(piece, input, position);
                next.Add(piece);
            }
            else
            {
                next.Add(create(input, position));
            }
        }

        pieces.Clear();
        pieces.AddRange(next);
    }
}

/// <summary>Zona del salón. No gira y no es una zona de bodega.</summary>
public sealed class DiningZone
{
    private DiningZone()
    {
    }

    internal DiningZone(Guid tenantId, DiningZoneInput input, int position)
    {
        TenantId = tenantId;
        Id = input.Id;
        Apply(input, position);
    }

    public Guid TenantId { get; private set; }

    public Guid Id { get; private set; }

    public int Position { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public decimal X { get; private set; }

    public decimal Z { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal DepthM { get; private set; }

    public FloorStyle FloorStyle { get; private set; }

    internal void Apply(DiningZoneInput input, int position)
    {
        Position = position;
        Name = input.Name;
        X = input.X;
        Z = input.Z;
        WidthM = input.WidthM;
        DepthM = input.DepthM;
        FloorStyle = input.FloorStyle;
    }

    internal DiningZoneInput ToInput() => new(Id, Name, X, Z, WidthM, DepthM, FloorStyle);
}

/// <summary>Mesa del salón. Su zona no se guarda: se calcula al leer por la posición de su centro.</summary>
public sealed class DiningTable
{
    private DiningTable()
    {
    }

    internal DiningTable(Guid tenantId, DiningTableInput input, int position)
    {
        TenantId = tenantId;
        Id = input.Id;
        Apply(input, position);
    }

    public Guid TenantId { get; private set; }

    public Guid Id { get; private set; }

    public int Position { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public int Seats { get; private set; }

    public TableShape Shape { get; private set; }

    public decimal X { get; private set; }

    public decimal Z { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal DepthM { get; private set; }

    public decimal RotationDeg { get; private set; }

    internal void Apply(DiningTableInput input, int position)
    {
        Position = position;
        Name = input.Name;
        Seats = input.Seats;
        Shape = input.Shape;
        X = input.X;
        Z = input.Z;
        WidthM = input.WidthM;
        DepthM = input.DepthM;
        RotationDeg = input.RotationDeg;
    }

    internal DiningTableInput ToInput() => new(Id, Name, Seats, Shape, X, Z, WidthM, DepthM, RotationDeg);
}

/// <summary>Elemento del salón (pared, puerta, barra…). No se le abre cuenta.</summary>
public sealed class FloorElement
{
    private FloorElement()
    {
    }

    internal FloorElement(Guid tenantId, FloorElementInput input, int position)
    {
        TenantId = tenantId;
        Id = input.Id;
        Apply(input, position);
    }

    public Guid TenantId { get; private set; }

    public Guid Id { get; private set; }

    public int Position { get; private set; }

    public FloorElementKind Kind { get; private set; }

    public string? Name { get; private set; }

    public decimal X { get; private set; }

    public decimal Z { get; private set; }

    public decimal WidthM { get; private set; }

    public decimal DepthM { get; private set; }

    public decimal RotationDeg { get; private set; }

    internal void Apply(FloorElementInput input, int position)
    {
        Position = position;
        Kind = input.Kind;
        Name = input.Name;
        X = input.X;
        Z = input.Z;
        WidthM = input.WidthM;
        DepthM = input.DepthM;
        RotationDeg = input.RotationDeg;
    }

    internal FloorElementInput ToInput() => new(Id, Kind, Name, X, Z, WidthM, DepthM, RotationDeg);
}
