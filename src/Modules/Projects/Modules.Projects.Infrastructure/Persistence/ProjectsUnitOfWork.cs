using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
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
    private const string StoryActivityStoryForeignKey = "FK_project_story_activities_project_stories_story_id";
    private const string TimeEntryStoryForeignKey = "FK_project_time_entries_project_stories_story_id";
    private const string StoryTimerStoryForeignKey = "FK_project_story_timers_project_stories_story_id";

    // Borrar y fusionar clientes (spec 2026-11-10, P1/P2; 2026-12-21, 587): guardar un proyecto es escribir una referencia a
    // customers.customers, que no tiene FK. Un proyecto en blanco no tiene cotización detrás que proteja al cliente, así que el alta (en
    // blanco o desde cotización) toma el candado compartido de cada cliente y, ya con él, comprueba que la fila exista y siga activa, todo en
    // la transacción que guarda: si el borrado o la fusión ganaron la carrera, el candado espera a su commit y la comprobación ya no lo da
    // por bueno. Collect sólo junta proyectos nuevos o con CustomerId modificado: mover, editar, agregar o borrar historias y épicas no lo
    // toman, así que un proyecto de un cliente desactivado sigue funcionando. Calco de LoansUnitOfWork.
    private static readonly ReferenceSource ProjectCustomer =
        new(typeof(Project), nameof(Project.CustomerId), ProjectsErrorCodes.CustomerNotFound);

    // Borrar empresas (spec 2026-12-12; tarjeta 650): la empresa que factura un proyecto tampoco tiene FK. Va en el mismo guardado que el
    // cliente: los dos candados en una sola transacción.
    private static readonly ReferenceSource BillingCompany =
        new(typeof(ProjectBillingSettings), nameof(ProjectBillingSettings.BillingCompanyId), ProjectsErrorCodes.BillingCompanyInvalid);

    // La que un cobro por horas congela al confirmarse (tarjeta 651), mismo caso.
    private static readonly ReferenceSource ChargeCompany =
        new(typeof(ProjectCharge), nameof(ProjectCharge.BillingCompanyId), ProjectsErrorCodes.BillingCompanyInvalid);

    private Task<int> SaveHoldingReferencesAsync(CancellationToken cancellationToken) =>
        ReferenceLock.SaveHoldingAsync(
            dbContext,
            [
                new ReferenceGroup(
                    CustomerReferenceLock.Protocol,
                    ReferenceLock.Collect(dbContext.ChangeTracker, ProjectCustomer),
                    _ => ProjectWriteRules.CustomerNotFound()),
                new ReferenceGroup(
                    CompanyReferenceLock.Protocol,
                    ReferenceLock.Collect(dbContext.ChangeTracker, BillingCompany, ChargeCompany),
                    _ => ProjectWriteRules.BillingCompanyInvalid()),
            ],
            cancellationToken);

    // Copia de SuppliersUnitOfWork.BeginTransactionAsync: el Dispose sin Commit deshace todo.
    public async Task<IProjectsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new ProjectsTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    public void DiscardPendingChanges() => dbContext.ChangeTracker.Clear();

    public Task LockChargeInvoicingAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The charge invoice lock needs an open transaction.");
        }

        return dbContext.Database.ExecuteSqlAsync(ProjectChargeInvoiceLock.Exclusive(tenantId, chargeId), cancellationToken);
    }

    public Task LockHoursAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The project hours lock needs an open transaction.");
        }

        return dbContext.Database.ExecuteSqlAsync(ProjectHoursLock.Exclusive(tenantId, projectId), cancellationToken);
    }

    public async Task<ProjectStatus?> HoldStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var status = await ReadStatusAsync(ProjectStatusLock.Shared(tenantId, projectId), cancellationToken);
        return status is null ? null : Enum.Parse<ProjectStatus>(status);
    }

    public Task LockStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        ReadStatusAsync(ProjectStatusLock.Exclusive(tenantId, projectId), cancellationToken);

    private async Task<string?> ReadStatusAsync(FormattableString sql, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The project status lock needs an open transaction.");
        }

        var rows = await dbContext.Database.SqlQuery<string>(sql).ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        // La actividad pendiente de cada proyecto rastreado entra en el mismo SaveChanges que el cambio (calco de PipelineUnitOfWork).
        foreach (var entry in dbContext.ChangeTracker.Entries<Project>().ToArray())
        {
            dbContext.StoryActivities.AddRange(entry.Entity.PullActivity());
            dbContext.StatusChanges.AddRange(entry.Entity.PullStatusChanges());
        }

        // La actividad de una historia quitada se va con ella, en el mismo SaveChanges: la FK es NoAction y no la borra la base. EF ordena
        // los DELETE de la actividad antes del de la historia porque la relación está modelada.
        foreach (var entry in dbContext.ChangeTracker.Entries<Project>().ToArray())
        {
            var removed = entry.Entity.PullRemovedStoryIds();
            if (removed.Count == 0)
            {
                continue;
            }

            var tenantId = entry.Entity.TenantId;
            dbContext.StoryActivities.RemoveRange(
                await dbContext.StoryActivities
                    .Where(activity => activity.TenantId == tenantId && removed.Contains(activity.StoryId))
                    .ToListAsync(cancellationToken));
        }

        try
        {
            await SaveHoldingReferencesAsync(cancellationToken);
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
        // Dos arranques a la vez de la misma persona: la comprobación previa del handler no los separa, el índice único sí (un cronómetro
        // por persona). El segundo reintenta y ve el cronómetro que dejó el primero.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.StoryTimerMemberIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "Another timer of this person was started while this one was being saved.",
                exception);
        }
        // Borrar una historia mientras alguien le registra tiempo o le arranca un cronómetro (la FK es NoAction): 23503, o 23001 si la
        // restricción se evalúa de inmediato. La misma carrera de la actividad, no un 500. Sólo estas dos FK, no cualquier otra.
        catch (DbUpdateException exception) when (
            IsForeignKeyViolationOf(exception, TimeEntryStoryForeignKey) ||
            IsForeignKeyViolationOf(exception, StoryTimerStoryForeignKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The story changed while time was being recorded on it.",
                exception);
        }
        // Dos guardados a la vez de la misma dependencia (la llave primaria), o la otra historia se borró mientras tanto (las dos foráneas). Dos
        // cambios que sólo juntos cierran un ciclo los separa la versión del proyecto.
        catch (DbUpdateException exception) when (
            IsUniqueViolationOf(exception, ProjectsDbContext.StoryDependencyPrimaryKey) ||
            IsForeignKeyViolationOf(exception, ProjectsDbContext.StoryDependencyStoryForeignKey) ||
            IsForeignKeyViolationOf(exception, ProjectsDbContext.StoryDependencyDependsOnForeignKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The dependencies of the story changed while the operation was being committed.",
                exception);
        }
        // Dos altas a la vez sobre el mismo proyecto: EF puede mandar el INSERT de la historia o de la épica antes del UPDATE que revisa la
        // versión, y entonces la carrera asoma como un índice único y no como DbUpdateConcurrencyException.
        // Borrar una historia mientras otra petición le agrega actividad (la movió o la editó) entre la lectura y el DELETE: la FK es NoAction
        // y responde 23503, o 23001 si la restricción se evalúa de inmediato. Es la misma carrera, no un 500. Sólo esa FK, no cualquier otra.
        catch (DbUpdateException exception) when (IsForeignKeyViolationOf(exception, StoryActivityStoryForeignKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The story changed while it was being deleted.",
                exception);
        }
        catch (DbUpdateException exception) when (
            IsUniqueViolationOf(exception, ProjectsDbContext.ProjectStoryNumberIndex) ||
            IsUniqueViolationOf(exception, ProjectsDbContext.ProjectEpicPositionIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The project changed while the operation was being committed.",
                exception);
        }
        // Dos marcas a la vez del mismo hito o del soporte: la comprobación bajo el candado del consecutivo es la primera defensa y estos dos
        // índices únicos parciales son la red. Va por nombre de índice, no por 23505 a secas.
        catch (DbUpdateException exception) when (
            IsUniqueViolationOf(exception, ProjectsDbContext.LiveChargeMilestoneIndex) ||
            IsUniqueViolationOf(exception, ProjectsDbContext.LiveChargeSupportIndex))
        {
            throw new ResourceConflictException(
                ProjectsErrorCodes.ChargeMilestoneAlreadyCharged,
                "That milestone or the support already has a live charge.",
                exception);
        }
        // Tarjeta 664: dos órdenes vigentes del proyecto con el mismo número. El escritor lo mira bajo el candado; el índice es la red.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.ClientPurchaseOrderNumberIndex))
        {
            throw ProjectWriteRules.ClientPurchaseOrderNumberTaken();
        }
        // Dos borradores a la vez del mismo proyecto (tarjeta 650): la comprobación bajo el candado del consecutivo es la primera defensa.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.OpenDraftChargeIndex))
        {
            throw new ResourceConflictException(
                ProjectsErrorCodes.ChargeDraftOpen, "That project already has an open draft charge.", exception);
        }
        // Dos números iguales (el contador se corrompió o alguien escribió uno a mano): no es un hito cobrado dos veces, y decirlo mandaría a
        // corregir lo equivocado. Se trata como la carrera que es.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.ChargeNumberIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The charge number was taken while the charge was being saved.",
                exception);
        }
        // Prefacturas (tarjeta 658): dos generaciones a la vez del mismo cobro, o un número ya usado. La versión del cobro es la primera
        // defensa, pero EF puede mandar el INSERT antes del UPDATE que la revisa y la carrera asoma como uno de estos índices.
        catch (DbUpdateException exception) when (
            IsUniqueViolationOf(exception, ProjectsDbContext.LivePreInvoiceIndex) ||
            IsUniqueViolationOf(exception, ProjectsDbContext.PreInvoiceNumberIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The pre-invoice of the charge changed while it was being saved.",
                exception);
        }
        // Dos confirmaciones a la vez del mismo borrador (tarjeta 651): EF puede mandar el INSERT de las líneas antes del UPDATE que revisa la
        // versión del cobro, y entonces la carrera asoma como la llave primaria de las líneas y no como DbUpdateConcurrencyException.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.ChargeLinePrimaryKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The charge changed while it was being confirmed.",
                exception);
        }
        // Confirmar mientras otra petición borra el mismo borrador (tarjeta 651): el INSERT de las líneas ya no encuentra el cobro. Misma
        // carrera, no un 500. Sólo esa FK.
        catch (DbUpdateException exception) when (IsForeignKeyViolationOf(exception, ProjectsDbContext.ChargeLineChargeForeignKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The charge was deleted while it was being confirmed.",
                exception);
        }
        // Dos altas de la misma fase opcional a la vez (tarjeta 670): la versión del proyecto es la primera defensa, pero EF puede mandar el
        // INSERT del hito antes del UPDATE que la revisa.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.AddedMilestonePhaseIndex))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The optional phase was added while it was being saved.",
                exception);
        }
        // Dos altas a la vez de la misma celda del costo de un rol (tarjeta 672): rol, moneda y fecha.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.RoleCostPrimaryKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The cost of the role was saved while it was being saved.",
                exception);
        }
        // Dos quitas de la exigencia del anticipo a la vez sobre el mismo proyecto: la comprobación previa del handler no las separa, la llave
        // primaria sí. La segunda ya no encuentra nada pendiente.
        catch (DbUpdateException exception) when (IsUniqueViolationOf(exception, ProjectsDbContext.AdvanceWaiverPrimaryKey))
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.AdvanceNotPending,
                "The advance requirement of this project was already waived.",
                exception);
        }
        // Dos primeros guardados a la vez del equipo del mismo proyecto (tarjeta 645, ambos con If-Match "0"): sin fila todavía no hay token de
        // versión que los separe, así que lo hace la llave primaria. Con la llave foránea EF inserta primero el padre y el choque sale por la de los
        // ajustes; la del equipo va como red de seguridad. Con la fila ya creada, lo separa el token de concurrencia (DbUpdateConcurrencyException, arriba).
        catch (DbUpdateException exception) when (
            IsUniqueViolationOf(exception, ProjectsDbContext.BillingSettingsPrimaryKey) ||
            IsUniqueViolationOf(exception, ProjectsDbContext.TeamMemberPrimaryKey))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The billing settings of the project changed while the team was being saved.",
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
        // Al final, para no tapar las ramas por nombre de índice. Un interbloqueo o una falla de serialización no llegan como
        // DbUpdateException: la estrategia de ejecución de Npgsql los envuelve en InvalidOperationException (falla transitoria). Es una
        // carrera de escritura (412), no un error del servidor; esta unidad de trabajo no sabe si ya hay un ganador que nombrar.
        catch (Exception exception) when (WriteRaces.IsRace(exception))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The project changed while the operation was being committed.",
                exception);
        }
    }

    private static bool IsUniqueViolationOf(DbUpdateException exception, string indexName) =>
        exception.InnerException is PostgresException postgres &&
        postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
        string.Equals(postgres.ConstraintName, indexName, StringComparison.Ordinal);

    private static bool IsForeignKeyViolationOf(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres &&
        postgres.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation &&
        string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class ProjectsTransaction(IDbContextTransaction transaction) : IProjectsTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
