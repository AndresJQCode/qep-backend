using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Scheduling.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 (mensajería): todo lo que la Agenda guarda de la empresa. Todas las FK del esquema son RESTRICT salvo la de
/// <c>appointment_events</c> (cascada desde la cita, sin <c>tenant_id</c>), así que el orden va de las citas a la sede: citas, sesiones,
/// franjas, cierres, recursos, servicios, sedes y ajustes. La Agenda no guarda objetos en R2.
/// </summary>
internal sealed class SchedulingTenantDataPurger(SchedulingDbContext dbContext) : ITenantDataPurger
{
    public string Source => "scheduling";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("scheduling", "appointments"),
        new("scheduling", "availability_blocks"),
        new("scheduling", "closures"),
        new("scheduling", "locations"),
        new("scheduling", "resources"),
        new("scheduling", "services"),
        new("scheduling", "sessions"),
        new("scheduling", "settings"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de la Agenda.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Cascada a appointment_events.
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.appointments WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.sessions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.availability_blocks WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.closures WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.resources WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.services WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.locations WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM scheduling.settings WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
