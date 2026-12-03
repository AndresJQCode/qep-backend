using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// D-2 (decisión del owner, 2026-12-02): la captura reemplaza la lista entera y sus líneas no traen id, así que una pantalla que no
/// conoce «ocasional» ni «ya pagado» borraría las marcas en silencio y cambiaría el IBC. Se reconoce porque <b>ninguna</b> línea trae
/// los campos nuevos; una lista vacía es un borrado explícito y pasa.
/// </summary>
public static class SavedIncomeMarks
{
    /// <summary>
    /// Va en <c>incomes</c>, sin índice: la pantalla de antes asigna una clave con índice a un campo que no dibuja y el mensaje se
    /// perdería; sin índice cae en los errores sin campo.
    /// </summary>
    public const string Field = "incomes";

    public const string Message =
        "Hay ingresos marcados como ocasionales o ya pagados y esta pantalla no los conoce. Recarga la página.";

    public static bool WouldBeLost(IEnumerable<PeriodInput> saved, Guid employeeId, IReadOnlyList<IncomeInputRequest> incomes)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(incomes);

        return incomes.Count > 0
            && incomes.All(line => line.Occasional is null && line.AlreadyPaid is null)
            && saved.Any(input => input.EmployeeId == employeeId && (input.Occasional || input.AlreadyPaid));
    }
}
