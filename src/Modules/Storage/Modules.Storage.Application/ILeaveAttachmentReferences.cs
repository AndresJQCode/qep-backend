namespace Modules.Storage.Application;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): antes de purgar un Soporte de la incapacidad, Storage pregunta cuáles de los ids siguen
/// nombrados por una Solicitud del tenant. Storage no referencia Payroll: el adaptador vive en Bootstrapper.
/// </summary>
public interface ILeaveAttachmentReferences
{
    /// <summary>El subconjunto de <paramref name="fileIds"/> que alguna Solicitud del tenant nombra.</summary>
    Task<IReadOnlySet<Guid>> FindReferencedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);
}
