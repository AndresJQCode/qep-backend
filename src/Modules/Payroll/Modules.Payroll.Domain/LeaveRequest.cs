namespace Modules.Payroll.Domain;

/// <summary>
/// La Solicitud de un empleado (spec 2026-12-14). Vive aparte de <see cref="Vacation"/>: pedir no crea nada en nómina, sólo
/// la aprobación lo hará. <see cref="Days"/> se calcula al pedir y no se recalcula, como <c>Vacation.BusinessDays</c>.
/// </summary>
public sealed class LeaveRequest
{
    private LeaveRequest()
    {
    }

    public const int MaxNotesLength = 500;

    public LeaveRequestId Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>FK real a <c>companies.companies</c>, agregada a mano en la migración (R-19).</summary>
    public Guid CompanyId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public LeaveRequestType Type { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    /// <summary>Días hábiles en <see cref="LeaveRequestType.Vacation"/>.</summary>
    public int Days { get; private set; }

    /// <summary>Recortadas; nunca nulo-vacío (vacío se guarda como nulo).</summary>
    public string? Notes { get; private set; }

    public string? RejectionReason { get; private set; }

    /// <summary>Se fija al pedir: quien aprueba la ve aunque el saldo cambie después.</summary>
    public bool ExceedsBalance { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static LeaveRequest CreateVacation(
        LeaveRequestId id,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        DateOnly startDate,
        DateOnly endDate,
        int days,
        string? notes,
        bool exceedsBalance,
        DateTimeOffset now)
    {
        if (endDate < startDate)
        {
            throw new ArgumentException("A leave request cannot end before it starts.", nameof(endDate));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);

        var normalizedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (normalizedNotes?.Length > MaxNotesLength)
        {
            throw new ArgumentException($"The notes go up to {MaxNotesLength} characters.", nameof(notes));
        }

        return new LeaveRequest
        {
            Id = id,
            TenantId = tenantId,
            CompanyId = companyId,
            EmployeeId = employeeId,
            Type = LeaveRequestType.Vacation,
            Status = LeaveRequestStatus.Pending,
            StartDate = startDate,
            EndDate = endDate,
            Days = days,
            Notes = normalizedNotes,
            ExceedsBalance = exceedsBalance,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status != LeaveRequestStatus.Pending)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestNotPending, "Only a pending request can be cancelled.");
        }

        Status = LeaveRequestStatus.Cancelled;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Sólo una pendiente ocupa sus días; inclusivo en los dos extremos.</summary>
    public bool Overlaps(DateOnly start, DateOnly end) =>
        Status == LeaveRequestStatus.Pending && StartDate <= end && EndDate >= start;
}
