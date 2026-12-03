using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Persistence;

internal sealed class PurchasesSettingsRepository(PurchasesDbContext dbContext) : IPurchasesSettingsRepository
{
    public Task<PurchasesSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.Settings.AsNoTracking().FirstOrDefaultAsync(settings => settings.TenantId == tenantId, cancellationToken);

    // FOR UPDATE: dos PUT sobre la misma fila se serializan dentro de la transacción del handler y el segundo ve la versión nueva.
    // Sin fila no hay qué bloquear: el alta concurrente la frena la clave primaria (PurchasesUnitOfWork).
    public async Task<PurchasesSettings?> FindForUpdateAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Settings
            .FromSql($"SELECT * FROM purchases.settings WHERE tenant_id = {tenantId} FOR UPDATE")
            .AsTracking()
            .ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    public void Add(PurchasesSettings settings) => dbContext.Settings.Add(settings);
}
