using System.Globalization;
using System.Text;

namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Lo que el generador pide (spec 2026-12-06 §2.4): un pasillo con <see cref="Sides"/> lados de <see cref="RacksPerSide"/> estanterías, cada
/// una con <see cref="BaysPerRack"/> módulos, <see cref="Levels"/> niveles y <see cref="PositionsPerLevel"/> posiciones por nivel y módulo.
/// <see cref="OriginX"/> y <see cref="OriginZ"/> son la esquina mínima de la huella <b>del bloque</b> ya girado (el mismo pivote de un elemento).
/// El pasillo cuelga de una zona: <b>exactamente una</b> de <see cref="ZoneId"/> (existente) o <see cref="NewZoneCode"/> (se crea con el bloque,
/// con el <see cref="Role"/> del bloque y su envolvente como geometría).
/// </summary>
public sealed record RackBlockSpec(
    LocationId? ZoneId,
    string AisleCode,
    int RacksPerSide,
    int Sides,
    int BaysPerRack,
    int Levels,
    int PositionsPerLevel,
    decimal BayWidthM,
    decimal DepthM,
    decimal LevelHeightM,
    decimal AisleWidthM,
    decimal OriginX,
    decimal OriginZ,
    decimal RotationDeg,
    LocationRole Role,
    IReadOnlyList<string> StorageClasses,
    LocationCapacity Capacity,
    string? CodePattern,
    string? NewZoneCode = null);

/// <summary>Una ubicación que la generación crearía, en orden padre → hijo. <see cref="Code"/> está normalizado; si no se pudo normalizar
/// (<see cref="CodeIsValid"/> falso) queda el texto armado, para nombrarlo en el conflicto.</summary>
public sealed record RackBlockNode(
    LocationId Id,
    LocationId? ParentId,
    string Code,
    bool CodeIsValid,
    LocationKind Kind,
    LocationRole Role,
    bool AllowsStorage,
    bool AllowsPicking,
    LocationCapacity Capacity,
    IReadOnlyList<string> StorageClasses);

/// <summary>
/// Un problema de la generación. La vista previa los lista todos con 200; la generación lanza el primero como su excepción de dominio
/// (<see cref="ToException"/>). <see cref="ElementId"/> y <see cref="ElementName"/> son la estantería (o la zona nueva) del bloque afectada;
/// <see cref="OtherElementId"/> y <see cref="OtherElementName"/> con cuál se cruza; <see cref="LocationCode"/> el código involucrado.
/// </summary>
public sealed record RackBlockConflict(
    string Code,
    Guid? ElementId,
    string? ElementName,
    string? LocationCode,
    Guid? OtherElementId = null,
    string? OtherElementName = null,
    long? LocationCount = null)
{
    public Exception ToException() =>
        Code switch
        {
            WmsErrorCodes.LayoutTooManyLocations => new LayoutTooManyLocationsException(LocationCount ?? 0, RackBlockPlan.MaxLocations),
            WmsErrorCodes.LayoutOutOfBuilding => new LayoutOutOfBuildingException(ElementId, ElementName ?? string.Empty),
            WmsErrorCodes.LayoutOverlap => new LayoutOverlapException(
                ElementId ?? Guid.Empty, ElementName ?? string.Empty, OtherElementId ?? Guid.Empty, OtherElementName ?? string.Empty),
            WmsErrorCodes.LocationCodeInvalid => new WmsDomainException(
                WmsErrorCodes.LocationCodeInvalid,
                $"El código «{LocationCode}» no es válido: usa de 1 a {LocationCodes.MaxLength} caracteres entre A-Z, 0-9, '.', '_' y '-'."),
            WmsErrorCodes.LocationCodeTaken => new WmsDomainException(
                WmsErrorCodes.LocationCodeTaken, $"El código «{LocationCode}» ya está en uso en esta bodega o se repite dentro del bloque."),
            _ => throw new InvalidOperationException($"'{Code}' is not a conflict of a rack block."),
        };
}

