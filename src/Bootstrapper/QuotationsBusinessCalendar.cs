using Modules.Quotations.Application;
using Modules.Support.Domain;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Los días hábiles del seguimiento de cotizaciones (spec 796) son los mismos de los plazos de Soporte: reutiliza
/// <see cref="SupportBusinessCalendar"/> y <see cref="SupportBusinessDays"/> en vez de copiar la regla. Una empresa sin configuración
/// regional falla en lugar de adivinar el país: un plazo equivocado no lo notaría nadie.
/// </summary>
internal sealed class QuotationsBusinessCalendar(ITenantDirectory tenants) : IQuotationsBusinessCalendar
{
    public async Task<IReadOnlyDictionary<DateOnly, DateOnly>> AddBusinessDaysAsync(
        Guid tenantId, IReadOnlyCollection<DateOnly> from, int days, CancellationToken cancellationToken)
    {
        var calendar = SupportBusinessCalendar.From(await tenants.RequireCountryAsync(tenantId, cancellationToken));
        return from.Distinct().ToDictionary(date => date, date => SupportBusinessDays.Add(calendar, date, days));
    }
}
