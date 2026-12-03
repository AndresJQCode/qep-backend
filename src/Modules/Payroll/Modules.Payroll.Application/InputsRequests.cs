namespace Modules.Payroll.Application;

// Capturas y recurrentes (contrato HTTP, «Requests»). Todo es anulable: el validador devuelve el campo, no un 400 de binding.

/// <summary>Una captura de horas de <c>PUT {p}/employees/{id}/inputs</c>.</summary>
public sealed record OvertimeInputRequest(Guid? ConceptId, decimal? Hours);

/// <param name="Occasional">Ausente o nulo = falso, salvo que haya marcas guardadas y ninguna línea las traiga (<see cref="SavedIncomeMarks"/>).</param>
/// <param name="AlreadyPaid">Igual que <paramref name="Occasional"/>; vale con los tres tipos de ingreso.</param>
public sealed record IncomeInputRequest(
    Guid? ConceptId, decimal? Amount, bool? SalaryConstitutive, bool? Occasional = null, bool? AlreadyPaid = null);

public sealed record DeductionInputRequest(Guid? ConceptId, decimal? Amount);

/// <summary>Reemplaza las tres listas del empleado en la quincena (≤ 20 horas, ≤ 50 ingresos, ≤ 50 deducciones).</summary>
/// <param name="Notes">
/// La observación del empleado en la quincena. Ausente o nulo conserva la guardada (D-1: la pantalla de antes no la manda); vacía o
/// sólo espacios la borra; con texto se guarda recortada (≤ 500 caracteres, sin el carácter nulo). Texto libre: nunca se audita.
/// </param>
public sealed record EmployeeInputsRequest(
    IReadOnlyList<OvertimeInputRequest>? Overtime,
    IReadOnlyList<IncomeInputRequest>? Incomes,
    IReadOnlyList<DeductionInputRequest>? Deductions,
    string? Notes = null);

/// <summary>
/// <c>POST|PUT {c}/employees/{id}/recurring-concepts</c>. <c>SalaryConstitutive</c> es requerido con un ingreso y nulo con una
/// deducción: eso depende del tipo del concepto, así que lo valida el caso de uso. <c>Cap</c> ≥ <c>Amount</c> si viene.
/// </summary>
/// <param name="Frequency">
/// El nombre exacto de un <c>RecurringFrequency</c>. Texto y no el enum, para que un valor desconocido llegue al validador y responda
/// 422 en el campo en vez de fallar al leer el cuerpo. Ausente o nulo: <c>EveryHalf</c> al crear y conserva lo guardado al editar (la
/// pantalla de antes no lo manda y reemplaza todas las condiciones).
/// </param>
public sealed record RecurringConceptRequest(
    Guid? ConceptId, string? Mode, decimal? Amount, bool? SalaryConstitutive, decimal? Cap, string? Frequency = null);
