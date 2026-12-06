using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Storage.Domain;

namespace Modules.Storage.Application;

/// <summary>
/// El núcleo de completar una subida, común al handler de la consola (<see cref="CompleteUploadHandler"/>) y a la subida sin miembro
/// (<see cref="StorageSystemUploads"/>, plan F31 de Soporte fase 3). Quien llama ya autorizó, cargó el recurso de su tenant y pasó el
/// guard de módulo; acá van, en este orden, el stat del objeto, el tamaño, los magic bytes, el antivirus, la imagen optimizada
/// según el perfil del dueño, las variantes o el comprobante, la promoción, la auditoría y el guardado. No conoce al llamador: con
/// <c>actorId</c> la auditoría sale a nombre de esa persona y sin él, de sistema. Lanza las mismas excepciones que lanzaba el handler,
/// que es el contrato de la consola.
/// </summary>
internal sealed class UploadCompletion(
    IObjectStorage objectStorage,
    IFileContentInspector contentInspector,
    IImageVariantGenerator imageVariantGenerator,
    IUploadedImageProcessor uploadedImageProcessor,
    IChatbotMediaProcessing chatbotMediaProcessing,
    IFileScanner scanner,
    IStorageUnitOfWork unitOfWork,
    IStorageAuditPublisher auditPublisher,
    IClock clock)
{
    public async Task CompleteAsync(FileResource resource, Guid? actorId, CancellationToken cancellationToken)
    {
        var stored = await objectStorage.StatAsync(resource.StorageKey, cancellationToken)
            ?? throw new PreconditionRequiredException(
                "storage.object.missing",
                "The object has not been uploaded to storage yet.");

        var now = clock.UtcNow;
        var declaredSizeBytes = resource.SizeBytes;
        var stagingKey = resource.StorageKey;
        // Revisión final de la spec 2026-12-03: si un intento anterior reemplazó staging por lo procesado y falló antes de guardar, la
        // fila vuelve con el tamaño declarado y staging trae otro. El marcador que sólo escribe el servidor dice si es su propia salida.
        var resumed = stored.SizeBytes != declaredSizeBytes
            ? await FindProcessedMarkerAsync(stagingKey, stored, cancellationToken)
            : null;
        resource.CompleteUpload(stored.Checksum, stored.SizeBytes, now);

        // El tamaño guardado tiene que ser el declarado: la URL firmada no lo acota, y el declarado ya pasó por el tope de quien abrió
        // la sesión (25 MB en la consola, el suyo en una subida sin miembro). El techo es el del dueño: 100 MB para un ChatbotMedia.
        if ((resumed is null && stored.SizeBytes != declaredSizeBytes)
            || stored.SizeBytes > FileUploadPolicy.MaxSizeBytesFor(resource.OwnerType))
        {
            resource.Quarantine(now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw new StorageDomainException(
                "storage.file.size_invalid",
                "The uploaded object exceeds the maximum allowed size.");
        }

        if (resumed is not null)
        {
            resource.ReplaceContentWithProcessedImage(resumed.MimeType, resumed.Extension, stored.Checksum, stored.SizeBytes, now);
        }

        var content = await objectStorage.DownloadAsync(stagingKey, cancellationToken);
        if (!ContentMatches(resource, content))
        {
            resource.Quarantine(now);
            Audit(resource, actorId, "storage.file.rejected", "content_type_mismatch", now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw new StorageDomainException(
                "storage.file.content_mismatch",
                "The file content does not match its declared type.");
        }

        // Ya procesada (reintento): no se vuelve a procesar, que recomprimiría lo comprimido.
        var processedInStaging = resumed is not null;
        string? promotedStagingKey = null;
        var verdict = await scanner.ScanAsync(content, cancellationToken);
        if (verdict is FileScanResult.Clean && resource.OwnerType is FileOwnerType.PaymentProof)
        {
            // Spec 2026-09-16, D4 y D8: un comprobante no se promueve a files/ ni lleva miniatura; espera en staging/ hasta que se
            // adjunta a un pedido. Si es imagen se reemplaza ahí mismo por su versión procesada (D7); un PDF queda tal cual (D1).
            if (!processedInStaging && uploadedImageProcessor.Supports(resource.OwnerType, resource.MimeType))
            {
                var processed = await ProcessImageAsync(resource, actorId, content, now, cancellationToken);
                cancellationToken = CancellationToken.None;
                await ReplaceInStagingAsync(resource, actorId, processed.Content, processed.MimeType, processed.Extension, now);
                processedInStaging = true;
            }

            resource.MarkClean(now);
        }
        else if (verdict is FileScanResult.Clean)
        {
            var promotedChecksum = stored.Checksum;
            if (!processedInStaging && NeedsShrinking(resource, content))
            {
                var shrunk = await ShrinkChatbotImageAsync(resource, actorId, content, now, cancellationToken);
                cancellationToken = CancellationToken.None;
                promotedChecksum = await ReplaceInStagingAsync(
                    resource, actorId, shrunk.Content, shrunk.MimeType, shrunk.Extension, now);
                content = shrunk.Content;
                processedInStaging = true;
            }
            else if (!processedInStaging && uploadedImageProcessor.Supports(resource.OwnerType, resource.MimeType))
            {
                // Spec 2026-12-03, R1: la imagen de un dueño con perfil se optimiza antes de la miniatura, que sale de lo optimizado.
                var processed = await ProcessImageAsync(resource, actorId, content, now, cancellationToken);
                cancellationToken = CancellationToken.None;
                promotedChecksum = await ReplaceInStagingAsync(
                    resource, actorId, processed.Content, processed.MimeType, processed.Extension, now);
                content = processed.Content;
                processedInStaging = true;
            }

            var finalKey = StorageKey.FinalFor(resource.TenantId, resource.Id, resource.CreatedAt);
            IReadOnlyList<GeneratedFileVariant> variants;
            try
            {
                variants = imageVariantGenerator.Supports(resource.MimeType)
                    ? await imageVariantGenerator.GenerateAsync(resource.OwnerType, content, cancellationToken)
                    : [];
            }
            catch (StorageDomainException)
            {
                await QuarantineUnprocessableImageAsync(resource, actorId, now, cancellationToken);
                throw;
            }
            await objectStorage.PromoteAsync(
                stagingKey, finalKey, promotedChecksum, cancellationToken);
            foreach (var variant in variants)
            {
                var variantKey = StorageKey.VariantFor(
                    finalKey, variant.Name, variant.Extension);
                await objectStorage.UploadAsync(
                    variantKey,
                    variant.Content,
                    variant.MimeType,
                    cancellationToken);
                resource.AddVariant(
                    variant.Name,
                    variantKey,
                    variant.MimeType,
                    variant.Width,
                    variant.Height,
                    variant.Content.LongLength);
            }
            resource.Promote(finalKey, now);
            promotedStagingKey = stagingKey;
        }
        else
        {
            resource.Quarantine(now);
        }

        Audit(resource, actorId, "storage.file.uploaded", verdict is FileScanResult.Clean ? "success" : "quarantined", now);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (promotedStagingKey is not null)
        {
            await objectStorage.DeleteAsync(promotedStagingKey, cancellationToken);
        }

        if (processedInStaging)
        {
            await objectStorage.DeleteAsync(StorageKey.ProcessedMarkerFor(stagingKey), cancellationToken);
        }
    }

    // Spec 2026-11-18: el inspector de la consola no conoce video ni audio. Un ChatbotMedia lo revisa el sniffer de Mensajería (por el
    // puerto) con su cabecera y la extensión del nombre; cualquier otro dueño, el inspector de siempre.
    private bool ContentMatches(FileResource resource, byte[] content) =>
        resource.OwnerType is FileOwnerType.ChatbotMedia
            ? chatbotMediaProcessing.Matches(resource.Name, content.AsSpan(0, Math.Min(64, content.Length)))
            : contentInspector.Matches(resource.Name, resource.MimeType, content);

    // Spec 2026-11-18 y revisión del bloque A: toda imagen de chatbot se recomprime antes de promover, no sólo la de más de 5 MB (lo que Meta
    // baja por link): así el EXIF, GPS incluido, nunca llega a la URL pública. Es lo que hace Mensajería con cada imagen de un asesor.
    private static bool NeedsShrinking(FileResource resource, byte[] content) =>
        resource.OwnerType is FileOwnerType.ChatbotMedia
        && resource.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
        && content.LongLength > 0;

    // La imagen comprimida reemplaza a la original en la misma clave de staging, como un comprobante (D7): de ahí sale a variantes y a
    // la promoción. Ilegible = cuarentena, igual que una imagen que el generador de variantes no puede leer.
    private async Task<ProcessedChatbotImage> ShrinkChatbotImageAsync(
        FileResource resource,
        Guid? actorId,
        byte[] content,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var processed = await chatbotMediaProcessing.ShrinkAsync(content, cancellationToken);
        // Una que ni comprimida cabe en los 5 MB de Meta no se podría mandar: se trata como una imagen que no se puede procesar.
        if (processed is null || processed.Content.LongLength > FileUploadPolicy.ChatbotMediaLinkImageMaxBytes)
        {
            await QuarantineUnprocessableImageAsync(resource, actorId, now, cancellationToken);
            throw new StorageDomainException(
                "storage.image.invalid",
                "The uploaded image could not be decoded.");
        }

        return processed;
    }

    // Una imagen que el motor no puede leer (o de más de 40 MP) deja el recurso en cuarentena y sale con el código del motor.
    private async Task<ProcessedImage> ProcessImageAsync(
        FileResource resource,
        Guid? actorId,
        byte[] content,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            return await uploadedImageProcessor.ProcessAsync(resource.OwnerType, content, cancellationToken);
        }
        catch (StorageDomainException)
        {
            await QuarantineUnprocessableImageAsync(resource, actorId, now, cancellationToken);
            throw;
        }
    }

    // La imagen procesada reemplaza a la original en la misma clave de staging (D7), sea comprobante, chatbot o dueño con perfil.
    // Desde acá hasta el guardado no corta el token del cliente: staging ya no es lo que dice la fila.
    // Primero el marcador (una clave que sólo escribe el servidor, sin URL firmada) con el checksum, el tamaño, el tipo y la extensión
    // de lo que se va a subir: si algo falla antes de guardar, el reintento reconoce en staging su propia salida (FindProcessedMarker).
    // El checksum que informa el almacenamiento tiene que ser el de lo que el servidor subió: la URL firmada de staging sigue viva, y si
    // un cliente reescribió la clave en el medio se promovería (PromoteAsync casa contra este checksum) un contenido que no pasó por el
    // optimizador ni por el antivirus. Entonces no se promueve: cuarentena, como un contenido que no es lo que dice.
    private async Task<string> ReplaceInStagingAsync(
        FileResource resource,
        Guid? actorId,
        byte[] content,
        string mimeType,
        string extension,
        DateTimeOffset now)
    {
        var expectedChecksum = objectStorage.ChecksumOf(content);
        var marker = new ProcessedMarker(expectedChecksum, content.LongLength, mimeType, extension);
        await objectStorage.UploadAsync(
            StorageKey.ProcessedMarkerFor(resource.StorageKey),
            JsonSerializer.SerializeToUtf8Bytes(marker),
            "application/json",
            CancellationToken.None);
        await objectStorage.UploadAsync(resource.StorageKey, content, mimeType, CancellationToken.None);
        var replaced = await objectStorage.StatAsync(resource.StorageKey, CancellationToken.None)
            ?? throw new PreconditionRequiredException(
                "storage.object.missing",
                "The object has not been uploaded to storage yet.");
        if (!string.Equals(replaced.Checksum, expectedChecksum, StringComparison.OrdinalIgnoreCase)
            || replaced.SizeBytes != content.LongLength)
        {
            resource.Quarantine(now);
            Audit(resource, actorId, "storage.file.rejected", "content_type_mismatch", now);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            throw new StorageDomainException(
                "storage.file.content_mismatch",
                "The file content does not match its declared type.");
        }

        resource.ReplaceContentWithProcessedImage(mimeType, extension, replaced.Checksum, replaced.SizeBytes, now);
        return replaced.Checksum;
    }

    // El marcador de un reemplazo anterior que no llegó a guardarse, si staging trae exactamente lo que ese reemplazo subió (mismo
    // checksum y mismo tamaño). Cualquier otra cosa (sin marcador, ilegible o con otro contenido en staging) es null, y el tamaño
    // distinto del declarado se trata como siempre.
    private async Task<ProcessedMarker?> FindProcessedMarkerAsync(
        string stagingKey,
        StoredObject stored,
        CancellationToken cancellationToken)
    {
        var markerKey = StorageKey.ProcessedMarkerFor(stagingKey);
        if (await objectStorage.StatAsync(markerKey, cancellationToken) is null)
        {
            return null;
        }

        ProcessedMarker? marker;
        try
        {
            marker = JsonSerializer.Deserialize<ProcessedMarker>(await objectStorage.DownloadAsync(markerKey, cancellationToken));
        }
        catch (JsonException)
        {
            return null;
        }

        return marker is not null
            && marker.SizeBytes == stored.SizeBytes
            && string.Equals(marker.Checksum, stored.Checksum, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(marker.MimeType)
            && !string.IsNullOrWhiteSpace(marker.Extension)
                ? marker
                : null;
    }

    private async Task QuarantineUnprocessableImageAsync(
        FileResource resource,
        Guid? actorId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        resource.Quarantine(now);
        Audit(resource, actorId, "storage.file.rejected", "image_processing_failed", now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    // Con persona, la auditoría de siempre; sin ella, la de sistema (actor vacío, como los barridos de Storage).
    private void Audit(FileResource resource, Guid? actorId, string action, string outcome, DateTimeOffset now)
    {
        if (actorId is { } actor)
        {
            auditPublisher.Publish(resource.TenantId, actor, action, resource.Id.ToString(), outcome, now);
        }
        else
        {
            auditPublisher.PublishSystem(resource.TenantId, action, "file", resource.Id.ToString(), outcome, now);
        }
    }

    /// <summary>Lo que un reemplazo en staging subió, para reconocerlo en un reintento.</summary>
    private sealed record ProcessedMarker(string Checksum, long SizeBytes, string MimeType, string Extension);
}
