using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Ai.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: todo lo que Ai guarda de la empresa, también el consumo (<c>usage_records</c>), que el borrado de un cliente
/// conserva pero la eliminación de la empresa no. Ai no guarda objetos en R2. Las llamadas a herramientas y los trabajos del modelo no
/// tienen FK a sesiones, pruebas ni hilos, así que van antes, como en el borrado de clientes (<c>CustomerDeletionReferences</c>).
/// </summary>
internal sealed class AiTenantDataPurger(AiDbContext dbContext) : ITenantDataPurger
{
    public string Source => "ai";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("ai", "agent_connections"),
        new("ai", "agent_versions"),
        new("ai", "agents"),
        new("ai", "copilot_messages"),
        new("ai", "copilot_questions"),
        new("ai", "copilot_settings"),
        new("ai", "copilot_threads"),
        new("ai", "model_jobs"),
        new("ai", "sessions"),
        new("ai", "tests"),
        new("ai", "tool_calls"),
        new("ai", "turns"),
        new("ai", "usage_records"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Ai.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.tool_calls WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.model_jobs WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a turns.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.sessions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.tests WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a copilot_messages.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.copilot_threads WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.copilot_questions WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.copilot_settings WHERE tenant_id = {tenantId}", cancellationToken);

        // Cascada a agent_connections y agent_versions.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.agents WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM ai.usage_records WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
