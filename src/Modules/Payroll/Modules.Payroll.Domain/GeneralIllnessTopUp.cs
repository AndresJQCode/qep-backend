namespace Modules.Payroll.Domain;

/// <summary>Lo que la empresa completa por encima del auxilio legal de incapacidad común (spec 2026-12-13). Viaja por su nombre.</summary>
public enum GeneralIllnessTopUp
{
    None,

    /// <summary>Los días 1 y 2 de la cadena se completan hasta el salario vigente ÷ 30.</summary>
    FirstTwoDays,
}
