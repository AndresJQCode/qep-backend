using BuildingBlocks.Application;
using Modules.Companies.Domain;

namespace Modules.Companies.Application;

/// <summary>
/// Llenar el correo faltante de una empresa, hecho por el sistema: lo usa Mayorista al invitar o editar un distribuidor, porque
/// el correo de la empresa facturadora se copia al proveedor vinculado al aceptar (spec 2026-12-08).
///
/// <b>No hay permiso ni <c>IExecutionContext</c></b>, como en <see cref="ICompanyProvisioning"/>: quien llama ya autorizó
/// (<c>companies.company.manage</c>) y pasa el actor que se audita.
/// </summary>
public interface ICompanyEmailCompletion
{
    /// <summary>
    /// Devuelve <c>true</c> si escribió. Una empresa que ya tiene correo no se toca ni se audita. <c>404
    /// companies.company.not_found</c> si no está entre las del tenant.
    /// </summary>
    Task<bool> FillMissingEmailAsync(
        Guid tenantId,
        Guid companyId,
        string email,
        Guid actorUserId,
        CancellationToken cancellationToken);
}

public sealed class CompanyEmailCompletion(
    ICompanyRepository repository,
    ICompaniesUnitOfWork unitOfWork,
    ICompaniesAuditPublisher auditPublisher,
    IClock clock)
    : ICompanyEmailCompletion
{
    public async Task<bool> FillMissingEmailAsync(
        Guid tenantId,
        Guid companyId,
        string email,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var company = await repository.FindAsync(tenantId, new CompanyId(companyId), cancellationToken)
            ?? throw CompanyNotFound.For(companyId);

        var now = clock.UtcNow;
        if (!company.FillMissingEmail(email, now))
        {
            return false;
        }

        auditPublisher.Publish(
            tenantId, actorUserId, "companies.company.updated", company.Id.ToString(), "success", now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
}
