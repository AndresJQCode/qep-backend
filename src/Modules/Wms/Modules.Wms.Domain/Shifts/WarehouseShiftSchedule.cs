namespace Modules.Wms.Domain.Shifts;

/// <summary>Un turno como llega en el reemplazo del horario: sin <see cref="Id"/> es nuevo.</summary>
public sealed record ShiftDefinition(Guid? Id, string Name, TimeOnly StartsAt, TimeOnly EndsAt, IReadOnlyCollection<DayOfWeek> Days);

/// <summary>
/// Spec 2026-12-01 §4.3: el horario de turnos de una bodega (<c>wms.warehouse_shift_schedules</c>), una fila por bodega con su colección
/// de turnos. Se lee y se reemplaza <b>entero</b> (regla BFF: una colección que se edita vuelve entera y en orden). <see cref="TimeZone"/>
/// nula es la zona del tenant (§4.2). La versión protege también los turnos: todo cambio de la colección la sube una vez.
/// </summary>
public sealed class WarehouseShiftSchedule
{
    public const int MaxShifts = 10;

    private readonly List<WarehouseShift> _shifts = [];

    /// <summary>La foto de los turnos antes del último <see cref="ReleaseNames"/> que soltó algo; la consume <see cref="Replace"/>. No se
    /// persiste.</summary>
    private List<(Guid Id, string Name, TimeOnly StartsAt, TimeOnly EndsAt, short Days)>? _beforeRelease;

    private WarehouseShiftSchedule()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public string? TimeZone { get; private set; }

    public IReadOnlyList<WarehouseShift> Shifts => [.. _shifts.OrderBy(shift => shift.Position).ThenBy(shift => shift.Id)];

    public long Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Un horario que todavía no existe: vacío y en versión 0, como la lectura sin fila. Sólo se agrega a la base si el primer
    /// reemplazo cambia algo.</summary>
    public static WarehouseShiftSchedule Create(Guid tenantId, Guid warehouseId, DateTimeOffset now) =>
        new() { TenantId = tenantId, WarehouseId = warehouseId, Version = 0, UpdatedAt = now.ToUniversalTime() };

    /// <summary>
    /// Reemplaza la zona y los turnos. Devuelve <c>false</c> y no toca la versión si no cambia nada (repetir el mismo <c>PUT</c> es 200 sin
    /// subirla). Un turno con id lo conserva; uno sin id es nuevo; uno que no viene se borra. Lo que el validador ya rechaza con su campo
    /// (zona que no es IANA, más de <see cref="MaxShifts"/>, id ajeno o repetido, nombre repetido) aquí es un <see cref="ArgumentException"/>.
    /// Los solapes los frena el validador (D-2) con el mismo cálculo (<see cref="ShiftScheduleCalculator.FindOverlap"/>).
    /// </summary>
    public bool Replace(string? timeZone, IReadOnlyList<ShiftDefinition> definitions, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        string? zone = null;
        if (timeZone is not null && !ShiftTimeZones.TryNormalize(timeZone, out zone))
        {
            throw new ArgumentException("The time zone must be a valid IANA time zone.", nameof(timeZone));
        }

        Validate(definitions);

        // Si ReleaseNames ya borró o aparcó turnos, la foto «antes» es la de antes de soltarlos: sin eso, un PUT que sólo borra se ve
        // igual y no sube versión ni audita ni guarda.
        var before = _beforeRelease ?? Snapshot();
        _beforeRelease = null;
        var beforeZone = TimeZone;
        var byId = _shifts.ToDictionary(shift => shift.Id);
        var kept = new HashSet<Guid>();
        for (var position = 0; position < definitions.Count; position++)
        {
            var definition = definitions[position];
            if (definition.Id is { } id)
            {
                byId[id].Set(definition.Name, definition.StartsAt, definition.EndsAt, definition.Days, position);
                kept.Add(id);
            }
            else
            {
                var shift = WarehouseShift.Create(
                    Guid.CreateVersion7(), TenantId, WarehouseId, definition.Name, definition.StartsAt, definition.EndsAt, definition.Days, position);
                _shifts.Add(shift);
                kept.Add(shift.Id);
            }
        }

        _shifts.RemoveAll(shift => !kept.Contains(shift.Id));
        TimeZone = zone;

        if (beforeZone == TimeZone && before.SequenceEqual(Snapshot()))
        {
            return false;
        }

        Version++;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>
    /// Primer paso del reemplazo cuando el índice único por <c>lower(name)</c> podría chocar a mitad del guardado: borra los turnos que no
    /// vienen y deja con un nombre provisional los que se renombran a un nombre que hoy tiene otro turno (intercambios y cadenas). EF no
    /// conoce ese índice (es de una expresión) y no sabría ordenar los <c>UPDATE</c>; quien llama guarda este paso sin confirmar y después
    /// aplica <see cref="Replace"/>. Devuelve <c>false</c> si no hay nada que soltar.
    /// </summary>
    public bool ReleaseNames(IReadOnlyList<ShiftDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var before = Snapshot();
        var wanted = definitions.ToDictionary(definition => definition.Id ?? Guid.NewGuid(), definition => Key(definition.Name));
        var removed = _shifts.RemoveAll(shift => !wanted.ContainsKey(shift.Id));

        var parked = 0;
        foreach (var shift in _shifts)
        {
            var current = Key(shift.Name);
            if (wanted[shift.Id] != current && wanted.Any(pair => pair.Key != shift.Id && pair.Value == current))
            {
                shift.Park();
                parked++;
            }
        }

        if (removed + parked == 0)
        {
            return false;
        }

        _beforeRelease ??= before;
        return true;
    }

    private void Validate(IReadOnlyList<ShiftDefinition> definitions)
    {
        if (definitions.Count > MaxShifts)
        {
            throw new ArgumentException($"A warehouse has at most {MaxShifts} shifts.", nameof(definitions));
        }

        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (definition.Id is { } id && (!_shifts.Any(shift => shift.Id == id) || !ids.Add(id)))
            {
                throw new ArgumentException("A shift id must belong to this schedule and appear once.", nameof(definitions));
            }

            if (!names.Add(Key(definition.Name)))
            {
                throw new ArgumentException("Shift names are unique in a warehouse.", nameof(definitions));
            }
        }
    }

    private List<(Guid Id, string Name, TimeOnly StartsAt, TimeOnly EndsAt, short Days)> Snapshot() =>
        [.. Shifts.Select(shift => (shift.Id, shift.Name, shift.StartsAt, shift.EndsAt, shift.Days))];

    /// <summary>La comparación del índice <c>IX_warehouse_shifts_name</c> (<c>lower(name)</c>), sobre el nombre recortado.</summary>
    public static string Key(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant();
}
