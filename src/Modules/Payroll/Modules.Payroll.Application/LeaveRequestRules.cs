using FluentValidation;
using FluentValidation.Results;

namespace Modules.Payroll.Application;

/// <summary>Lo que las fechas de una solicitud dan para una compañía.</summary>
public sealed record LeaveRequestFacts(Guid CompanyId, int BusinessDays, DateOnly ReturnDate);

/// <summary>Las reglas de una solicitud de vacaciones que comparten el preview y el alta.</summary>
public sealed class LeaveRequestRules
{
    /// <summary>
    /// Candidatas son las compañías de los contratos que causan vacaciones (<c>Employee</c>), terminados o no. Con una sola,
    /// <paramref name="companyId"/> es opcional.
    /// </summary>
    public static Guid ResolveCompany(HrEmployeeContracts employee, Guid? companyId)
    {
        var candidates = employee.Contracts
            .Where(contract => contract.ContractType == "Employee")
            .Select(contract => contract.CompanyId)
            .Distinct()
            .ToList();

        if (candidates.Count == 0)
        {
            throw InvalidCompany("No tienes un contrato que cause vacaciones.");
        }

        if (companyId is not { } chosen)
        {
            return candidates.Count == 1
                ? candidates[0]
                : throw InvalidCompany("Tienes contrato con más de una compañía: elige una.");
        }

        return candidates.Contains(chosen) ? chosen : throw InvalidCompany("No tienes contrato con esa compañía.");
    }

    /// <summary>
    /// La marca para quien aprueba: exceder no frena la solicitud. <paramref name="pendingDays"/> son los de las otras
    /// solicitudes pendientes.
    /// </summary>
    public static bool ExceedsBalance(decimal availableDays, decimal pendingDays, int days) =>
        days > availableDays - pendingDays;

    private static ValidationException InvalidCompany(string message) =>
        new([new ValidationFailure("companyId", message)]);
}
