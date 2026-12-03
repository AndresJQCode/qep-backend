namespace Modules.Payroll.Domain;

/// <summary>
/// Unas vacaciones disfrutadas de un empleado en una empresa, fuera de cualquier quincena. La quincena que las paga (<c>Qep</c>) no se
/// guarda: es la que contiene <see cref="StartDate"/>, exista o no todavía. <see cref="BusinessDays"/> y <see cref="ReturnDate"/> se
/// guardan y no se recalculan: si Hr cambia después los días de descanso, lo registrado no cambia hasta que se edite.
/// </summary>
public sealed class Vacation
{
    private Vacation()
    {
    }

    public VacationId Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public VacationOrigin Origin { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public DateOnly ReturnDate { get; private set; }

    /// <summary><c>Qep</c>: calculados al guardar. <c>External</c>: los tecleados, los de Siigo; sólo se muestran.</summary>
    public int BusinessDays { get; private set; }

    /// <summary>IBC del mes anterior al inicio, tecleado. Obligatorio con <c>External</c>; con <c>Qep</c> sólo si QEP no lo tiene.</summary>
    public decimal? PreviousMonthIbc { get; private set; }

    public IReadOnlyList<ExternalVacationMonth> ExternalMonths { get; private set; } = [];

    /// <summary>
    /// <c>Compensated</c> (CST art. 189) is a payment, not a range: <see cref="StartDate"/> = <see cref="EndDate"/> =
    /// <see cref="ReturnDate"/> = the payment date, <see cref="BusinessDays"/> 0, origin <c>Qep</c>. So the reach and the locks of an
    /// enjoyed vacation serve it unchanged: it reaches the quincena of the payment and the second half of that month.
    /// </summary>
    public VacationKind Kind { get; private set; }

    /// <summary>Only with <c>Compensated</c>: the days paid in money, more than 0, up to 360 and with at most 2 decimals.</summary>
    public decimal? CompensatedDays { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Vacation Create(
        VacationId id,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        VacationOrigin origin,
        DateOnly startDate,
        DateOnly endDate,
        int businessDays,
        DateOnly returnDate,
        decimal? previousMonthIbc,
        IReadOnlyList<ExternalVacationMonth> externalMonths,
        DateTimeOffset now,
        VacationKind kind = VacationKind.Enjoyed,
        decimal? compensatedDays = null)
    {
        Ensure(origin, startDate, endDate, businessDays, returnDate, previousMonthIbc, externalMonths, kind, compensatedDays);
        return new Vacation
        {
            Id = id,
            TenantId = tenantId,
            CompanyId = companyId,
            EmployeeId = employeeId,
            Origin = origin,
            StartDate = startDate,
            EndDate = endDate,
            BusinessDays = businessDays,
            ReturnDate = returnDate,
            PreviousMonthIbc = previousMonthIbc,
            ExternalMonths = [.. externalMonths],
            Kind = kind,
            CompensatedDays = compensatedDays,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Cambiar el origen está permitido: las mismas reglas de bloqueo del handler lo cubren.</summary>
    public void Update(
        VacationOrigin origin,
        DateOnly startDate,
        DateOnly endDate,
        int businessDays,
        DateOnly returnDate,
        decimal? previousMonthIbc,
        IReadOnlyList<ExternalVacationMonth> externalMonths,
        DateTimeOffset now,
        VacationKind kind = VacationKind.Enjoyed,
        decimal? compensatedDays = null)
    {
        Ensure(origin, startDate, endDate, businessDays, returnDate, previousMonthIbc, externalMonths, kind, compensatedDays);
        Origin = origin;
        Kind = kind;
        CompensatedDays = compensatedDays;
        StartDate = startDate;
        EndDate = endDate;
        BusinessDays = businessDays;
        ReturnDate = returnDate;
        PreviousMonthIbc = previousMonthIbc;
        ExternalMonths = [.. externalMonths];
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Days paid in money: CST art. 189 lets the parties compensate up to half during the contract, all of them at its end.</summary>
    public const decimal MaxCompensatedDays = 360m;

    /// <summary>
    /// Inclusive on both ends: a range that shares even one day overlaps. A compensated vacation takes no days, so it never overlaps
    /// anything (an absence, another vacation, another payment).
    /// </summary>
    public bool Overlaps(DateOnly start, DateOnly end) => Kind == VacationKind.Enjoyed && StartDate <= end && EndDate >= start;

    /// <summary>Two vacations share a day only when both are enjoyed.</summary>
    public bool Overlaps(Vacation other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other.Kind == VacationKind.Enjoyed && Overlaps(other.StartDate, other.EndDate);
    }

    // El validador de la solicitud responde 422 por campo; esto sólo defiende los invariantes.
    private static void Ensure(
        VacationOrigin origin,
        DateOnly startDate,
        DateOnly endDate,
        int businessDays,
        DateOnly returnDate,
        decimal? previousMonthIbc,
        IReadOnlyList<ExternalVacationMonth> externalMonths,
        VacationKind kind,
        decimal? compensatedDays)
    {
        ArgumentNullException.ThrowIfNull(externalMonths);
        if (endDate < startDate)
        {
            throw new ArgumentException("A vacation cannot end before it starts.", nameof(endDate));
        }

        if (kind == VacationKind.Compensated)
        {
            EnsureCompensated(origin, startDate, endDate, businessDays, returnDate, previousMonthIbc, externalMonths, compensatedDays);
            return;
        }

        if (compensatedDays is not null)
        {
            throw new ArgumentException("Only a compensated vacation carries compensated days.", nameof(compensatedDays));
        }

        if (origin == VacationOrigin.External)
        {
            if (previousMonthIbc is null)
            {
                throw new ArgumentException("An external vacation needs the IBC of the previous month.", nameof(previousMonthIbc));
            }

            if (businessDays < 1)
            {
                throw new ArgumentException("An external vacation needs at least one business day.", nameof(businessDays));
            }
        }
        else if (externalMonths.Count > 0)
        {
            throw new ArgumentException("Only an external vacation carries typed months.", nameof(externalMonths));
        }
    }

    private static void EnsureCompensated(
        VacationOrigin origin,
        DateOnly startDate,
        DateOnly endDate,
        int businessDays,
        DateOnly returnDate,
        decimal? previousMonthIbc,
        IReadOnlyList<ExternalVacationMonth> externalMonths,
        decimal? compensatedDays)
    {
        if (origin != VacationOrigin.Qep)
        {
            throw new ArgumentException("Only a QEP quincena pays a compensated vacation.", nameof(origin));
        }

        if (endDate != startDate || returnDate != startDate || businessDays != 0)
        {
            throw new ArgumentException("A compensated vacation is a single payment day without business days.", nameof(endDate));
        }

        if (previousMonthIbc is not null || externalMonths.Count > 0)
        {
            throw new ArgumentException("A compensated vacation carries no previous IBC nor typed months.", nameof(previousMonthIbc));
        }

        if (compensatedDays is not { } days || days <= 0m || days > MaxCompensatedDays || decimal.Round(days, 2) != days)
        {
            throw new ArgumentException(
                "A compensated vacation needs more than 0 and up to 360 days, with at most 2 decimals.", nameof(compensatedDays));
        }
    }
}
