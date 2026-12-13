namespace Modules.Payroll.Application;

// Todo es anulable para que el validador devuelva el campo y no un 400 de binding. Los enums llegan como texto: el nombre exacto
// del miembro («Biweekly»), no su etiqueta ni su número.

/// <summary>
/// <c>PUT {c}/settings</c>: reemplaza todo, salvo <c>GeneralIllnessTopUp</c>, que ausente o nulo conserva lo guardado.
/// </summary>
public sealed record PayrollSettingsRequest(
    string? TransportFrequency,
    string? TransportCapBase,
    string? OvertimeBase,
    bool? Exonerated,
    bool? DualControl,
    string? GeneralIllnessTopUp = null);

/// <summary>
/// <c>POST {c}/concepts</c> y <c>PUT {c}/concepts/{id}</c>. <c>Multiplier</c>: requerido en <c>Overtime</c> (0 &lt; m ≤ 10, ≤ 4
/// decimales) y nulo en los demás. <c>DefaultSalaryConstitutive</c>: sólo <c>Income</c>; en otro tipo debe ser nulo. En el
/// <c>PUT</c>, <c>Kind</c> es el guardado: el tipo no se cambia.
/// </summary>
/// <param name="DefaultOccasional">
/// Sólo un <c>Income</c> con <c>DefaultSalaryConstitutive</c> en falso. Ausente: falso en el <c>POST</c>; en el <c>PUT</c> conserva el
/// que había, si sigue sin constituir salario (la pantalla de antes no lo manda).
/// </param>
public sealed record ConceptRequest(
    string? Kind, string? Name, bool? DefaultSalaryConstitutive, decimal? Multiplier, bool? DefaultOccasional = null);
