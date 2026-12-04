using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class SerialUnitRepository(WmsDbContext dbContext) : ISerialUnitRepository
{
    private static readonly LocationRole[] ReentryRoles = [LocationRole.Supplier, LocationRole.Customer, LocationRole.Adjustment];

    public void Add(SerialUnit unit) => dbContext.Set<SerialUnit>().Add(unit);

    public async Task<IReadOnlyList<SerialUnit>> FindAsync(
        Guid tenantId, Guid variantId, IReadOnlyCollection<string> serials, CancellationToken ct)
    {
        var wanted = serials.Select(serial => serial.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.Length == 0)
        {
            return [];
        }

        var found = await dbContext.Set<SerialUnit>()
            .Where(unit => unit.TenantId == tenantId && unit.VariantId == variantId && wanted.Contains(unit.Serial))
            .ToListAsync(ct);

        // Una serie registrada en esta misma transacción (dos líneas del mismo documento) todavía no está en la base.
        var local = dbContext.Set<SerialUnit>().Local
            .Where(unit => unit.TenantId == tenantId && unit.VariantId == variantId && wanted.Contains(unit.Serial, StringComparer.Ordinal))
            .Where(unit => found.All(other => other.Id != unit.Id));
        return [.. found, .. local];
    }

    public async Task<IReadOnlySet<Guid>> ReentryLocationsAsync(Guid tenantId, IReadOnlyCollection<Guid> locationIds, CancellationToken ct)
    {
        if (locationIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = locationIds.Select(id => new LocationId(id)).ToArray();
        var found = await dbContext.Set<Location>()
            .Where(location => location.TenantId == tenantId && ids.Contains(location.Id) && ReentryRoles.Contains(location.Role))
            .Select(location => location.Id)
            .ToListAsync(ct);
        return found.Select(id => id.Value).ToHashSet();
    }
}
