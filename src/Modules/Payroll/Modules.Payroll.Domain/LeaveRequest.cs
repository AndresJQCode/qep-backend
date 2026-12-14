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

    public const int MaxRejectionReasonLength = 500;

    /// <summary>El tope de Storage para el nombre de un archivo.</summary>
    public const int MaxAttachmentFileNameLength = 260;

    private const string AttachmentRequiredMessage = "Adjunta el soporte para enviar el reporte.";

    private const string CompensationExceedsCompensableMessage = "Puedes compensar hasta la mitad de tus días disponibles, sin pasar de lo que te queda tras las vacaciones que ya pediste.";

    public LeaveRequestId Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>FK real a <c>companies.companies</c>, agregada a mano en la migración (R-19).</summary>
    public Guid CompanyId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public LeaveRequestType Type { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    /// <summary>
    /// Días hábiles en <see cref="LeaveRequestType.Vacation"/>; calendario en una ausencia; 0 en una compensada, que no ocupa días.
    /// </summary>
    public int Days { get; private set; }

    /// <summary>Días que se pagan en dinero; sólo en <see cref="LeaveRequestType.CompensatedVacation"/>.</summary>
    public decimal? CompensatedDays { get; private set; }

    /// <summary>La marca el empleado; sólo en los tipos que <see cref="LeaveRequestTypes.CanBeExtension"/>.</summary>
    public bool IsExtension { get; private set; }

    /// <summary>El Soporte de la incapacidad: id y nombre, los dos nulos o los dos puestos.</summary>
    public Guid? AttachmentFileId { get; private set; }

    public string? AttachmentFileName { get; private set; }

    /// <summary>Recortadas; nunca nulo-vacío (vacío se guarda como nulo).</summary>
    public string? Notes { get; private set; }

    public string? RejectionReason { get; private set; }

    /// <summary>Se fija al pedir: quien aprueba la ve aunque el saldo cambie después.</summary>
    public bool ExceedsBalance { get; private set; }

    /// <summary>La <see cref="Vacation"/> que creó la aprobación; nula si no está aprobada o si RRHH la borró después.</summary>
    public VacationId? VacationId { get; private set; }

    /// <summary>La <see cref="Absence"/> que creó la aprobación; nula si no está aprobada o si RRHH la borró después.</summary>
    public AbsenceId? AbsenceId { get; private set; }

    /// <summary>Quién aprobó o rechazó y cuándo; se conservan al anular.</summary>
    public Guid? ReviewedBy { get; private set; }

    public string? ReviewedByName { get; private set; }

    public DateTimeOffset? ReviewedAt { get; private set; }

    public Guid? AnnulledBy { get; private set; }

    public string? AnnulledByName { get; private set; }

    public DateTimeOffset? AnnulledAt { get; private set; }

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

        var normalizedNotes = NormalizeNotes(notes);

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

    /// <summary>
    /// Una incapacidad o una licencia. No tiene saldo, así que nunca lo excede; los días son calendario, como los de
    /// <see cref="Absence.Days"/>.
    /// </summary>
    public static LeaveRequest CreateAbsence(
        LeaveRequestId id,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        LeaveRequestType type,
        DateOnly startDate,
        DateOnly endDate,
        bool isExtension,
        LeaveAttachment? attachment,
        string? notes,
        DateTimeOffset now)
    {
        if (!LeaveRequestTypes.IsAbsence(type))
        {
            throw new ArgumentException("A vacation is not created as an absence request.", nameof(type));
        }

        if (endDate < startDate)
        {
            throw new ArgumentException("A leave request cannot end before it starts.", nameof(endDate));
        }

        if (isExtension && !LeaveRequestTypes.CanBeExtension(type))
        {
            throw new ArgumentException("Only an illness can be an extension.", nameof(isExtension));
        }

        EnsureAttachment(type, attachment is not null);

        return new LeaveRequest
        {
            Id = id,
            TenantId = tenantId,
            CompanyId = companyId,
            EmployeeId = employeeId,
            Type = type,
            Status = LeaveRequestStatus.Pending,
            StartDate = startDate,
            EndDate = endDate,
            Days = endDate.DayNumber - startDate.DayNumber + 1,
            IsExtension = isExtension,
            AttachmentFileId = attachment?.FileId,
            AttachmentFileName = attachment?.FileName,
            Notes = NormalizeNotes(notes),
            ExceedsBalance = false,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Lo que todavía se puede pedir en dinero (CST art. 189): la mitad del disponible menos las compensadas pendientes, sin
    /// pasar de lo que queda tras las disfrutadas y compensadas pendientes (una compensada no lleva el saldo bajo cero; unas
    /// vacaciones pedidas después sí pueden, y salen con <c>ExceedsBalance</c>);
    /// truncado a 2 decimales y nunca negativo. El tope legal es la mitad del disponible, no de lo que queda tras las
    /// disfrutadas: por eso es un mínimo. Es el mismo número que compara <see cref="CreateCompensation"/>.
    /// </summary>
    public static decimal CompensableDays(decimal availableDays, decimal pendingEnjoyedDays, decimal pendingCompensatedDays) =>
        Math.Max(
            0m,
            decimal.Round(
                Math.Min(
                    decimal.Round(availableDays / 2m, 2, MidpointRounding.ToZero) - pendingCompensatedDays,
                    availableDays - pendingEnjoyedDays - pendingCompensatedDays),
                2,
                MidpointRounding.ToZero));

    /// <summary>
    /// Vacaciones pagadas en dinero. No ocupan días: las dos fechas son el día en que se pidieron y la fecha de pago la fija la
    /// aprobación. La mitad nunca excede el disponible.
    /// </summary>
    public static LeaveRequest CreateCompensation(
        LeaveRequestId id,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        DateOnly requestedOn,
        decimal compensatedDays,
        decimal compensableDays,
        string? notes,
        DateTimeOffset now)
    {
        if (compensatedDays <= 0m
            || compensatedDays > Vacation.MaxCompensatedDays
            || decimal.Round(compensatedDays, 2) != compensatedDays)
        {
            throw new ArgumentException(
                $"The compensated days go from above 0 to {Vacation.MaxCompensatedDays} with up to 2 decimals.",
                nameof(compensatedDays));
        }

        if (compensatedDays > compensableDays)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestCompensationExceedsHalf,
                CompensationExceedsCompensableMessage,
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["compensatedDays"] = [CompensationExceedsCompensableMessage],
                });
        }

        return new LeaveRequest
        {
            Id = id,
            TenantId = tenantId,
            CompanyId = companyId,
            EmployeeId = employeeId,
            Type = LeaveRequestType.CompensatedVacation,
            Status = LeaveRequestStatus.Pending,
            StartDate = requestedOn,
            EndDate = requestedOn,
            Days = 0,
            CompensatedDays = compensatedDays,
            Notes = NormalizeNotes(notes),
            ExceedsBalance = false,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Incapacidades, maternidad y paternidad no se piden sin Soporte. El mensaje no nombra el tipo: es un dato de salud.
    /// </summary>
    public static void EnsureAttachment(LeaveRequestType type, bool hasAttachment)
    {
        if (LeaveRequestTypes.RequiresAttachment(type) && !hasAttachment)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestAttachmentRequired,
                AttachmentRequiredMessage,
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["fileId"] = [AttachmentRequiredMessage] });
        }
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

    /// <summary>
    /// Al aprobar una compensada se vuelve a mirar el tope de la mitad (art. 189 CST) con el disponible de ese momento, que sólo
    /// cuenta lo aprobado: unas disfrutadas aprobadas entre tanto pudieron dejar el saldo sin lo causado. Usa la misma
    /// <see cref="CompensableDays"/> y no resta pendientes. No cambia nada: el 422 deja la solicitud pendiente.
    /// </summary>
    public void EnsureCompensableOnApproval(decimal availableDays)
    {
        var compensable = CompensableDays(availableDays, 0m, 0m);
        if (CompensatedDays > compensable)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestCompensationExceedsHalf,
                string.Create(
                    System.Globalization.CultureInfo.GetCultureInfo("es-CO"),
                    $"El saldo ya no alcanza para pagar estos días: hoy se puede compensar hasta {compensable:0.##} días."));
        }
    }

    /// <summary>La regla que también decide <c>can.approve</c>: pendiente y no es la propia.</summary>
    public bool CanBeApprovedBy(Guid? reviewerEmployeeId) =>
        Status == LeaveRequestStatus.Pending && reviewerEmployeeId != EmployeeId;

    public void Approve(VacationId vacationId, PayrollActor reviewer, Guid? reviewerEmployeeId, DateTimeOffset now)
    {
        if (LeaveRequestTypes.IsAbsence(Type))
        {
            throw new InvalidOperationException("Only a vacation request is approved with a vacation.");
        }

        EnsureApprovableBy(reviewerEmployeeId);
        VacationId = vacationId;
        Review(LeaveRequestStatus.Approved, reviewer, now);
    }

    public void ApproveAbsence(
        AbsenceId absenceId, PayrollActor reviewer, Guid? reviewerEmployeeId, DateTimeOffset now)
    {
        if (!LeaveRequestTypes.IsAbsence(Type))
        {
            throw new InvalidOperationException("A vacation request is not approved with an absence.");
        }

        EnsureApprovableBy(reviewerEmployeeId);
        AbsenceId = absenceId;
        Review(LeaveRequestStatus.Approved, reviewer, now);
    }

    public void Reject(string reason, PayrollActor reviewer, DateTimeOffset now)
    {
        EnsurePending("rejected");

        var trimmed = reason.Trim();
        if (trimmed.Length is 0 or > MaxRejectionReasonLength)
        {
            throw new ArgumentException(
                $"The rejection reason is required and goes up to {MaxRejectionReasonLength} characters.", nameof(reason));
        }

        RejectionReason = trimmed;
        Review(LeaveRequestStatus.Rejected, reviewer, now);
    }

    public void Annul(PayrollActor annuller, DateTimeOffset now)
    {
        if (Status != LeaveRequestStatus.Approved)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestNotApproved, "Only an approved request can be annulled.");
        }

        Status = LeaveRequestStatus.Annulled;
        VacationId = null;
        AbsenceId = null;
        AnnulledBy = annuller.SubjectId;
        AnnulledByName = annuller.DisplayName;
        AnnulledAt = now;
        Version++;
        UpdatedAt = now;
    }

    private static string? NormalizeNotes(string? notes)
    {
        var normalized = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (normalized?.Length > MaxNotesLength)
        {
            throw new ArgumentException($"The notes go up to {MaxNotesLength} characters.", nameof(notes));
        }

        return normalized;
    }

    /// <summary>
    /// Pendiente y no es la propia, o lanza. <c>Approve</c> y <c>ApproveAbsence</c> lo llaman; el caso de uso también lo llama antes
    /// de tomar el candado y leer el saldo, para que el 422 de estado o de autoaprobación gane sobre el del tope.
    /// </summary>
    public void EnsureApprovableBy(Guid? reviewerEmployeeId)
    {
        EnsurePending("approved");
        if (!CanBeApprovedBy(reviewerEmployeeId))
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestSelfApproval, "Nobody can approve their own request.");
        }
    }

    private void EnsurePending(string action)
    {
        if (Status != LeaveRequestStatus.Pending)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.RequestNotPending, $"Only a pending request can be {action}.");
        }
    }

    private void Review(LeaveRequestStatus status, PayrollActor reviewer, DateTimeOffset now)
    {
        Status = status;
        ReviewedBy = reviewer.SubjectId;
        ReviewedByName = reviewer.DisplayName;
        ReviewedAt = now;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Sólo una pendiente ocupa sus días; inclusivo en los dos extremos. Una compensada no ocupa ninguno.</summary>
    public bool Overlaps(DateOnly start, DateOnly end) =>
        Status == LeaveRequestStatus.Pending && !LeaveRequestTypes.IsCompensation(Type)
        && StartDate <= end && EndDate >= start;
}
