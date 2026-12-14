using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Lo que las fechas de una solicitud dan para una compañía.</summary>
public sealed record LeaveRequestFacts(Guid CompanyId, int BusinessDays, DateOnly ReturnDate);

/// <summary>Las reglas de una Solicitud que comparten el preview y el alta.</summary>
public sealed class LeaveRequestRules(
    VacationRules vacationRules,
    AbsenceRules absenceRules,
    IVacationRepository vacations,
    IAbsenceRepository absences,
    ILeaveRequestRepository requests)
{
    /// <summary>
    /// En orden: la compañía, que no empiece antes de hoy, y las fechas como unas vacaciones <c>Qep</c> disfrutadas. Una solicitud
    /// es una petición previa: registrar unas vacaciones pasadas sigue siendo de RRHH.
    /// </summary>
    public async Task<LeaveRequestFacts> CheckVacationAsync(
        Guid tenantId,
        HrEmployeeContracts employee,
        Guid? companyId,
        DateOnly start,
        DateOnly end,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var chosen = ResolveCompany(employee, companyId);
        if (start < today)
        {
            throw new ValidationException(
                [new ValidationFailure("startDate", "Las vacaciones no pueden empezar antes de hoy.")]);
        }

        var facts = await vacationRules.CheckRequestAsync(
            tenantId, chosen, employee.EmployeeId, start, end, cancellationToken);
        return new LeaveRequestFacts(chosen, facts.ComputedBusinessDays, facts.ReturnDate);
    }

    /// <summary>
    /// Una incapacidad o una licencia: la compañía y las reglas del registro directo de una ausencia. No pide que empiece hoy o
    /// después: una incapacidad se reporta cuando ya empezó.
    /// </summary>
    public async Task<Guid> CheckAbsenceAsync(
        Guid tenantId,
        HrEmployeeContracts employee,
        Guid? companyId,
        DateOnly start,
        DateOnly end,
        CancellationToken cancellationToken)
    {
        var chosen = ResolveCompany(employee, companyId, "No tienes un contrato laboral para reportar una ausencia.");
        await absenceRules.CheckAsync(tenantId, chosen, employee.EmployeeId, start, end, cancellationToken);
        return chosen;
    }

    /// <summary>
    /// Unas vacaciones compensadas: la compañía de un contrato <c>Employee</c> y las reglas de fecha de un pago en <paramref name="today"/>.
    /// No ocupa días: no pasa por <see cref="EnsureFreeDaysAsync"/>.
    /// </summary>
    public async Task<Guid> CheckCompensationAsync(
        Guid tenantId, HrEmployeeContracts employee, Guid? companyId, DateOnly today, CancellationToken cancellationToken)
    {
        var chosen = ResolveCompany(employee, companyId);
        await vacationRules.CheckCompensationRequestAsync(tenantId, chosen, employee.EmployeeId, today, cancellationToken);
        return chosen;
    }

    /// <summary>
    /// 409 si los días se cruzan con vacaciones o ausencias de la compañía, o con otra solicitud pendiente del empleado, con el
    /// código del tipo que se pide. Sólo lo usa el alta; la base lo respalda ante dos <c>POST</c> a la vez
    /// (<c>EX_leave_requests_no_overlap</c>).
    /// </summary>
    public async Task EnsureFreeDaysAsync(
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        LeaveRequestType type,
        DateOnly start,
        DateOnly end,
        CancellationToken cancellationToken)
    {
        var taken = await vacations.ListByEmployeeAsync(tenantId, companyId, employeeId, cancellationToken);
        var absent = await absences.ListByEmployeeAsync(tenantId, companyId, employeeId, cancellationToken);
        var isAbsence = LeaveRequestTypes.IsAbsence(type);
        if (isAbsence)
        {
            AbsenceWrites.EnsureNoOverlap(absent, taken, ignored: null, start, end);
        }
        else
        {
            VacationWrites.EnsureNoOverlap(taken, absent, ignored: null, start, end, VacationKind.Enjoyed);
        }

        EnsureNoPendingOverlap(
            await requests.ListByEmployeeAsync(tenantId, employeeId, cancellationToken), companyId, start, end,
            isAbsence ? PayrollErrorCodes.AbsenceOverlap : PayrollErrorCodes.VacationOverlap);
    }

    /// <summary>Sólo las pendientes ocupan sus días, y cada compañía es un empleador distinto.</summary>
    public static void EnsureNoPendingOverlap(
        IReadOnlyList<LeaveRequest> requests, Guid companyId, DateOnly start, DateOnly end, string overlapCode) =>
        PayrollConflicts.Run(() =>
        {
            if (requests.Any(request => request.CompanyId == companyId && request.Overlaps(start, end)))
            {
                throw new PayrollDomainException(overlapCode, "Ya tienes una solicitud pendiente que se cruza con esas fechas.");
            }
        });

    /// <summary>
    /// Candidatas son las compañías de los contratos que causan vacaciones (<c>Employee</c>), terminados o no. Con una sola,
    /// <paramref name="companyId"/> es opcional.
    /// </summary>
    public static Guid ResolveCompany(
        HrEmployeeContracts employee,
        Guid? companyId,
        string noContractMessage = "No tienes un contrato que cause vacaciones.")
    {
        var candidates = employee.Contracts
            .Where(contract => contract.ContractType == "Employee")
            .Select(contract => contract.CompanyId)
            .Distinct()
            .ToList();

        if (candidates.Count == 0)
        {
            throw InvalidCompany(noContractMessage);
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
