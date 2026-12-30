using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// Todo <c>documentFileId</c> de una escritura completa la subida <b>antes</b> de tocar el agregado: un archivo inexistente, ajeno o
/// sin subir es 422 <c>hr.file.not_found</c>, uno rechazado por el pipeline es 422 <c>hr.file.rejected</c>, y en ninguno se escribe nada.
/// </summary>
internal static class HrDocumentAttachment
{
    /// <summary>
    /// El archivo inexistente, el sin subir, el que ya usa otro registro y, en el alta, el que es también el PDF del contrato responden
    /// con este mismo error antes de guardar: si alguno se distinguiera, la respuesta revelaría que el archivo existe. La carrera que
    /// decide el índice único al guardar la traduce <c>HrUnitOfWork</c>, con el mismo código y un texto sin id.
    /// </summary>
    public static HrDomainException NotFound(Guid id) =>
        new(HrErrorCodes.FileNotFound, $"File '{id}' was not found or was not uploaded.");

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
            throw NotFound(id);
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
            _ => throw NotFound(id),
        };
    }
}
