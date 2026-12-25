using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <summary>
/// Abre las quincenas dadas, con su auditoría, y responde la lista. Si armar la respuesta falla, no queda ninguna quincena nueva: lo
/// ya guardado se compone antes de la transacción y lo que se abre, adentro. Así la transacción (y la espera de otra solicitud en
/// <c>IX_periods_tenant_company_start</c>) depende de cuántas se abren y no de la historia. Card 763: componiendo todo adentro, con
/// 300 empleados y 120 quincenas se proyectaban 15,3 s tras un año liquidando sin aprobar y 7,9 s al día
/// (<c>PeriodOpeningTransactionMeasurement</c>).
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

        // Un encabezado sólo mira su quincena y las anteriores, y las nuevas van después de la última guardada: componer las
        // guardadas antes da lo mismo, y su 422 sale sin haber escrito nada.
        var saved = await ListComposer.ComposeHeadersAsync(composer, actors, tenantId, existing, cancellationToken);
        var savedIds = existing.Select(period => period.Id).ToHashSet();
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
                var all = await periods.ListAsync(tenantId, company.Id, cancellationToken);
                var opened = await ListComposer.ComposeHeadersAsync(
                    composer, actors, tenantId, all.Where(period => !savedIds.Contains(period.Id)), cancellationToken);
                var response = ListComposer.Compose([.. opened, .. saved], all, company, calendar.Today);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return response;
            }
        }

        // Quien pierde la carrera ya soltó la transacción (Postgres la deja abortada): descarta lo suyo y responde lo que quedó.
        unitOfWork.DiscardPendingChanges();
        return await ComposeAsync(await periods.ListAsync(tenantId, company.Id, cancellationToken));
    }
}