/// <summary>
/// El patrón de los códigos de bin (spec 2026-12-06 §2.4): tokens <c>{aisle}</c>, <c>{side}</c>, <c>{rack}</c>, <c>{bay}</c>, <c>{level}</c> y
/// <c>{position}</c>. Nulo o vacío es <see cref="DefaultPattern"/>, el de la maqueta con la estantería agregada.
/// </summary>
public sealed class RackBlockCodePattern
{
    public const string DefaultPattern = "{aisle}-{side}{rack}-{bay}-{level}-{position}";

    /// <summary>El largo máximo de un patrón: un código de ubicación tiene 32 caracteres, así que uno más largo sólo armaría miles de códigos
    /// enormes antes de rechazarlos.</summary>
    public const int MaxLength = 100;

    public const string AisleToken = "aisle";
    public const string SideToken = "side";
    public const string RackToken = "rack";
    public const string BayToken = "bay";
    public const string LevelToken = "level";
    public const string PositionToken = "position";

    private static readonly HashSet<string> Tokens = [AisleToken, SideToken, RackToken, BayToken, LevelToken, PositionToken];

    // Cada pieza es un literal o un token (Token nulo = literal).
    private readonly List<(string Text, bool IsToken)> _parts;

    private RackBlockCodePattern(string pattern, List<(string Text, bool IsToken)> parts)
    {
        Pattern = pattern;
        _parts = parts;
    }

    public string Pattern { get; }

    /// <summary>Lee el patrón. Un token desconocido, una llave sin cerrar o una llave de cierre suelta lo rechazan.</summary>
    public static bool TryParse(string? pattern, out RackBlockCodePattern result)
    {
        var text = string.IsNullOrWhiteSpace(pattern) ? DefaultPattern : pattern.Trim();
        var parts = new List<(string Text, bool IsToken)>();
        var literal = new StringBuilder();
        result = null!;

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '}')
            {
                return false;
            }

            if (character != '{')
            {
                literal.Append(character);
                continue;
            }

            var close = text.IndexOf('}', index + 1);
            if (close < 0)
            {
                return false;
            }

            var token = text[(index + 1)..close];
            if (!Tokens.Contains(token))
            {
                return false;
            }

            if (literal.Length > 0)
            {
                parts.Add((literal.ToString(), false));
                literal.Clear();
            }

            parts.Add((token, true));
            index = close;
        }

        if (literal.Length > 0)
        {
            parts.Add((literal.ToString(), false));
        }

        result = new RackBlockCodePattern(text, parts);
        return true;
    }

    /// <summary>Arma el código de un bin con los valores ya rellenados con ceros.</summary>
    public string Render(string aisle, string side, string rack, string bay, string level, string position)
    {
        var code = new StringBuilder();
        foreach (var (text, isToken) in _parts)
        {
            code.Append(!isToken ? text : text switch
            {
                AisleToken => aisle,
                SideToken => side,
                RackToken => rack,
                BayToken => bay,
                LevelToken => level,
                _ => position,
            });
        }

        return code.ToString();
    }
}

/// <summary>
/// El plan puro del generador de estanterías (spec 2026-12-06 §2.4): de un <see cref="RackBlockSpec"/> saca, sin leer la base, el árbol
/// <c>Aisle</c> › <c>Rack</c> › <c>Level</c> › <c>Bin</c> (con la <c>Zone</c> encima si se crea una) con sus códigos, la geometría de cada
/// estantería (y de la zona nueva), cuántas ubicaciones crea y los conflictos. <b>Una sola</b> comprobación (<see cref="Check(IReadOnlySet{string}, LayoutBuilding?, IReadOnlyList{LayoutPlacedElement})"/>)
/// sirve a la vista previa y a la generación: la primera lista todo, la segunda lanza el primero.
/// </summary>
public sealed class RackBlockPlan
{
    /// <summary>Ubicaciones por generación: el volumen que el visor ya probó (5 000 bins en una lectura), en una sola transacción con una sola auditoría.</summary>
    public const int MaxLocations = 5000;

