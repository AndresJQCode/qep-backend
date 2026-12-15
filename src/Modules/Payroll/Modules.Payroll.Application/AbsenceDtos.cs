namespace Modules.Payroll.Application;

// Contrato HTTP de las ausencias (spec 2026-12-03, «Contrato HTTP»). Los enums viajan con su nombre y los opcionales siempre presentes
// como null. Los días de nómina los cuenta el backend (AbsenceCalendar): la pantalla nunca los cuenta. Type y Notes son datos de salud:
// sólo viajan en estos DTO y en la lista de ausencias de un período, y los lee quien tiene payroll.period.read.

/// <summary>
/// <c>POST</c> y <c>PUT</c> de ausencias. Todo es anulable para que el validador devuelva el campo y no un 400 de binding. El <c>PUT</c>
/// reemplaza todo: <c>Notes</c> nulo o vacío las borra.
/// </summary>
public sealed record AbsenceRequest(
    string? Type,
    DateOnly? StartDate,
    DateOnly? EndDate,
    Guid? ExtensionOf,
    decimal? PreviousMonthIbc,
    string? Notes,
    string? TopUpChoice = null,
    string? TopUpReason = null);

/// <summary><c>POST …/absences/preview</c>: el mismo cuerpo, sin escribir; <c>Notes</c> se ignora.</summary>
/// <param name="AbsenceId">
/// La ausencia guardada que el diálogo está editando; nulo al crear. El preview la quita del conjunto y pone la candidata con su
/// mismo id, así la cadena de prórrogas y el ordinal no se rompen y sus días no cuentan dos veces. La pantalla no puede saberlo sola.
/// </param>
public sealed record AbsencePreviewRequest(
    string? Type,
    DateOnly? StartDate,
    DateOnly? EndDate,
    Guid? ExtensionOf,
    decimal? PreviousMonthIbc,
    string? Notes,
    Guid? AbsenceId = null,
    string? TopUpChoice = null);

/// <param name="Days">Los días de nómina de esta ausencia en la quincena.</param>
public sealed record AbsenceQuincenaDto(DateOnly StartDate, DateOnly EndDate, int Days);

/// <param name="Payer"><c>Employer</c>, <c>Eps</c>, <c>Arl</c> o <c>PensionFund</c> (incapacidad común desde el día 181).</param>
public sealed record AbsencePaidByDto(string Payer, int Days);

/// <summary>Falso si alguna quincena que la ausencia (o una prórroga suya) alcanza está Aprobada o Cerrada: la pantalla no ofrece lo que el backend rechazaría.</summary>
public sealed record AbsenceCanDto(bool Update, bool Delete);

/// <summary>La excepción de complemento de una incapacidad común (spec 2026-12-14).</summary>
/// <param name="Choice"><c>CompanyPolicy</c>, <c>FirstTwoDays</c> o <c>None</c>.</param>
/// <param name="Reason">
/// Por qué se aparta de la compañía; nulo con <c>CompanyPolicy</c>. Dato de salud: sólo viaja aquí, nunca a auditoría, logs ni
/// «Mis solicitudes».
/// </param>
/// <param name="CompanySetting">
/// Lo que la compañía tiene configurado (<c>None</c> o <c>FirstTwoDays</c>), por nombre. Va en cada ausencia para que la pantalla
/// escriba «según la empresa: …» sin otra petición.
/// </param>
public sealed record AbsenceTopUpDto(string Choice, string? Reason, string CompanySetting);

/// <param name="Quincenas">Los días de nómina por quincena que tocan.</param>
/// <param name="PaidBy">Suma los días de nómina de toda la ausencia; vacío en <c>UnpaidLeave</c>.</param>
/// <param name="TopUp">
/// Nulo si la ausencia no admite excepción de complemento (otro tipo, o una prórroga: la elección es la de su inicial). La pantalla
/// no necesita saber que una prórroga sigue a su inicial: el nulo le dice que no ofrezca la elección.
/// </param>
public sealed record AbsenceDto(
    Guid Id,
    Guid EmployeeId,
    string Type,
    DateOnly StartDate,
    DateOnly EndDate,
    Guid? ExtensionOf,
    decimal? PreviousMonthIbc,
    string? Notes,
    IReadOnlyList<AbsenceQuincenaDto> Quincenas,
    IReadOnlyList<AbsencePaidByDto> PaidBy,
    long Version,
    AbsenceCanDto Can,
    AbsenceTopUpDto? TopUp = null);

/// <param name="FirstDayNumber">El ordinal del primer día en la cadena de prórrogas (1 si es la inicial).</param>
/// <param name="EstimatedAmount">Lo que pagarían las quincenas hoy; nulo si algún día no se liquida todavía (tipo cerrado o día 181) o faltan valores legales.</param>
/// <param name="Base">
/// La base con que se calcula la ausencia. La decide el backend (IBC liquidado en QEP del mes anterior, si no el tecleado, si no el
/// salario) y la capa con el tope de 25 SMMLV: la pantalla no puede reconstruirla. Nulo si el tipo no la usa (no se liquida desde su
/// primer día) o faltan los valores legales de la quincena en que empieza. Va sin escribir nada en la ausencia guardada.
/// </param>
/// <param name="CompanyTopUp">
/// El complemento que la compañía tiene configurado (<c>None</c> o <c>FirstTwoDays</c>), para el «según la empresa: …» del diálogo
/// aun cuando se está creando. Nulo si la ausencia no admite excepción (otro tipo, o una prórroga).
/// </param>
public sealed record AbsencePreviewDto(
    IReadOnlyList<AbsenceQuincenaDto> Quincenas,
    IReadOnlyList<AbsencePaidByDto> PaidBy,
    int FirstDayNumber,
    decimal? EstimatedAmount,
    AbsenceBaseDto? Base,
    string? CompanyTopUp = null);

/// <param name="Ibc">
/// El IBC mensual sobre <paramref name="Days"/>, ya capado con el tope de 25 SMMLV de la quincena en que empieza la ausencia.
/// </param>
/// <param name="Days">Los días cotizados de esa base: 30 si es tecleada o del salario; los del mes parcial si viene de QEP.</param>
/// <param name="Source"><c>Qep</c>, <c>Typed</c> o <c>Salary</c>.</param>
public sealed record AbsenceBaseDto(decimal Ibc, int Days, string Source);

/// <summary>Una ausencia en el detalle de un período: sin <c>notes</c>. <c>Days</c> son los de nómina en ESTA quincena.</summary>
public sealed record PeriodAbsenceDto(
    Guid EmployeeId, string FullName, string Type, DateOnly StartDate, DateOnly EndDate, int Days);
