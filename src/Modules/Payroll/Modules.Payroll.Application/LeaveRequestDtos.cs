namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del <c>POST</c> de una solicitud. No lleva empleado: la ficha sale de la membresía de quien llama.
/// <see cref="CompanyId"/> sólo es obligatorio con contrato en dos compañías. <see cref="IsExtension"/> sólo aplica a una
/// incapacidad y <see cref="FileId"/> es el Soporte de la incapacidad ya subido (nulo sin soporte). <see cref="CompensatedDays"/>
/// sólo va en <c>CompensatedVacation</c>, que no lleva fechas. Todo es nullable para que el validador responda 422 por campo.
/// </summary>
public sealed record LeaveRequestCreateRequest(
    string? Type,
    Guid? CompanyId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Notes,
    bool? IsExtension,
    Guid? FileId,
    decimal? CompensatedDays);

/// <summary>Lo que se declara para abrir la sesión de subida del Soporte de la incapacidad.</summary>
public sealed record LeaveAttachmentUploadRequest(string? FileName, string? MimeType, long? SizeBytes);

/// <summary>
/// La sesión de subida abierta. BFF: el navegador hace el <c>PUT</c> a <see cref="UploadUrl"/> con exactamente <see cref="Headers"/>
/// (van firmados) y manda <see cref="FileId"/> al pedir la Solicitud.
/// </summary>
public sealed record LeaveAttachmentUploadSessionDto(Guid FileId, string UploadUrl, IReadOnlyDictionary<string, string> Headers);

/// <summary>La URL firmada (5 minutos) para descargar el Soporte de la incapacidad.</summary>
public sealed record LeaveAttachmentDownloadDto(string Url);

/// <summary>El mismo cuerpo que el alta, sin <c>notes</c>: el preview no las lee.</summary>
public sealed record LeaveRequestPreviewRequest(string? Type, Guid? CompanyId, DateOnly? StartDate, DateOnly? EndDate);

/// <summary>
/// Una solicitud en la lista de Mis solicitudes. BFF: la fila se pinta sin calcular nada. <see cref="Days"/> son días hábiles en
/// <c>Vacation</c> y calendario en una ausencia; <see cref="CompanyName"/> evita que quien tiene dos compañías busque el nombre en
/// los saldos; <see cref="HasAttachment"/> dibuja «Soporte» en la lista y <see cref="AttachmentFileName"/> es el nombre que Storage
/// verificó, para el botón de descarga (nulo sin soporte); <see cref="ExceedsBalance"/> es la marca fijada al pedir, la misma que
/// ve quien aprueba; <see cref="Can"/> evita ofrecer lo que el backend rechaza. Una <c>CompensatedVacation</c> (la lista la
/// distingue por <see cref="Type"/>) lleva <see cref="CompensatedDays"/> (nulo en los demás tipos), <see cref="Days"/> 0 porque no
/// ocupa días, y como fechas el día en que se pidió: la fila no calcula nada ni cruza tipos.
/// </summary>
public sealed record LeaveRequestDto(
    Guid Id,
    string Type,
    string Status,
    Guid CompanyId,
    string CompanyName,
    DateOnly StartDate,
    DateOnly EndDate,
    int Days,
    decimal? CompensatedDays,
    string? Notes,
    string? RejectionReason,
    bool HasAttachment,
    string? AttachmentFileName,
    bool IsExtension,
    bool ExceedsBalance,
    DateTimeOffset CreatedAt,
    long Version,
    LeaveRequestCanDto Can);

/// <summary>Lo que quien llama puede hacer con la solicitud hoy.</summary>
public sealed record LeaveRequestCanDto(bool Cancel);

/// <summary>
/// El preview de una solicitud. BFF: la pantalla dice «5 días hábiles, regresa el 21» sin contar; <see cref="CompanyId"/> es la
/// compañía que quedó cuando el cuerpo no la trae; <see cref="AvailableDays"/>, <see cref="PendingDays"/> y
/// <see cref="ExceedsBalance"/> arman el aviso «pides más días de los que tienes».
/// </summary>
public sealed record LeaveRequestPreviewDto(
    Guid CompanyId,
    int BusinessDays,
    DateOnly ReturnDate,
    decimal AvailableDays,
    decimal PendingDays,
    bool ExceedsBalance);
