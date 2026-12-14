namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del rechazo de una solicitud. El motivo es nullable para que el validador responda 422 por campo, también cuando
/// llega sin cuerpo; el empleado lo lee en su lista.
/// </summary>
public sealed record LeaveRequestRejectRequest(string? RejectionReason);

/// <summary>
/// El cuerpo, opcional, de la aprobación. BFF: <see cref="ExtensionOf"/> es la incapacidad que se prorroga, elegida entre las
/// <c>extensionCandidates</c> del detalle; sólo va, y es obligatoria, en una solicitud marcada como prórroga.
/// </summary>
public sealed record LeaveRequestApproveRequest(Guid? ExtensionOf);

/// <summary>
/// La bandeja de revisión. BFF: <see cref="Counts"/> lleva las cuatro pestañas siempre, también en cero, para que cada pestaña
/// pinte su número sin otra consulta; <see cref="Total"/> es el de la vista pedida.
/// </summary>
public sealed record LeaveRequestInboxDto(
    IReadOnlyList<LeaveRequestInboxItemDto> Items, int Total, int Page, int PageSize, LeaveRequestInboxCountsDto Counts);

/// <summary>BFF: <see cref="Cancelled"/> suma las canceladas por el empleado y las anuladas, igual que la vista.</summary>
public sealed record LeaveRequestInboxCountsDto(int Pending, int Approved, int Rejected, int Cancelled);

/// <summary>
/// Una fila de la bandeja. BFF: <see cref="EmployeeName"/> y <see cref="CompanyName"/> evitan cruzar ids con otras pantallas;
/// <see cref="ExceedsBalance"/> es la marca fijada al pedir (el saldo vivo va en el detalle); <see cref="HasAttachment"/> dibuja la
/// marca de soporte y <see cref="IsExtension"/> avisa que quien aprueba debe elegir de cuál incapacidad; <see cref="Can"/> evita
/// ofrecer lo que el backend rechaza. En una <c>CompensatedVacation</c> <see cref="CompensatedDays"/> trae los días que pide en
/// dinero (nulo en los demás tipos) y <see cref="Days"/> es 0: no ocupa días, y la fila se distingue por <see cref="Type"/>.
/// </summary>
public sealed record LeaveRequestInboxItemDto(
    Guid Id,
    string Type,
    string Status,
    Guid EmployeeId,
    string EmployeeName,
    Guid CompanyId,
    string CompanyName,
    DateOnly StartDate,
    DateOnly EndDate,
    int Days,
    decimal? CompensatedDays,
    DateTimeOffset CreatedAt,
    bool ExceedsBalance,
    bool HasAttachment,
    bool IsExtension,
    long Version,
    LeaveRequestReviewCanDto Can);

/// <summary>
/// El detalle de la revisión, y lo que responden aprobar, rechazar y anular. BFF: la pantalla no calcula nada.
/// <see cref="ReturnDate"/> es la de las vacaciones registradas o, sin ellas, la que daría hoy (nula si Hr ya no tiene al empleado
/// en esas fechas); <see cref="AvailableDays"/> es el disponible hoy en la compañía y <see cref="AvailableAfterDays"/> cómo quedaría
/// al aprobar, sólo en una pendiente (en una aprobada el disponible ya lo descuenta). Ambos nulos si la compañía ya no está en los
/// saldos del empleado. En una ausencia los tres van nulos (el saldo y el regreso son de vacaciones) y <see cref="Days"/> son días
/// calendario. <see cref="AttachmentFileName"/> es el nombre que Storage verificó, para el botón de descarga.
/// <see cref="ExtensionCandidates"/> sólo trae algo en una prórroga pendiente: quien aprueba no tiene <c>period.read</c> para listar
/// ausencias y la pantalla no conoce la regla de la cadena. En una <c>CompensatedVacation</c>: <see cref="CompensatedDays"/> son los
/// días que pide en dinero (nulo en los demás tipos), <see cref="Days"/> es 0, <see cref="ReturnDate"/> va nulo (no hay regreso: se
/// paga, no se descansa) y <see cref="AvailableAfterDays"/> resta los días compensados.
/// </summary>
public sealed record LeaveRequestDetailDto(
    Guid Id,
    string Type,
    string Status,
    Guid EmployeeId,
    string EmployeeName,
    Guid CompanyId,
    string CompanyName,
    DateOnly StartDate,
    DateOnly EndDate,
    int Days,
    decimal? CompensatedDays,
    DateTimeOffset CreatedAt,
    bool ExceedsBalance,
    bool HasAttachment,
    bool IsExtension,
    long Version,
    LeaveRequestReviewCanDto Can,
    string? AttachmentFileName,
    IReadOnlyList<LeaveRequestExtensionCandidateDto> ExtensionCandidates,
    string? Notes,
    string? RejectionReason,
    DateOnly? ReturnDate,
    decimal? AvailableDays,
    decimal? AvailableAfterDays,
    ActorDto? ReviewedBy,
    DateTimeOffset? ReviewedAt,
    ActorDto? AnnulledBy,
    DateTimeOffset? AnnulledAt);

/// <summary>Una incapacidad de la que la solicitud puede ser prórroga. BFF: la pantalla la pinta y manda su id al aprobar.</summary>
public sealed record LeaveRequestExtensionCandidateDto(Guid AbsenceId, DateOnly StartDate, DateOnly EndDate, int Days);

/// <summary>Lo que quien revisa puede hacer hoy: aprobar la propia no.</summary>
public sealed record LeaveRequestReviewCanDto(bool Approve, bool Reject, bool Annul);
