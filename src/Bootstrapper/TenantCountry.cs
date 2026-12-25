using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper;

/// <summary>
/// El país de la empresa, de sus ajustes regionales, para los adaptadores que cuentan días hábiles o festivos. Una empresa sin
/// ajustes falla en vez de adivinar el país: una fecha mal contada pasaría sin que nadie la note.
/// </summary>
internal static class TenantCountry
{
    public static async Task<string> RequireCountryAsync(
        this ITenantDirectory tenants, Guid tenantId, CancellationToken cancellationToken)
    {
        var regional = await tenants.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken)
            ?? throw new InvalidOperationException($"Tenant '{tenantId}' has no regional settings.");

        return regional.Country;
    }
}
