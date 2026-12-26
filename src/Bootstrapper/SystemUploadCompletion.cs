using Modules.Storage.Application;
using Modules.Storage.Domain;

namespace Bootstrapper;

/// <summary>Lo que responde un adaptador por cada forma en que termina una subida de sistema.</summary>
internal sealed record SystemUploadAnswers<T>(T Available, T NotUploaded, T Rejected, T NotFound);

/// <summary>El único sitio donde los adaptadores completan una subida de sistema y traducen <see cref="SystemUploadOutcome"/>
/// (tarjeta 731): un resultado desconocido es «no existe».</summary>
internal static class SystemUploadCompletion
{
    public static async Task<T> CompleteAsync<T>(
        this IStorageSystemUploads uploads, Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId,
        SystemUploadAnswers<T> answers, CancellationToken cancellationToken) =>
        (await uploads.CompleteAsync(tenantId, fileId, ownerType, ownerId, cancellationToken)).Outcome switch
        {
            SystemUploadOutcome.Available => answers.Available,
            SystemUploadOutcome.ObjectMissing => answers.NotUploaded,
            SystemUploadOutcome.Rejected => answers.Rejected,
            _ => answers.NotFound,
        };

    /// <summary>La variante de quien responde con lo que Storage verificó: completada, lee el archivo; el que ya no está es «no existe».</summary>
    public static async Task<T> CompleteWithFileAsync<T>(
        this IStorageSystemUploads uploads, Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId,
        Func<SystemFileInfo, T> available, T notUploaded, T rejected, T notFound, CancellationToken cancellationToken)
    {
        var outcome = await uploads.CompleteAsync(
            tenantId, fileId, ownerType, ownerId,
            new SystemUploadAnswers<SystemUploadOutcome>(
                SystemUploadOutcome.Available, SystemUploadOutcome.ObjectMissing, SystemUploadOutcome.Rejected, SystemUploadOutcome.NotFound),
            cancellationToken);
        if (outcome == SystemUploadOutcome.ObjectMissing)
        {
            return notUploaded;
        }

        if (outcome == SystemUploadOutcome.Rejected)
        {
            return rejected;
        }

        return outcome == SystemUploadOutcome.Available
            && await uploads.FindAvailableAsync(tenantId, fileId, ownerType, ownerId, cancellationToken) is { } file
            ? available(file)
            : notFound;
    }
}
