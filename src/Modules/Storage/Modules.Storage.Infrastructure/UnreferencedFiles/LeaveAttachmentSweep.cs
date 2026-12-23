using Microsoft.Extensions.Logging;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Tenancy.Application;

namespace Modules.Storage.Infrastructure.UnreferencedFiles;

// Spec 2026-12-14 (incapacidades y licencias): un soporte subido que ninguna Solicitud nombra desde hace más de 24 h. A diferencia de los
// otros barridos purga (R2 y Purged): es dato de salud. Ninguna escritura puede nombrarlo mientras tanto, porque Nómina no toma archivos
// subidos hace más de 12 h.
internal sealed class LeaveAttachmentSweep(
    IUnreferencedFileCandidates files,
    ILeaveAttachmentReferences references,
    UnreferencedFileReleaser releaser,
    ITenantDeletionState deletionState,
    ILogger<LeaveAttachmentSweep> logger) : UnreferencedFileSweep(files, releaser, deletionState, logger)
{
    internal const string UnreferencedReason = "leave_attachment_unreferenced";

    public override FileOwnerType OwnerType => FileOwnerType.LeaveAttachment;

    protected override string Reason => UnreferencedReason;

    protected override bool PurgesObjects => true;

    protected override Task<IReadOnlySet<Guid>> FindReferencedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
        references.FindReferencedAsync(tenantId, fileIds, cancellationToken);
}