    /// <summary>Cuántos códigos de bin trae la muestra de la vista previa.</summary>
    public const int SampleSize = 5;

    private const int MinPaddedWidth = 2;

    private RackBlockPlan(
        RackBlockSpec spec,
        long locationCount,
        IReadOnlyList<RackBlockNode> nodes,
        IReadOnlyList<LayoutElementDraft> elements,
        LayoutElementDraft? zoneElement = null)
    {
        Spec = spec;
        LocationCount = locationCount;
        Nodes = nodes;
        Elements = elements;
        ZoneElement = zoneElement;
    }

    public RackBlockSpec Spec { get; }

    /// <summary>Las filas de <c>Location</c> que se crearían: <c>1 + racks + racks·levels + racks·levels·bays·positions</c>, más una si se crea la
    /// zona, saturado en <see cref="long.MaxValue"/> si el producto no cabe.</summary>
    public long LocationCount { get; }

    /// <summary>Cuántas de esas filas son <c>Bin</c> (las posiciones), saturado igual que <see cref="LocationCount"/>. Sale de la especificación y
    /// no de <see cref="Nodes"/>, así que también vale por encima del tope, donde no se arman nodos.</summary>
    public long BinCount => Bins(Spec);

    public bool IsOverCap => LocationCount > MaxLocations;

    /// <summary>Las ubicaciones en orden padre → hijo (la zona nueva primero, si la hay; después el pasillo). Vacío si pasa del tope: no se arman
    /// 50 000 códigos para decir que sobran.</summary>
    public IReadOnlyList<RackBlockNode> Nodes { get; }

    /// <summary>Un elemento por estantería, con id propio y atado a la ubicación de su estantería. Vacío si pasa del tope.</summary>
    public IReadOnlyList<LayoutElementDraft> Elements { get; }

    /// <summary>La geometría de la zona nueva: la envolvente del bloque. Nulo con una zona existente o si pasa del tope.</summary>
    public LayoutElementDraft? ZoneElement { get; }

    /// <summary>Todo lo que el plano recibiría, la zona nueva primero.</summary>
    public IReadOnlyList<LayoutElementDraft> ElementsToCreate => ZoneElement is null ? Elements : [ZoneElement, .. Elements];

    public bool CreatesZone => Spec.NewZoneCode is not null;

    /// <summary>La zona de la que cuelga el pasillo: la existente o la que se crea.</summary>
    public LocationId ZoneId => Spec.ZoneId ?? Nodes[0].Id;

    public RackBlockNode Aisle => Nodes.First(node => node.Kind == LocationKind.Aisle);

    public LocationId AisleId => Aisle.Id;

    /// <summary>Cuántas ubicaciones crearía una especificación, sin armarla. Calculado en <c>long</c> y saturado: ningún producto desborda.</summary>
    public static long Count(RackBlockSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        // El pasillo, y la zona si se crea.
        return Add(Add(Add(spec.NewZoneCode is null ? 1 : 2, Racks(spec)), LevelRows(spec)), Bins(spec));
    }

    private static long Racks(RackBlockSpec spec) => Multiply(spec.Sides, spec.RacksPerSide);

    private static long LevelRows(RackBlockSpec spec) => Multiply(Racks(spec), spec.Levels);

    private static long Bins(RackBlockSpec spec) => Multiply(Multiply(LevelRows(spec), spec.BaysPerRack), spec.PositionsPerLevel);

