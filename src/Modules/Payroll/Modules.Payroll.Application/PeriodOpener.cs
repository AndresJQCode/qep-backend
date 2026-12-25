using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <summary>
/// Abre las quincenas dadas, con su auditoría, y responde la lista. Guardar y componer van en una transacción: si armar la respuesta
/// falla, no queda ninguna quincena nueva.
/// </summary>
public sealed class PeriodOpener(
    IExecutionContext executionContext,
    IPayrollPeriodRepository periods,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    PeriodActors actors,
    PeriodComposer composer)
{
    public async Task<PayrollPeriodListDto> OpenAndComposeAsync(
        IReadOnlyList<(DateOnly Start, DateOnly End, PayrollHalf Half)> missing,
        IReadOnlyList<PayrollPeriod> existing,
        Guid tenantId,
        PayrollCompanyRef company,
        TenantCalendar calendar,
        CancellationToken cancellationToken)
    {
        Task<PayrollPeriodListDto> ComposeAsync(IReadOnlyList<PayrollPeriod> list) =>
            ListComposer.ComposeAsync(composer, actors, tenantId, list, company, calendar.Today, cancellationToken);

        if (missing.Count == 0)
        {
            return await ComposeAsync(existing);
        }

        var actor = await actors.CurrentAsync(tenantId, cancellationToken);
        await using (await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            foreach (var quincena in missing)
            {
                var period = PayrollPeriod.Open(PayrollPeriodId.New(), tenantId, company.Id, quincena, actor, calendar.UtcNow);
                periods.Add(period);
                PayrollSupport.PublishAudit(
                    auditPublisher, executionContext, tenantId, PayrollAuditActions.PeriodCreated,
                    PayrollAuditActions.Resources.Period, period.Id.ToString(), ["startDate", "endDate", "half"], calendar.UtcNow);
            }

            var sent = true;
            try
            {
                await unitOfWork.FlushAsync(cancellationToken);
            }
            catch (ResourceConflictException exception) when (exception.Code == PayrollErrorCodes.PeriodAlreadyExists)
            {
                // Otra solicitud abrió alguna a la vez (nada de esto sale por HTTP).
                sent = false;
            }

            if (sent)
            {
                var opened = await ComposeAsync(await periods.ListAsync(tenantId, company.Id, cancellationToken));
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return opened;
            }
        }

        // Quien pierde la carrera ya soltó la transacción (Postgres la deja abortada): descarta lo suyo y responde lo que quedó.
        unitOfWork.DiscardPendingChanges();
        return await ComposeAsync(await periods.ListAsync(tenantId, company.Id, cancellationToken));
    }
}
