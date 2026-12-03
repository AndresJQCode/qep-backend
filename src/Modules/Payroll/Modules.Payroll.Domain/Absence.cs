namespace Modules.Payroll.Domain;

/// <summary>
/// Una ausencia de un empleado en una empresa (incapacidad o licencia), por rango y fuera de cualquier quincena, como
/// <see cref="Vacation"/> (spec 2026-12-03). Los días de nómina por quincena no se guardan: salen de <see cref="AbsenceCalendar"/>.
/// <see cref="Type"/> y <see cref="Notes"/> son datos sensibles (salud): sólo los lee quien tiene <c>payroll.period.read</c> y
/// nunca viajan a logs, auditoría ni mensajes de error.
/// </summary>
public sealed class Absence
{
    private Absence()
    {
    }

    public AbsenceId Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public AbsenceType Type { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    /// <summary>La ausencia inmediatamente anterior de la cadena de prórrogas; nulo si ésta es la inicial.</summary>
    public AbsenceId? ExtensionOf { get; private set; }

    /// <summary>IBC del mes anterior al inicio de la cadena, tecleado; opcional.</summary>
    public decimal? PreviousMonthIbc { get; private set; }

    /// <summary>Texto libre que puede traer un diagnóstico: máximo 500 caracteres; nunca nulo-vacío (vacío se guarda como nulo).</summary>
    public string? Notes { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Los días calendario del rango, inclusive.</summary>
    public int Days => EndDate.DayNumber - StartDate.DayNumber + 1;

    public static Absence Create(
        AbsenceId id,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        AbsenceType type,
        DateOnly startDate,
        DateOnly endDate,
        AbsenceId? extensionOf,
        decimal? previousMonthIbc,
        string? notes,
        DateTimeOffset now)
    {
        Ensure(startDate, endDate);
        return new Absence
        {
            Id = id,
            TenantId = tenantId,
            CompanyId = companyId,
            EmployeeId = employeeId,
            Type = type,
            StartDate = startDate,
            EndDate = endDate,
            ExtensionOf = extensionOf,
            PreviousMonthIbc = previousMonthIbc,
            Notes = NormalizeNotes(notes),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>El <c>PUT</c> reemplaza todo: <paramref name="notes"/> nulo o vacío las borra.</summary>
    public void Update(
        AbsenceType type,
        DateOnly startDate,
        DateOnly endDate,
        AbsenceId? extensionOf,
        decimal? previousMonthIbc,
        string? notes,
        DateTimeOffset now)
    {
        Ensure(startDate, endDate);
        Type = type;
        StartDate = startDate;
        EndDate = endDate;
        ExtensionOf = extensionOf;
        PreviousMonthIbc = previousMonthIbc;
        Notes = NormalizeNotes(notes);
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Inclusive on both ends: a range that shares even one day overlaps.</summary>
    public bool Overlaps(DateOnly start, DateOnly end) => StartDate <= end && EndDate >= start;

    private static string? NormalizeNotes(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes;

    // El validador de la solicitud responde 422 por campo; esto sólo defiende el invariante.
    private static void Ensure(DateOnly startDate, DateOnly endDate)
    {
        if (endDate < startDate)
        {
            throw new ArgumentException("An absence cannot end before it starts.", nameof(endDate));
        }
    }
}
