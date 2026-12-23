using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Copia de <c>PurchaseOrderNumberGenerator</c>: <c>UPDATE … RETURNING</c> atómico sobre una fila por empresa, que se crea la primera vez.
/// El <c>UPDATE</c> toma el candado de la fila, así que dos marcas a la vez se serializan: la segunda espera al commit de la primera y ya ve su
/// cobro. Ese candado es la idempotencia de marcar un hito (spec 2026-12-22, tarjeta 633). Corre en la transacción del alta: si el alta falla,
/// el número vuelve.
/// </summary>
internal sealed class ProjectChargeNumberGenerator(ProjectsDbContext dbContext) : IProjectChargeNumberGenerator
{
    public async Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "The project charge number needs the transaction of the charge creation (IProjectsUnitOfWork.BeginTransactionAsync).");
        }

        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO projects.project_charge_number_counters (tenant_id, next_value)
            VALUES ({tenantId}, 1)
            ON CONFLICT (tenant_id) DO NOTHING
            """,
            cancellationToken);

        var emitted = await dbContext.Database
            .SqlQuery<long>(
                $"""
                UPDATE projects.project_charge_number_counters
                SET next_value = next_value + 1
                WHERE tenant_id = {tenantId}
                RETURNING next_value - 1 AS "Value"
                """)
            .ToListAsync(cancellationToken);

        return emitted.Count == 1
            ? emitted[0]
            : throw new InvalidOperationException(
                $"The project charge number counter for tenant '{tenantId}' could not be read back.");
    }
}
