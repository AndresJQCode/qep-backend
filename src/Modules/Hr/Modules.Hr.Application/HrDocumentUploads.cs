using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// El cuerpo común de abrir la subida de un PDF de Hr, ya autorizado: cada caso de uso pide antes sus propios permisos. Un nombre en
/// blanco o sin <c>.pdf</c>, otro tipo o un tamaño fuera de 1 byte a 10 MB se rechaza con <c>hr.file.invalid</c>, sin llamar a Storage.
/// </summary>
internal static class HrDocumentUploads
{
    public static async Task<HrUploadSessionDto> OpenAsync(
        IHrDocumentStore store, Guid tenantId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken)
    {
        if (!HrDocumentPolicy.IsValidDeclaration(fileName, mimeType, sizeBytes))
        {
            throw new HrDomainException(HrErrorCodes.FileInvalid, HrDocumentPolicy.InvalidDeclarationDetail);
        }

        var session = await store.OpenUploadAsync(tenantId, fileName.Trim(), HrDocumentPolicy.MimeType, sizeBytes, cancellationToken);
        return new HrUploadSessionDto(session.FileId, session.UploadUrl.AbsoluteUri, session.Headers);
    }
}
