namespace Modules.Wms.Domain.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.3: un turno del horario de una bodega (<c>wms.warehouse_shifts</c>). <see cref="Id"/> es estable entre ediciones:
/// el turno del operario lo copia sin FK. <see cref="CrossesMidnight"/> se deriva de las horas y no se guarda (no puede contradecirlas).
/// <see cref="Days"/> son los días en que <b>empieza</b> (decisión 3): «Noche, lunes a viernes» corre de lunes 22:00 a sábado 06:00.
/// </summary>
public sealed class WarehouseShift
{
    public const int NameMaxLength = 60;

    private WarehouseShift()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Hora local de la bodega, en minutos (sin segundos: <c>CK_warehouse_shifts_hours</c>).</summary>
    public TimeOnly StartsAt { get; private set; }

    public TimeOnly EndsAt { get; private set; }

    /// <summary>Máscara de <see cref="ShiftDays"/>.</summary>
    public short Days { get; private set; }

    /// <summary>El orden en que se guardó: la lista vuelve en ese orden.</summary>
    public short Position { get; private set; }

    public bool CrossesMidnight => EndsAt < StartsAt;

    public IReadOnlyList<DayOfWeek> DaysOfWeek => ShiftDays.FromMask(Days);

    public static WarehouseShift Create(
        Guid id, Guid tenantId, Guid warehouseId, string name, TimeOnly startsAt, TimeOnly endsAt, IEnumerable<DayOfWeek> days, int position)
    {
        var shift = new WarehouseShift { Id = id, TenantId = tenantId, WarehouseId = warehouseId };
        shift.Set(name, startsAt, endsAt, days, position);
        return shift;
    }

    /// <summary>Lo que el validador de la petición ya rechaza con su campo (nombre vacío o largo, horas iguales o con segundos, sin días)
    /// aquí es un <see cref="ArgumentException"/>.</summary>
    internal void Set(string name, TimeOnly startsAt, TimeOnly endsAt, IEnumerable<DayOfWeek> days, int position)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException("The shift name must have between 1 and 60 characters.", nameof(name));
        }

        if (startsAt == endsAt || startsAt.Second != 0 || startsAt.Millisecond != 0 || endsAt.Second != 0 || endsAt.Millisecond != 0)
        {
            throw new ArgumentException("A shift starts and ends at different whole minutes.", nameof(endsAt));
        }

        var mask = ShiftDays.ToMask(days);
        if (mask is < 1 or > ShiftDays.AllDays)
        {
            throw new ArgumentException("A shift runs on at least one day.", nameof(days));
        }

        Name = trimmed;
        StartsAt = startsAt;
        EndsAt = endsAt;
        Days = mask;
        Position = checked((short)position);
    }

    /// <summary>Un nombre provisional y único (<c>~</c> + id) mientras se guarda un reemplazo que intercambia nombres: el índice único por
    /// <c>lower(name)</c> no lo conoce EF y no sabría ordenar los <c>UPDATE</c> (ver <see cref="WarehouseShiftSchedule.ReleaseNames"/>).</summary>
    internal void Park() => Name = "~" + Id.ToString("N");
}
