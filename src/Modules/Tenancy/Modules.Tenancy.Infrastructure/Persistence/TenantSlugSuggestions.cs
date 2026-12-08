using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

/// <summary>
/// <see cref="ITenantSlugSuggestions"/>: lee <c>tenancy.tenants.slug</c> sin tracking, candidato por candidato. El primero
/// casi siempre está libre, así que en el caso común es una sola consulta. La serie consecutiva tiene tope: el registro público
/// es anónimo y repetir un nombre no puede costar una consulta más en cada intento.
/// </summary>
internal sealed class TenantSlugSuggestions(TenancyDbContext dbContext) : ITenantSlugSuggestions
{
    private const int LastConsecutiveSuffix = 20;

    public async Task<string> SuggestAsync(string displayName, CancellationToken cancellationToken)
    {
        var slug = TenantSlugs.Normalize(displayName);
        var candidate = slug;
        for (var number = 2; await IsUnavailableAsync(candidate, cancellationToken); number++)
        {
            // Pasado el tope, seis cifras al azar: casi siempre libres a la primera.
            candidate = TenantSlugs.WithSuffix(
                slug, number <= LastConsecutiveSuffix ? number : RandomNumberGenerator.GetInt32(100_000, 1_000_000));
        }

        return candidate;
    }

    private async Task<bool> IsUnavailableAsync(string candidate, CancellationToken cancellationToken) =>
        TenantSlugReservations.IsReserved(candidate)
        || await dbContext.Tenants.AsNoTracking().AnyAsync(tenant => tenant.Slug == candidate, cancellationToken);
}
