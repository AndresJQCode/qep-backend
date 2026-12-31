using Microsoft.EntityFrameworkCore;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

internal sealed class FloorRepository(PosDbContext dbContext) : IFloorRepository
{
    public async Task<Floor?> FindAsync(Guid tenantId, FloorLock rowLock, CancellationToken cancellationToken)
    {
        FormattableString sql = rowLock switch
        {
            FloorLock.Share => $"SELECT * FROM pos.restaurant_floors WHERE tenant_id = {tenantId} FOR SHARE",
            FloorLock.Update => $"SELECT * FROM pos.restaurant_floors WHERE tenant_id = {tenantId} FOR UPDATE",
            _ => $"SELECT * FROM pos.restaurant_floors WHERE tenant_id = {tenantId}",
        };

        // Sin componer (ni First ni Single encima): EF envolvería el candado en una subconsulta.
        var floor = (await dbContext.Floors.FromSqlInterpolated(sql).ToListAsync(cancellationToken)).SingleOrDefault();
        if (floor is null)
        {
            return null;
        }

        // Las piezas se leen DESPUÉS del candado: así se ve lo que dejó quien lo soltó. Una consulta por colección, para
        // no multiplicar zonas por mesas por elementos.
        var entry = dbContext.Entry(floor);
        await entry.Collection(value => value.Zones).LoadAsync(cancellationToken);
        await entry.Collection(value => value.Tables).LoadAsync(cancellationToken);
        await entry.Collection(value => value.Elements).LoadAsync(cancellationToken);
        return floor;
    }

    public Task<string?> FindTableNameAsync(Guid tenantId, Guid tableId, CancellationToken cancellationToken) =>
        dbContext.Set<DiningTable>()
            .Where(table => table.TenantId == tenantId && table.Id == tableId)
            .Select(table => table.Name)
            .SingleOrDefaultAsync(cancellationToken);

    public void Add(Floor floor) => dbContext.Floors.Add(floor);
}
