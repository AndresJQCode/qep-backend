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

    /// <summary>
    /// La excepción de complemento (spec 2026-12-14): sólo una incapacidad común inicial admite una elección explícita; la de la
    /// inicial gobierna los días 1 y 2 de toda su cadena.
    /// </summary>
    public GeneralIllnessTopUpChoice TopUpChoice { get; private set; } = GeneralIllnessTopUpChoice.CompanyPolicy;

    /// <summary>Por qué se aparta de la compañía (máximo 200). Dato de salud: nunca a logs, auditoría ni mensajes. Nulo con <c>CompanyPolicy</c>.</summary>
    public string? TopUpReason { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Los días calendario del rango, inclusive.</summary>
    public int Days => EndDate.DayNumber - StartDate.DayNumber + 1;

    public const int MaxTopUpReasonLength = 200;

    /// <summary>Si una ausencia de ese tipo y cadena admite una excepción de complemento: una incapacidad común inicial.</summary>
    public static bool TopUpApplies(AbsenceType type, AbsenceId? extensionOf) =>
        type == AbsenceType.GeneralIllness && extensionOf is null;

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
        DateTimeOffset now,
        GeneralIllnessTopUpChoice topUpChoice = GeneralIllnessTopUpChoice.CompanyPolicy,
        string? topUpReason = null)
    {
        Ensure(startDate, endDate);
        EnsureTopUp(type, extensionOf, topUpChoice, topUpReason);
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
            TopUpChoice = topUpChoice,
            TopUpReason = topUpChoice == GeneralIllnessTopUpChoice.CompanyPolicy ? null : topUpReason,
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
        GeneralIllnessTopUpChoice topUpChoice,
        string? topUpReason,
        DateTimeOffset now)
    {
        Ensure(startDate, endDate);
        EnsureTopUp(type, extensionOf, topUpChoice, topUpReason);
        TopUpChoice = topUpChoice;
        TopUpReason = topUpChoice == GeneralIllnessTopUpChoice.CompanyPolicy ? null : topUpReason;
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

    // Igual que Ensure: el validador responde 422 por campo, esto defiende el invariante. Sin el valor en el mensaje.
    private static void EnsureTopUp(AbsenceType type, AbsenceId? extensionOf, GeneralIllnessTopUpChoice choice, string? reason)
    {
        if (choice == GeneralIllnessTopUpChoice.CompanyPolicy)
        {
            return;
        }

        if (!TopUpApplies(type, extensionOf))
        {
            throw new ArgumentException("Only an initial general illness admits a top-up choice.", nameof(choice));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("An explicit top-up choice needs a reason.", nameof(reason));
        }
    }

    // El validador de la solicitud responde 422 por campo; esto sólo defiende el invariante.
    private static void Ensure(DateOnly startDate, DateOnly endDate)
    {
        if (endDate < startDate)
        {
            throw new ArgumentException("An absence cannot end before it starts.", nameof(endDate));
        }
    }
}
