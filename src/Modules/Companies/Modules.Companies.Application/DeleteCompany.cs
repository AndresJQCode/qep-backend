using BuildingBlocks.Application;
using Modules.Companies.Domain;
using Modules.Tenancy.Application;

namespace Modules.Companies.Application;

public sealed record DeleteCompanyCommand(Guid TenantId, Guid CompanyId)
    : ICommand<CompanyDeletedResult>;

// BuildingBlocks no tiene un ICommand sin resultado, y agregárselo sería tocar infraestructura
// compartida por siete módulos para ahorrar un record. Mismo patrón que TaxRateDeletedResult en
// Catalog: el endpoint responde 204 y no lo mira.
public sealed record CompanyDeletedResult(bool Deleted);

/// <summary>
/// Borra una compañía **si nadie la referencia**. Dos redes, las dos con el mismo 422
/// `companies.company.in_use`:
///
/// - La consulta (<see cref="ICompanyUsage"/>, spec 2026-12-11) ve las filas de otros módulos que
///   nombran la compañía **sin llave foránea** (cotizaciones, pedidos, monedas de la tienda,
///   distribuidores, tiendas de Shopify, configuración de Siigo, conceptos de nómina y la cuenta
///   de cobro de los agentes). Cuenta cualquier estado: son el historial que no puede quedar
///   colgando. La salida es desactivarla. Corre dos veces: antes de abrir la transacción (el
///   rechazo barato) y otra vez bajo el candado exclusivo
///   (<c>CompanyReferenceLock</c>, spec 2026-12-12), en sentencia aparte, como
///   <c>DeleteSupplierHandler</c>: sin transacción y sin candado, la consulta y el commit no son
///   atómicos y un escritor en vuelo deja una fila huérfana. Cada escritor de esas tablas toma el
///   compartido en su unidad de trabajo, así que el exclusivo espera a que confirme y la segunda
///   consulta ve su fila. Las referencias dentro del jsonb de `ai` no toman el candado
///   (`.claude/rules/companies.md`): ahí la consulta es la única red.
/// - Las que sí tienen llave foránea contra `companies.companies(id)` las frena PostgreSQL, y
///   `CompaniesUnitOfWork` traduce esa violación al mismo código para que el llamador reciba un
///   422 que se entiende en vez de un 500. Esas sí quedan cubiertas por la base también en la
///   carrera, como en `DeleteTaxRateHandler` (CAT-06); las tablas sin llave foránea no.
///
/// Sin validador: el comando no lleva texto libre. Y sin regla de dominio: «estar referenciada»
/// no es un invariante de <see cref="Company"/> —el agregado no sabe quién lo apunta— sino una
/// pregunta sobre el esquema.
///
/// Borrar no exige desactivar primero. Son dos operaciones con propósitos distintos: desactivar
/// conserva la empresa y su historia, borrar es para la que se cargó por error y nadie usó.
/// </summary>
public sealed class DeleteCompanyHandler(
    ICompanyRepository repository,
    ICompaniesUnitOfWork unitOfWork,
    ICompaniesAuditPublisher auditPublisher,
    ICompanyUsage usage,
    IExecutionContext executionContext,
    IClock clock)
    : ICommandHandler<DeleteCompanyCommand, CompanyDeletedResult>
{
    public async Task<CompanyDeletedResult> HandleAsync(
        DeleteCompanyCommand command,
        CancellationToken cancellationToken)
    {
        // Autorizar antes de leer el repositorio, no después: consultar primero le confirma al
        // llamador que el id existe. Mismo orden que el resto del módulo.
        CompaniesAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, CompaniesPermissions.CompanyManage);

        // FindAsync filtra por tenant, así que una empresa ajena sale por acá como 404 y nunca
        // llega al DELETE. Lo que importa no es el status: es que la fila del otro tenant siga
        // existiendo después.
        var company = await repository.FindAsync(
            command.TenantId, new CompanyId(command.CompanyId), cancellationToken)
            ?? throw CompanyNotFound.For(command.CompanyId);

        // Antes de `Remove` y de publicar la auditoría: un rechazo no deja registrado un borrado que no ocurrió.
        await EnsureUnusedAsync(command, cancellationToken);

        // El candado exclusivo va en su propia sentencia y la consulta después, aparte: quien escribía una referencia ya confirmó
        // (o se quedó esperando y verá el borrado), y la consulta lo ve. Disponer la transacción sin commit la deshace y suelta el
        // candado.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockCompanyReferencesAsync(command.TenantId, command.CompanyId, cancellationToken);
        await EnsureUnusedAsync(command, cancellationToken);

        var now = clock.UtcNow;
        repository.Remove(company);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "companies.company.deleted",
            company.Id.ToString(),
            "success",
            now);

        // El evento de auditoría viaja por outbox en este mismo DbContext, así que si el DELETE
        // lo frena una clave foránea el commit falla entero y no queda registrado un borrado que
        // no ocurrió.
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CompanyDeletedResult(true);
    }

    private async Task EnsureUnusedAsync(DeleteCompanyCommand command, CancellationToken cancellationToken)
    {
        if (await usage.IsUsedAsync(command.TenantId, command.CompanyId, cancellationToken))
        {
            throw CompanyInUse.Create();
        }
    }
}
