using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectsUnitOfWork(ProjectsDbContext dbContext) : IProjectsUnitOfWork
{
    // Se discrimina por nombre de índice y no sólo por SqlState: 23505 dice que se violó algún índice único, no cuál.
    private const string RolePrimaryKey = "PK_roles";

    // Copia de SuppliersUnitOfWork.BeginTransactionAsync: el Dispose sin Commit deshace todo.
    public async Task<IProjectsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new ProjectsTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        // La actividad pendiente de cada proyecto rastreado entra en el mismo SaveChanges que el cambio (calco de PipelineUnitOfWork).
        foreach (var entry in dbContext.ChangeTracker.Entries<Project>().ToArray())
        {
            dbContext.StoryActivities.AddRange(entry.Entity.PullActivity());
        }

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
        // La misma carrera vista desde la actividad: otra escritura ya usó este ordinal de la historia.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.StoryActivityOrdinalIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The story changed while the operation was being committed.",
                exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.ProjectQuotationIndex))
        {
            // Dos creaciones a la vez sobre la misma cotización: la comprobación previa de Application no las separa, el índice único sí.
            throw new ResourceConflictException(
                ProjectsErrorCodes.QuotationHasProject,
                "That quotation already has a project.",
                exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.ServiceTypeNameIndex))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ServiceTypeNameTaken,
                "Another service type of this tenant already uses that name.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["Name"] = ["Ya existe un tipo de servicio con ese nombre."],
                });
        }
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.ServiceTypeDefaultIndex))
        {
            // Dos «por defecto» a la vez: el segundo relee y decide con lo que ya guardó el primero.
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "Another service type was marked as the default one while this one was being saved.");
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

    private sealed class ProjectsTransaction(IDbContextTransaction transaction) : IProjectsTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
