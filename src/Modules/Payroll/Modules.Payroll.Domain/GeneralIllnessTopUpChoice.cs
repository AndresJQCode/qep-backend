namespace Modules.Payroll.Domain;

/// <summary>
/// La excepción de complemento de una incapacidad común (spec 2026-12-14): reemplaza, en sus días 1 y 2, el ajuste de la compañía
/// (<see cref="GeneralIllnessTopUp"/>). Viaja por su nombre. Una elección distinta de <see cref="CompanyPolicy"/> es «explícita».
/// </summary>
public enum GeneralIllnessTopUpChoice
{
    /// <summary>Sigue lo que la compañía tenga configurado.</summary>
    CompanyPolicy,

    /// <summary>Se completan los días 1 y 2 aunque la compañía no lo haga.</summary>
    FirstTwoDays,

    /// <summary>No se completa nada aunque la compañía lo haga.</summary>
    None,
}

/// <summary>Regla pura de la elección: qué ajuste liquida de verdad.</summary>
public static class GeneralIllnessTopUpChoices
{
    public static GeneralIllnessTopUp Resolve(this GeneralIllnessTopUpChoice choice, GeneralIllnessTopUp company) => choice switch
    {
        GeneralIllnessTopUpChoice.FirstTwoDays => GeneralIllnessTopUp.FirstTwoDays,
        GeneralIllnessTopUpChoice.None => GeneralIllnessTopUp.None,
        _ => company,
    };
}
