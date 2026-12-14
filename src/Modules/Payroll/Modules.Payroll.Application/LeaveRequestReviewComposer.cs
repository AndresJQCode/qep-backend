using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <summary>Arma lo que ve quien revisa las solicitudes. Lo comparten las lecturas y las escrituras.</summary>
public sealed class LeaveRequestReviewComposer(
    IPayrollHrDirectory hr,
    PayrollCompanies companies,
    VacationRules rules,
    IVacationRepository vacations,
    VacationBalanceComposer balanceComposer,
    IAbsenceRepository absences,
    ITenantClock tenantClock)
{
    /// <param name="callerEmployeeId">La ficha de quien llama, nula sin ficha: decide <c>can.approve</c>.</param>
    public async Task<LeaveRequestDetailDto> DetailAsync(
        Guid tenantId, LeaveRequest request, Guid? callerEmployeeId, CancellationToken cancellationToken)
    {
        var item = (await ItemsAsync(tenantId, [request], callerEmployeeId, cancellationToken))[0];

        // El saldo y el día de regreso son de vacaciones: una ausencia no los lleva.
        // Una compensada tiene el saldo pero no regreso: se paga, no se descansa.
        var isAbsence = LeaveRequestTypes.IsAbsence(request.Type);
        var available = isAbsence ? null : await AvailableDaysAsync(tenantId, request, cancellationToken);
        var returnDate = isAbsence || LeaveRequestTypes.IsCompensation(request.Type)
            ? null
            : await ReturnDateAsync(tenantId, request, cancellationToken);
        return new LeaveRequestDetailDto(
            item.Id,
            item.Type,
            item.Status,
            item.EmployeeId,
            item.EmployeeName,
            item.CompanyId,
            item.CompanyName,
            item.StartDate,
            item.EndDate,
            item.Days,
            item.CompensatedDays,
            item.CreatedAt,
            item.ExceedsBalance,
            item.HasAttachment,
            item.IsExtension,
            item.Version,
            item.Can,
            request.AttachmentFileName,
            await ExtensionCandidatesAsync(tenantId, request, cancellationToken),
            request.Notes,
            request.RejectionReason,
            returnDate,
            available,
            request.Status == LeaveRequestStatus.Pending ? available - (request.CompensatedDays ?? request.Days) : null,
            ActorOf(request.ReviewedBy, request.ReviewedByName),
            request.ReviewedAt,
            ActorOf(request.AnnulledBy, request.AnnulledByName),
            request.AnnulledAt);
    }

    /// <param name="callerEmployeeId">La ficha de quien llama, nula sin ficha: decide <c>can.approve</c>.</param>
    public async Task<IReadOnlyList<LeaveRequestInboxItemDto>> ItemsAsync(
        Guid tenantId, IReadOnlyList<LeaveRequest> requests, Guid? callerEmployeeId, CancellationToken cancellationToken)
    {
        var names = await EmployeeNamesAsync(tenantId, requests.Select(request => request.EmployeeId), cancellationToken);
        var companyNames = new Dictionary<Guid, string>();
        var items = new List<LeaveRequestInboxItemDto>(requests.Count);
        foreach (var request in requests)
        {
            if (!companyNames.TryGetValue(request.CompanyId, out var companyName))
            {
                companyName = (await companies.RequireAsync(tenantId, request.CompanyId, cancellationToken)).Name;
                companyNames[request.CompanyId] = companyName;
            }

            items.Add(new LeaveRequestInboxItemDto(
                request.Id.Value,
                request.Type.ToString(),
                request.Status.ToString(),
                request.EmployeeId,
                names.GetValueOrDefault(request.EmployeeId, PeriodActors.NoName),
                request.CompanyId,
                companyName,
                request.StartDate,
                request.EndDate,
                request.Days,
                request.CompensatedDays,
                request.CreatedAt,
                request.ExceedsBalance,
                HasAttachment: request.AttachmentFileId is not null,
                request.IsExtension,
                request.Version,
                CanOf(request, callerEmployeeId)));
        }

        return items;
    }

    public static LeaveRequestInboxCountsDto CountsOf(IReadOnlyDictionary<LeaveRequestStatus, int> counts) =>
        new(
            counts.GetValueOrDefault(LeaveRequestStatus.Pending),
            counts.GetValueOrDefault(LeaveRequestStatus.Approved),
            counts.GetValueOrDefault(LeaveRequestStatus.Rejected),
            counts.GetValueOrDefault(LeaveRequestStatus.Cancelled) + counts.GetValueOrDefault(LeaveRequestStatus.Annulled));

    // Sólo en una prórroga pendiente: las ausencias del empleado en la compañía que la cadena admite como anterior y que ninguna otra
    // prorroga ya, la más reciente primero (el orden del repositorio).
    private async Task<IReadOnlyList<LeaveRequestExtensionCandidateDto>> ExtensionCandidatesAsync(
        Guid tenantId, LeaveRequest request, CancellationToken cancellationToken)
    {
        if (request.Status != LeaveRequestStatus.Pending || !request.IsExtension)
        {
            return [];
        }

        var registered = await absences.ListByEmployeeAsync(tenantId, request.CompanyId, request.EmployeeId, cancellationToken);
        var type = LeaveRequestTypes.AbsenceTypeOf(request.Type);
        return registered
            .Where(candidate => AbsenceChain.ExtensionProblem(type, request.StartDate, candidate) is null
                && registered.All(other => other.ExtensionOf != candidate.Id))
            .Select(candidate => new LeaveRequestExtensionCandidateDto(
                candidate.Id.Value, candidate.StartDate, candidate.EndDate, candidate.Days))
            .ToList();
    }

    private async Task<DateOnly?> ReturnDateAsync(Guid tenantId, LeaveRequest request, CancellationToken cancellationToken)
    {
        if (request.VacationId is { } vacationId
            && await vacations.FindAsync(tenantId, vacationId, cancellationToken) is { } vacation)
        {
            return vacation.ReturnDate;
        }

        return await rules.ProjectReturnDateAsync(
            tenantId, request.CompanyId, request.EmployeeId, request.StartDate, request.EndDate, cancellationToken);
    }

    private async Task<decimal?> AvailableDaysAsync(Guid tenantId, LeaveRequest request, CancellationToken cancellationToken)
    {
        if (await hr.FindEmployeeContractsAsync(tenantId, request.EmployeeId, cancellationToken) is not { } employee)
        {
            return null;
        }

        var today = (await tenantClock.GetAsync(tenantId, cancellationToken)).Today;
        var balances = await balanceComposer.ComposeAsync(tenantId, employee, today, cancellationToken);
        return balances.SingleOrDefault(balance => balance.CompanyId == request.CompanyId)?.AvailableDays;
    }

    private static ActorDto? ActorOf(Guid? subjectId, string? name) =>
        subjectId is { } id ? new ActorDto(id, name ?? PeriodActors.NoName) : null;

    private static LeaveRequestReviewCanDto CanOf(LeaveRequest request, Guid? callerEmployeeId) =>
        new(
            request.CanBeApprovedBy(callerEmployeeId),
            request.Status == LeaveRequestStatus.Pending,
            request.Status == LeaveRequestStatus.Approved);

    private async Task<Dictionary<Guid, string>> EmployeeNamesAsync(
        Guid tenantId, IEnumerable<Guid> employeeIds, CancellationToken cancellationToken) =>
        (await hr.ListEmployeeNamesAsync(tenantId, employeeIds.Distinct().ToList(), cancellationToken))
            .ToDictionary(name => name.EmployeeId, name => $"{name.FirstName} {name.LastName}".Trim());
}
