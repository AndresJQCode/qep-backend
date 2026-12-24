namespace Modules.Quotations.Application;

/// <summary>
/// Quién puede ser líder o estimador de una cotización de proyecto (<c>quotation.project.member_invalid</c>): los miembros elegibles de
/// Proyectos, la misma regla de <c>GET /projects/members</c> (membresía <c>Active</c> con <c>projects.work</c> o <c>projects.manage</c>).
/// Adaptador en Bootstrapper sobre Projects; un id de otro tenant, inexistente, suspendido o sin esos permisos no aparece.
/// </summary>
public interface IQuotationProjectMembers
{
    Task<IReadOnlySet<Guid>> FindEligibleAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}
