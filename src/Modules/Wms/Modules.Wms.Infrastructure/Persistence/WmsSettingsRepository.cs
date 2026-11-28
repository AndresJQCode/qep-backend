using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class WmsSettingsRepository(WmsDbContext dbContext) : IWmsSettingsRepository
{
    public Task<WmsSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.Set<WmsSettings>().AsNoTracking().FirstOrDefaultAsync(settings => settings.TenantId == tenantId, cancellationToken);
}
