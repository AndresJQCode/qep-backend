namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del <c>PUT</c> del saldo inicial. <see cref="CompanyId"/> va en el cuerpo (no en la ruta) porque el saldo es por
/// compañía y la ruta es del empleado. Todo es nullable para que el validador responda 422 por campo.
/// </summary>
public sealed record VacationBalanceRequest(Guid? CompanyId, decimal? InitialDays, DateOnly? AsOfDate);

/// <summary>
/// El saldo de vacaciones en una compañía. BFF: la ficha y Mis solicitudes pintan estas cifras sin calcular nada.
/// <see cref="AccruedDays"/> y <see cref="TakenDays"/> van para que el total cierre; <see cref="CalculatedOn"/> es el día del
/// «disponible hoy». <see cref="InitialDays"/> y <see cref="AsOfDate"/> son nulos y <see cref="Version"/> es 0 si nunca se cargó el
/// saldo inicial (el primer <c>PUT</c> va con <c>If-Match: "0"</c>). <see cref="PendingDays"/> suma los días de las solicitudes
/// <c>Pending</c> de esa compañía (los hábiles de las vacaciones y los días compensados de las compensadas, que también gastarán
/// saldo al aprobarse) y no se resta del disponible. <see cref="CompensableDays"/> es lo que todavía se puede pedir en dinero (art.
/// 189 CST: hasta la mitad del disponible, menos lo ya pedido en compensadas pendientes y sin pasar de lo que queda tras las
/// vacaciones disfrutadas pendientes, para que una compensada no lleve el saldo bajo cero): el diálogo dibuja «puedes compensar hasta
/// N» sin conocer la regla ni sumar pendientes, y es el mismo número que compara el alta.
/// </summary>
public sealed record VacationBalanceDto(
    Guid CompanyId,
    string CompanyName,
    decimal? InitialDays,
    DateOnly? AsOfDate,
    decimal AccruedDays,
    decimal TakenDays,
    decimal AvailableDays,
    decimal PendingDays,
    decimal CompensableDays,
    decimal EnjoyedThisYearDays,
    DateOnly CalculatedOn,
    long Version);

/// <summary>La colección entera, una entrada por compañía: el formulario del saldo la repinta tal cual tras el <c>PUT</c>.</summary>
public sealed record EmployeeVacationBalanceDto(Guid EmployeeId, IReadOnlyList<VacationBalanceDto> Balances);

/// <summary>
/// Mis solicitudes. BFF: saldo y lista viajan juntos, y las escrituras responden este mismo objeto entero, para que la pantalla
/// repinte los dos (con los pendientes nuevos) con una sola respuesta. <see cref="Requests"/> son las de todas sus compañías, por
/// fecha de inicio descendente y sin paginar: son las de una sola persona.
/// </summary>
public sealed record MyRequestsDto(
    Guid EmployeeId, IReadOnlyList<VacationBalanceDto> Balances, IReadOnlyList<LeaveRequestDto> Requests);
