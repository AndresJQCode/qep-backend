using Modules.Wms.Application;
using Modules.Wms.Domain.Control;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class RfidCountRepository(WmsDbContext dbContext) : IRfidCountRepository
{
    public void Add(RfidCount count) => dbContext.RfidCounts.Add(count);
}
