namespace Modules.Quotations.Application;

/// <summary>
/// Quién puede ser líder o estimador de una cotización de proyecto (<c>quotation.project.member_invalid</c>): las membresías del
/// tenant en estado <c>Active</c>. Una invitada todavía no entra y una suspendida o quitada no debe recibir trabajo. Adaptador en
/// Bootstrapper sobre Tenancy; un id de otro tenant o inexistente no aparece.
/// </summary>
public interface IQuotationActiveMembers
{
    Task<IReadOnlySet<Guid>> FindActiveAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}
