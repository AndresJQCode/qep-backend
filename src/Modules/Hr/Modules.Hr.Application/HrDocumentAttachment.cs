using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// Todo <c>documentFileId</c> de una escritura completa la subida <b>antes</b> de tocar el agregado: un archivo inexistente, ajeno o
/// sin subir es 422 <c>hr.file.not_found</c>, uno rechazado por el pipeline es 422 <c>hr.file.rejected</c>, y en ninguno se escribe nada.
/// </summary>
internal static class HrDocumentAttachment
{
    /// <summary>
    /// Como <see cref="ResolveAsync"/>, pero un archivo que ya usa cualquier registro de Hr es 422 <c>hr.file.not_found</c> (el mismo
    /// código que un archivo inexistente, para no revelar que existe) sin llamar a Storage. Todos los PDF de Hr tienen el mismo dueño
    /// en Storage: sin esto, quien sólo gestiona empleados ligaría a una ficha el PDF de un contrato o de un examen y después lo vería.
    /// </summary>
    /// <param name="currentFileId">El archivo que ya tiene el registro que se escribe: reenviarlo no es usar el de otro.</param>
    public static async Task<DocumentRef?> ResolveUnusedAsync(
        IHrDocumentStore store,
        IHrDocumentUsage usage,
        Guid tenantId,
        Guid? currentFileId,
        Guid? fileId,
        CancellationToken cancellationToken)
    {
        if (fileId is { } id && id != currentFileId && (await usage.FindUsedAsync(tenantId, [id], cancellationToken)).Contains(id))
        {
            throw new HrDomainException(HrErrorCodes.FileNotFound, $"File '{id}' was not found or was not uploaded.");
        }

        return await ResolveAsync(store, tenantId, fileId, cancellationToken);
    }

    public static async Task<DocumentRef?> ResolveAsync(
        IHrDocumentStore store, Guid tenantId, Guid? fileId, CancellationToken cancellationToken)
    {
        if (fileId is not { } id)
        {
            return null;
        }

        var file = await store.CompleteAsync(tenantId, id, cancellationToken);
        return file.State switch
        {
            HrDocumentState.Available => new DocumentRef(id, file.FileName ?? string.Empty),
            HrDocumentState.Rejected => throw new HrDomainException(
                HrErrorCodes.FileRejected, "The file was rejected by the security checks. Upload another one."),
            _ => throw new HrDomainException(HrErrorCodes.FileNotFound, $"File '{id}' was not found or was not uploaded."),
        };
    }
}
