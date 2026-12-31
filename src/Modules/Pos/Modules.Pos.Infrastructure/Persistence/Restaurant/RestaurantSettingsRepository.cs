using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

internal sealed class RestaurantSettingsRepository(PosDbContext dbContext) : IRestaurantSettingsRepository
{
    public async Task<RestaurantSettings?> FindAsync(Guid tenantId, bool forUpdate, CancellationToken cancellationToken)
    {
        if (!forUpdate)
        {
            return await dbContext.RestaurantSettings.SingleOrDefaultAsync(
                settings => settings.TenantId == tenantId, cancellationToken);
        }

        // Sin componer (ni Single encima): EF envolvería el candado en una subconsulta.
        var locked = await dbContext.RestaurantSettings
            .FromSql($"SELECT * FROM pos.restaurant_settings WHERE tenant_id = {tenantId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.SingleOrDefault();
    }

    public void Add(RestaurantSettings settings) => dbContext.RestaurantSettings.Add(settings);
}
