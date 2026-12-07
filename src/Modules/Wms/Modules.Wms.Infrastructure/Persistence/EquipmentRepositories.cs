using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class EquipmentTypeRepository(WmsDbContext dbContext) : IEquipmentTypeRepository
{
    public void Add(EquipmentType type) => dbContext.EquipmentTypes.Add(type);

    public void Remove(EquipmentType type) => dbContext.EquipmentTypes.Remove(type);

    public Task<EquipmentType?> FindAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        dbContext.EquipmentTypes.FirstOrDefaultAsync(type => type.TenantId == tenantId && type.Id == id, ct);

    // InUse en la misma consulta con un Any correlacionado: la pantalla no ofrece «Eliminar» sin contar equipos (S-6).
    public async Task<IReadOnlyList<EquipmentTypeUsage>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        // ToLower() se traduce a lower() en la base, igual que el índice IX_equipment_types_name; ToLowerInvariant() no se traduce.
#pragma warning disable CA1304, CA1311
        var rows = await dbContext.EquipmentTypes
            .AsNoTracking()
            .Where(type => type.TenantId == tenantId)
            .OrderBy(type => type.Name.ToLower())
#pragma warning restore CA1304, CA1311
            .ThenBy(type => type.Id)
            .Select(type => new
            {
                Type = type,
                InUse = dbContext.Equipment.Any(item => item.TenantId == tenantId && item.TypeId == type.Id),
            })
            .ToListAsync(ct);
        return [.. rows.Select(row => new EquipmentTypeUsage(row.Type, row.InUse))];
    }

    public Task<bool> IsInUseAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        dbContext.Equipment.AsNoTracking().AnyAsync(item => item.TenantId == tenantId && item.TypeId == id, ct);
}

internal sealed class EquipmentRepository(WmsDbContext dbContext) : IEquipmentRepository
{
    public void Add(Equipment equipment) => dbContext.Equipment.Add(equipment);

    public void Remove(Equipment equipment) => dbContext.Equipment.Remove(equipment);

    public Task<Equipment?> FindAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken ct) =>
        dbContext.Equipment.FirstOrDefaultAsync(
            item => item.TenantId == tenantId && item.WarehouseId == warehouseId && item.Id == id, ct);

    // Por código en orden ordinal: el código ya está en mayúsculas.
    public async Task<IReadOnlyList<Equipment>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) =>
        await dbContext.Equipment
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.WarehouseId == warehouseId)
            .OrderBy(item => EF.Functions.Collate(item.Code, "C"))
            .ThenBy(item => item.Id)
            .ToListAsync(ct);
}
