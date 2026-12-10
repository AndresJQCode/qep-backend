using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Automations.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: todo lo que Automations guarda de la empresa. Sus chatbots no guardan objetos propios en R2: los medios de un
/// flujo son archivos de Storage (<c>fileId</c>) y los borra su purgador. Las llamadas HTTP y las unidades no tienen FK a sus corridas,
/// así que van antes, en el mismo orden que el borrado de clientes (<c>CustomerDeletionReferences</c>).
/// </summary>
internal sealed class AutomationsTenantDataPurger(AutomationsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "automations";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("automations", "chatbot_connections"),
        new("automations", "chatbot_templates"),
        new("automations", "chatbot_versions"),
        new("automations", "chatbots"),
        new("automations", "conversation_runs"),
        new("automations", "http_calls"),
        new("automations", "run_units"),
        new("automations", "simulations"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Automations.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM automations.http_calls WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM automations.run_units WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM automations.conversation_runs WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a chatbot_connections y chatbot_versions.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM automations.chatbots WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM automations.chatbot_templates WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM automations.simulations WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
