using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectsUnitOfWork(ProjectsDbContext dbContext) : IProjectsUnitOfWork
{
    // Se discrimina por nombre de índice y no sólo por SqlState: 23505 dice que se violó algún índice único, no cuál.
    private const string RolePrimaryKey = "PK_roles";

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        // Va antes que las ramas de DbUpdateException porque DbUpdateConcurrencyException hereda de ella: al revés, saldría 500 y no 412.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The projects configuration changed while the update was being committed.",
                exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, RolePrimaryKey))
        {
            // El id que generó la pantalla para un rol nuevo ya es de un rol de otra empresa. Traducido acá y no en Application, que no
            // referencia Npgsql (ProjectsLayerTests).
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "A role id already belongs to another role.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["Roles"] = ["Uno de los roles tiene un identificador que ya está en uso."],
                });
        }
    }

    private static bool IsUniqueViolationOf(DbUpdateException exception, string indexName) =>
        exception.InnerException is PostgresException postgres &&
        postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
        string.Equals(postgres.ConstraintName, indexName, StringComparison.Ordinal);
}
