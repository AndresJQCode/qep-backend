using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// Los resultados de la primera quincena del mes cuando <c>period</c> es la segunda. Los leen el plan (los acumulados) y el detalle, para
/// que los dos bloqueen a quien tiene ausencias en una primera quincena que no lo liquidó.
/// </summary>
/// <param name="Expected">
/// La primera quincena ya se liquidó alguna vez: quien no está en <paramref name="ByEmployee"/> no tuvo resultado en ella. En una primera
/// quincena, o con la primera en Borrador, es falso: todavía no le falta a nadie.
/// </param>
internal sealed record FirstHalfResults(bool Expected, IReadOnlyDictionary<Guid, EmployeeResult> ByEmployee)
{
    private static readonly FirstHalfResults None = new(false, new Dictionary<Guid, EmployeeResult>());

    public bool IsMissing(Guid employeeId) => Expected && !ByEmployee.ContainsKey(employeeId);

    public static async Task<FirstHalfResults> LoadAsync(
        IPayrollPeriodRepository periods, IPayrollResultStore results, PayrollPeriod period, CancellationToken cancellationToken)
    {
        if (period.Half != PayrollHalf.Second)
        {
            return None;
        }

        var first = await periods.FindByStartAsync(
            period.TenantId, period.CompanyId, new DateOnly(period.StartDate.Year, period.StartDate.Month, 1), cancellationToken);
        return first is null
            ? None
            : new FirstHalfResults(
                first.Status != PayrollPeriodStatus.Draft,
                (await results.ListAsync(period.TenantId, first.Id, cancellationToken)).ToDictionary(result => result.EmployeeId));
    }
}
