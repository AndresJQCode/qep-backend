namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del rechazo de una solicitud. El motivo es nullable para que el validador responda 422 por campo, también cuando
/// llega sin cuerpo; el empleado lo lee en su lista.
/// </summary>
public sealed record LeaveRequestRejectRequest(string? RejectionReason);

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
/// <see cref="ExceedsBalance"/> es la marca fijada al pedir (el saldo vivo va en el detalle); <see cref="HasAttachment"/> es
/// siempre <c>false</c> hasta que las solicitudes lleven soporte, y viaja ya porque la bandeja dibuja la marca;
/// <see cref="Can"/> evita ofrecer lo que el backend rechaza.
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
    DateTimeOffset CreatedAt,
    bool ExceedsBalance,
    bool HasAttachment,
    long Version,
    LeaveRequestReviewCanDto Can);

/// <summary>
/// El detalle de la revisión, y lo que responden aprobar, rechazar y anular. BFF: la pantalla no calcula nada.
/// <see cref="ReturnDate"/> es la de las vacaciones registradas o, sin ellas, la que daría hoy (nula si Hr ya no tiene al empleado
/// en esas fechas); <see cref="AvailableDays"/> es el disponible hoy en la compañía y <see cref="AvailableAfterDays"/> cómo quedaría
/// al aprobar, sólo en una pendiente (en una aprobada el disponible ya lo descuenta). Ambos nulos si la compañía ya no está en los
/// saldos del empleado.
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
    DateTimeOffset CreatedAt,
    bool ExceedsBalance,
    bool HasAttachment,
    long Version,
    LeaveRequestReviewCanDto Can,
    string? Notes,
    string? RejectionReason,
    DateOnly? ReturnDate,
    decimal? AvailableDays,
    decimal? AvailableAfterDays,
    ActorDto? ReviewedBy,
    DateTimeOffset? ReviewedAt,
    ActorDto? AnnulledBy,
    DateTimeOffset? AnnulledAt);

/// <summary>Lo que quien revisa puede hacer hoy: aprobar la propia no.</summary>
public sealed record LeaveRequestReviewCanDto(bool Approve, bool Reject, bool Annul);
