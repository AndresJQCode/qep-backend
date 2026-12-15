using Modules.Payroll.Application;
using Modules.Storage.Application;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): le responde a Storage qué Soportes de la incapacidad siguen nombrados por una Solicitud,
/// con el repositorio de Payroll (como <see cref="HrDocumentReferences"/> usa <c>IHrDocumentUsage</c>). Sin este registro el contenedor no
/// se arma y el barrido no purga nada.
/// </summary>
internal sealed class LeaveAttachmentReferences(ILeaveRequestRepository requests) : ILeaveAttachmentReferences
{
    public Task<IReadOnlySet<Guid>> FindReferencedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
        requests.FindNamedAttachmentsAsync(tenantId, fileIds, cancellationToken);
}