    public static RackBlockPlan Create(RackBlockSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.RacksPerSide < 1 || spec.Sides is < 1 or > 2 || spec.BaysPerRack < 1 || spec.Levels < 1 || spec.PositionsPerLevel < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "The block needs at least one of everything and one or two sides.");
        }

        // Red del dominio: el validador ya da el campo.
        if ((spec.ZoneId is null) == (spec.NewZoneCode is null))
        {
            throw new ArgumentException("The block needs exactly one of an existing zone or a new zone code.", nameof(spec));
        }

        if (!RackBlockCodePattern.TryParse(spec.CodePattern, out var pattern))
        {
            throw new ArgumentException("The code pattern is not valid.", nameof(spec));
        }

        var count = Count(spec);
        return count > MaxLocations ? new RackBlockPlan(spec, count, [], []) : Build(spec, pattern, count);
    }

    /// <summary>Los primeros <paramref name="count"/> códigos de bin, en orden de generación.</summary>
    public IReadOnlyList<string> SampleCodes(int count) =>
        [.. Nodes.Where(node => node.Kind == LocationKind.Bin).Take(count).Select(node => node.Code)];

    /// <summary>
    /// Lo que el dominio de las ubicaciones rechazaría y la vista previa no ejercita porque no llama a <c>AddLocation</c>: una zona que no es
    /// una <c>Zone</c> de la bodega (<c>wms.location.parent_invalid</c>), un rol que sólo pone el sistema
    /// (<c>wms.location.role_not_allowed</c>) y una capacidad negativa (<c>wms.location.capacity_invalid</c>). Son errores, no conflictos.
    /// </summary>
    public void EnsureCreatableIn(Warehouse warehouse)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        if (Spec.ZoneId is { } zoneId && warehouse.FindLocation(zoneId) is not { Kind: LocationKind.Zone })
        {
            throw new WmsDomainException(WmsErrorCodes.LocationParentInvalid, "El pasillo debe colgar de una zona de esta bodega.");
        }

        if (LocationCodes.IsSystemRole(Spec.Role))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationRoleNotAllowed, "Ese rol lo pone sólo el sistema: elige otro.");
        }

        if (Spec.Capacity.MaxWeightKg < 0 || Spec.Capacity.MaxVolumeM3 < 0 || Spec.Capacity.MaxUnits < 0)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationCapacityInvalid, "La capacidad no puede ser negativa.");
        }
    }

    /// <summary>
    /// Los problemas de la generación, en este orden: <c>too_many_locations</c> → <c>out_of_building</c> (la zona nueva y luego cada estantería;
    /// sin plano, una sola vez) → <c>overlap</c> (contra el plano y entre los elementos del bloque) → <c>code_invalid</c> → <c>code_taken</c>
    /// (contra los códigos de la bodega y dentro del bloque, zona nueva incluida). Con <c>too_many_locations</c> no se arma lo demás. De los
    /// códigos se informa el primero de cada clase: un patrón malo daría miles de filas iguales.
    /// </summary>
    public IReadOnlyList<RackBlockConflict> Check(
        IReadOnlySet<string> existingCodes, LayoutBuilding? building, IReadOnlyList<LayoutPlacedElement> placed)
    {
        ArgumentNullException.ThrowIfNull(existingCodes);
        ArgumentNullException.ThrowIfNull(placed);

        if (IsOverCap)
        {
            return [new RackBlockConflict(WmsErrorCodes.LayoutTooManyLocations, null, null, null, LocationCount: LocationCount)];
        }

        var conflicts = new List<RackBlockConflict>();
        var subjects = ElementsToCreate;
        var footprints = subjects.Select(Footprint).ToList();

        if (building is not { } size)
        {
            conflicts.Add(new RackBlockConflict(WmsErrorCodes.LayoutOutOfBuilding, null, Aisle.Code, Aisle.Code));
        }
        else
        {
            for (var index = 0; index < subjects.Count; index++)
            {
                if (!LayoutGeometry.FitsIn(size, footprints[index]))
                {
                    conflicts.Add(new RackBlockConflict(
                        WmsErrorCodes.LayoutOutOfBuilding, subjects[index].Id, subjects[index].Name, subjects[index].Name));
                }
            }

            conflicts.AddRange(FindOverlaps(subjects, footprints, placed));
        }

        var invalid = Nodes.FirstOrDefault(node => !node.CodeIsValid);
        if (invalid is not null)
        {
            conflicts.Add(new RackBlockConflict(WmsErrorCodes.LocationCodeInvalid, null, null, invalid.Code));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var repeated = Nodes.Where(node => node.CodeIsValid).FirstOrDefault(node => existingCodes.Contains(node.Code) || !seen.Add(node.Code));
        if (repeated is not null)
        {
            conflicts.Add(new RackBlockConflict(WmsErrorCodes.LocationCodeTaken, null, null, repeated.Code));
        }

        return conflicts;
    }

    /// <summary>La comprobación completa contra una bodega y su plano (<c>null</c> = sin plano): primero lo que es error
    /// (<see cref="EnsureCreatableIn"/>), después los conflictos.</summary>
    public IReadOnlyList<RackBlockConflict> Check(Warehouse warehouse, WarehouseLayout? layout)
    {
        EnsureCreatableIn(warehouse);
        return Check(
            warehouse.Locations.Select(location => location.Code).ToHashSet(StringComparer.Ordinal),
            layout?.Building,
            layout?.Placed() ?? []);
    }

    private static IEnumerable<RackBlockConflict> FindOverlaps(
        IReadOnlyList<LayoutElementDraft> subjects, List<LayoutFootprint> footprints, IReadOnlyList<LayoutPlacedElement> placed)
    {
        // El filtro por caja alineada a los ejes evita llamar al SAT en los miles de pares que están lejos; el SAT decide los que no.
        var ownBounds = footprints.Select(LayoutGeometry.BoundsOf).ToList();
        var placedBounds = placed.Select(element => LayoutGeometry.BoundsOf(element.Footprint)).ToList();

        for (var index = 0; index < subjects.Count; index++)
        {
            var subject = subjects[index];
            var crossed = Enumerable.Range(0, placed.Count).FirstOrDefault(
                other => LayoutGeometry.Collides(subject.Kind, placed[other].Kind)
                    && ownBounds[index].Meets(placedBounds[other])
                    && LayoutGeometry.Overlaps(footprints[index], placed[other].Footprint),
                -1);
            if (crossed >= 0)
            {
                yield return new RackBlockConflict(
                    WmsErrorCodes.LayoutOverlap, subject.Id, subject.Name, subject.Name, placed[crossed].Id, placed[crossed].Name);
                continue;
            }

            // Collides descarta el par zona nueva–estantería: las estanterías viven dentro de su zona.
            var earlier = Enumerable.Range(0, index).FirstOrDefault(
                other => LayoutGeometry.Collides(subject.Kind, subjects[other].Kind)
                    && ownBounds[index].Meets(ownBounds[other])
                    && LayoutGeometry.Overlaps(footprints[index], footprints[other]),
                -1);
            if (earlier >= 0)
            {
                yield return new RackBlockConflict(
                    WmsErrorCodes.LayoutOverlap, subject.Id, subject.Name, subject.Name, subjects[earlier].Id, subjects[earlier].Name);
            }
        }
    }

    private static LayoutFootprint Footprint(LayoutElementDraft element) =>
        new(element.X, element.Z, element.WidthM, element.DepthM, element.HeightM, element.RotationDeg);

    private static RackBlockPlan Build(RackBlockSpec spec, RackBlockCodePattern pattern, long count)
    {
        var aisleCode = Normalize(spec.AisleCode);
        var rackWidth = PaddedWidth(spec.RacksPerSide);
        var bayWidth = PaddedWidth(spec.BaysPerRack);
        var levelWidth = Digits(spec.Levels);
        var positionWidth = Digits(spec.PositionsPerLevel);
        var storesInBins = spec.Role != LocationRole.Packing;
        var picksInBins = spec.Role == LocationRole.Picking;

        var nodes = new List<RackBlockNode>((int)count);
        var elements = new List<LayoutElementDraft>(spec.Sides * spec.RacksPerSide);
        var zoneId = spec.ZoneId;
        LayoutElementDraft? zoneElement = null;
        if (spec.NewZoneCode is { } rawZoneCode)
        {
            var zoneCode = Normalize(rawZoneCode);
            var zone = NewNode(null, zoneCode.Text, zoneCode.Valid, LocationKind.Zone, spec.Role, false, false, LocationCapacity.None, []);
            nodes.Add(zone);
            zoneId = zone.Id;
            zoneElement = Envelope(spec, zone);
        }

        var aisle = NewNode(zoneId, aisleCode.Text, aisleCode.Valid, LocationKind.Aisle, spec.Role, false, false, LocationCapacity.None, []);
        nodes.Add(aisle);

        var geometry = new BlockGeometry(spec);
        for (var side = 0; side < spec.Sides; side++)
        {
            var sideCode = side == 0 ? "I" : "D";
            for (var rackIndex = 0; rackIndex < spec.RacksPerSide; rackIndex++)
            {
                var rackNumber = Pad(rackIndex + 1, rackWidth);
                var rackCode = Normalize($"{aisleCode.Text}-{sideCode}{rackNumber}");
                var rack = NewNode(aisle.Id, rackCode.Text, rackCode.Valid, LocationKind.Rack, spec.Role, false, false, LocationCapacity.None, []);
                nodes.Add(rack);
                var (x, z) = geometry.RackCorner(side, rackIndex);
                elements.Add(new LayoutElementDraft(
                    Guid.CreateVersion7(),
                    LayoutElementKind.Rack,
                    rack.Id.Value,
                    rackCode.Text,
                    x,
                    z,
                    LayoutGeometry.RoundMeters(spec.BaysPerRack * spec.BayWidthM),
                    LayoutGeometry.RoundMeters(spec.DepthM),
                    LayoutGeometry.RoundMeters(spec.Levels * spec.LevelHeightM),
                    LayoutGeometry.RoundDegrees(spec.RotationDeg),
                    spec.Levels,
                    spec.BaysPerRack * spec.PositionsPerLevel));

                for (var level = 1; level <= spec.Levels; level++)
                {
                    var levelNumber = Pad(level, levelWidth);
                    var levelCode = Normalize($"{rackCode.Text}-N{levelNumber}");
                    var levelNode = NewNode(
                        rack.Id, levelCode.Text, levelCode.Valid, LocationKind.Level, spec.Role, false, false, LocationCapacity.None, []);
                    nodes.Add(levelNode);

                    for (var bay = 1; bay <= spec.BaysPerRack; bay++)
                    {
                        for (var position = 1; position <= spec.PositionsPerLevel; position++)
                        {
                            var binCode = Normalize(pattern.Render(
                                aisleCode.Text, sideCode, rackNumber, Pad(bay, bayWidth), levelNumber, Pad(position, positionWidth)));
                            nodes.Add(NewNode(
                                levelNode.Id,
                                binCode.Text,
                                binCode.Valid,
                                LocationKind.Bin,
                                spec.Role,
                                storesInBins,
                                picksInBins,
                                spec.Capacity,
                                spec.StorageClasses));
                        }
                    }
                }
            }
        }

        return new RackBlockPlan(spec, count, nodes, elements, zoneElement);
    }

    /// <summary>La huella del bloque entero, la misma que <see cref="BlockGeometry"/> usa: el origen ya es la esquina mínima de la huella girada,
    /// que es el pivote de un elemento.</summary>
    private static LayoutElementDraft Envelope(RackBlockSpec spec, RackBlockNode zone) =>
        new(
            Guid.CreateVersion7(),
            LayoutElementKind.Zone,
            zone.Id.Value,
            zone.Code,
            LayoutGeometry.RoundMeters(spec.OriginX),
            LayoutGeometry.RoundMeters(spec.OriginZ),
            LayoutGeometry.RoundMeters(spec.RacksPerSide * spec.BaysPerRack * spec.BayWidthM),
            LayoutGeometry.RoundMeters(spec.Sides == 1 ? spec.DepthM : (2 * spec.DepthM) + spec.AisleWidthM),
            LayoutGeometry.RoundMeters(spec.Levels * spec.LevelHeightM),
            LayoutGeometry.RoundDegrees(spec.RotationDeg));

    private static RackBlockNode NewNode(
        LocationId? parentId,
        string code,
        bool valid,
        LocationKind kind,
        LocationRole role,
        bool allowsStorage,
        bool allowsPicking,
        LocationCapacity capacity,
        IReadOnlyList<string> storageClasses) =>
        new(LocationId.New(), parentId, code, valid, kind, role, allowsStorage, allowsPicking, capacity, storageClasses);

    // El formato lo da LocationCodes.Normalize (el mismo del alta); aquí sólo se pregunta si pasa, para volverlo un conflicto y no un error.
    private static (string Text, bool Valid) Normalize(string raw)
    {
        try
        {
            return (LocationCodes.Normalize(raw, WmsErrorCodes.LocationCodeInvalid), true);
        }
        catch (WmsDomainException)
        {
            return (raw.Trim().ToUpperInvariant(), false);
        }
    }

    private static int Digits(int value) => value.ToString(CultureInfo.InvariantCulture).Length;

    private static int PaddedWidth(int maximum) => Math.Max(MinPaddedWidth, Digits(maximum));

    private static string Pad(int value, int width) => value.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

    private static long Multiply(long first, long second) =>
        first == 0 || second <= long.MaxValue / first ? first * second : long.MaxValue;

    private static long Add(long first, long second) => first > long.MaxValue - second ? long.MaxValue : first + second;

    /// <summary>
    /// La posición de cada estantería. En coordenadas del bloque <c>(u, v)</c>: la estantería <c>r</c> de un lado ocupa
    /// <c>u ∈ [r·L, (r+1)·L]</c>; el lado <c>I</c>, <c>v ∈ [0, fondo]</c>, y el <c>D</c>, <c>v ∈ [fondo + pasillo, 2·fondo + pasillo]</c>. Se gira el
    /// bloque con el pivote de un elemento (esquina mínima de la huella girada) y de ahí sale la esquina mínima de cada estantería en el edificio.
    /// </summary>
    private sealed class BlockGeometry
    {
        private readonly double _cos;
        private readonly double _sin;
        private readonly double _rackLength;
        private readonly double _depth;
        private readonly double _aisle;
        private readonly double _blockMinX;
        private readonly double _blockMinZ;
        private readonly RackBlockSpec _spec;

        public BlockGeometry(RackBlockSpec spec)
        {
            _spec = spec;
            var radians = (double)spec.RotationDeg * Math.PI / 180d;
            _cos = Math.Cos(radians);
            _sin = Math.Sin(radians);
            _rackLength = spec.BaysPerRack * (double)spec.BayWidthM;
            _depth = (double)spec.DepthM;
            _aisle = (double)spec.AisleWidthM;

            var blockWidth = spec.RacksPerSide * _rackLength;
            var blockDepth = spec.Sides == 1 ? _depth : (2 * _depth) + _aisle;
            var corners = Turned(0, 0, blockWidth, blockDepth);
            _blockMinX = corners.Min(point => point.X);
            _blockMinZ = corners.Min(point => point.Z);
        }

        public (decimal X, decimal Z) RackCorner(int side, int rackIndex)
        {
            var u0 = rackIndex * _rackLength;
            var v0 = side == 0 ? 0 : _depth + _aisle;
            var corners = Turned(u0, v0, _rackLength, _depth);
            var x = (double)_spec.OriginX + corners.Min(point => point.X) - _blockMinX;
            var z = (double)_spec.OriginZ + corners.Min(point => point.Z) - _blockMinZ;
            return (LayoutGeometry.RoundMeters((decimal)x), LayoutGeometry.RoundMeters((decimal)z));
        }

        private LayoutPoint[] Turned(double u0, double v0, double length, double depth)
        {
            LayoutPoint Turn(double u, double v) => new((u * _cos) - (v * _sin), (u * _sin) + (v * _cos));
            return [Turn(u0, v0), Turn(u0 + length, v0), Turn(u0 + length, v0 + depth), Turn(u0, v0 + depth)];
        }
    }
}
