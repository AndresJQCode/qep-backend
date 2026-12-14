using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record PreviewLeaveRequestQuery(Guid TenantId, LeaveRequestPreviewRequest Request) : IQuery<LeaveRequestPreviewDto>;

/// <summary>
/// Lo que daría pedir esas fechas, sin escribir. Responde los mismos errores del alta menos <c>overlap</c>, como el preview de
/// vacaciones: el solapamiento lo responde el <c>POST</c>.
/// </summary>
public sealed class PreviewLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    LeaveRequestRules rules,
    VacationBalanceComposer balanceComposer,
    IValidator<LeaveRequestPreviewRequest> validator)
    : IQueryHandler<PreviewLeaveRequestQuery, LeaveRequestPreviewDto>
{
    public async Task<LeaveRequestPreviewDto> HandleAsync(PreviewLeaveRequestQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, PayrollPermissions.RequestOwn);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);

        var employee = await linkedEmployees.RequireAsync(query.TenantId, executionContext.SubjectId, cancellationToken);
        var today = (await tenantClock.GetAsync(query.TenantId, cancellationToken)).Today;
        var request = query.Request;
        var facts = await rules.CheckVacationAsync(
            query.TenantId, employee, request.CompanyId, request.StartDate!.Value, request.EndDate!.Value, today,
            cancellationToken);
        var balance = (await balanceComposer.ComposeAsync(query.TenantId, employee, today, cancellationToken))
            .Single(item => item.CompanyId == facts.CompanyId);

        return new LeaveRequestPreviewDto(
            facts.CompanyId,
            facts.BusinessDays,
            facts.ReturnDate,
            balance.AvailableDays,
            balance.PendingDays,
            LeaveRequestRules.ExceedsBalance(balance.AvailableDays, balance.PendingDays, facts.BusinessDays));
    }
}
