using Microsoft.EntityFrameworkCore;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// El consecutivo por empresa de Proyectos (cobros y prefacturas), copia de <c>PurchaseOrderNumberGenerator</c>: <c>UPDATE … RETURNING</c>
/// atómico sobre una fila por empresa, que se crea la primera vez. El <c>UPDATE</c> toma el candado de la fila, así que dos altas a la vez se
/// serializan. Corre en la transacción del alta: si falla, el número vuelve. <c>table</c> es siempre una constante de esta clase, nunca un dato
/// de fuera.
/// </summary>
internal static class ProjectNumberCounter
{
    public const string Charges = "projects.project_charge_number_counters";

    public const string PreInvoices = "projects.project_pre_invoice_number_counters";

    public static async Task<long> NextAsync(
        ProjectsDbContext dbContext, string table, Guid tenantId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                $"A number of '{table}' needs the transaction of the creation (IProjectsUnitOfWork.BeginTransactionAsync).");
        }

        var insert = string.Concat("INSERT INTO ", table, " (tenant_id, next_value) VALUES ({0}, 1) ON CONFLICT (tenant_id) DO NOTHING");
        await dbContext.Database.ExecuteSqlRawAsync(insert, [tenantId], cancellationToken);

        var update = string.Concat(
            "UPDATE ", table, " SET next_value = next_value + 1 WHERE tenant_id = {0} RETURNING next_value - 1 AS \"Value\"");
        var emitted = await dbContext.Database.SqlQueryRaw<long>(update, tenantId).ToListAsync(cancellationToken);

        return emitted.Count == 1
            ? emitted[0]
            : throw new InvalidOperationException($"The counter of '{table}' for tenant '{tenantId}' could not be read back.");
    }
}
