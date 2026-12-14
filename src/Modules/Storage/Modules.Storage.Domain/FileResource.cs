namespace Modules.Storage.Domain;

/// <summary>
/// El registro lógico en QEP de un archivo o recurso binario; el objeto físico vive en
/// almacenamiento de objetos compatible con S3 (ADR 0020) en <see cref="StorageKey"/>. La
/// metadata está acotada al tenant. El ciclo de subida es PendingUpload → PendingScan →
/// Available (o Quarantined); sólo los Available se descargan; el borrado lógico precede al purgado.
/// </summary>
public sealed class FileResource
{
    private readonly List<FileVariant> _variants = [];

    // Mismo tope que FileUploadPolicy y que la columna name (StorageDbContext): un nombre que lo pase
    // no se podría guardar.
    private const int MaxNameLength = 260;

    private FileResource()
    {
    }

    private FileResource(
        FileResourceId id,
        Guid tenantId,
        Guid ownerId,
        FileOwnerType ownerType,
        string name,
        string mimeType,
        long declaredSizeBytes,
        string storageKey,
        DateTimeOffset createdAt)
    {
        Id = id;
        TenantId = tenantId;
        OwnerId = ownerId;
        OwnerType = ownerType;
        Name = name;
        MimeType = mimeType;
        SizeBytes = declaredSizeBytes;
        StorageKey = storageKey;
        Status = FileResourceStatus.PendingUpload;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    public FileResourceId Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid OwnerId { get; private set; }

    public FileOwnerType OwnerType { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string MimeType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public string StorageKey { get; private set; } = string.Empty;

    public string? Checksum { get; private set; }

    public string? Category { get; private set; }

    public string[] Tags { get; private set; } = [];

    public string? PublicStorageKey { get; private set; }

    public DateTimeOffset? PublishedAt { get; private set; }

    public bool IsPublic => PublicStorageKey is not null;

    public IReadOnlyCollection<FileVariant> Variants => _variants.AsReadOnly();

    public FileResourceStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public static FileResource CreatePendingUpload(
        FileResourceId id,
        Guid tenantId,
        Guid ownerId,
        FileOwnerType ownerType,
        string name,
        string mimeType,
        long declaredSizeBytes,
        string storageKey,
        DateTimeOffset createdAt) =>
        new(
            id,
            tenantId,
            ownerId,
            ownerType,
            name,
            mimeType,
            declaredSizeBytes,
            storageKey,
            createdAt);

    // Se llama después de que el cliente hace PUT del objeto. Verifica el tamaño almacenado y
    // registra el checksum, y después pasa a PendingScan. Las entradas idempotentes se rechazan:
    // completar sólo aplica a un recurso PendingUpload.
    public void CompleteUpload(string checksum, long verifiedSizeBytes, DateTimeOffset occurredAt)
    {
        if (Status is not FileResourceStatus.PendingUpload)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "Upload can only be completed for a resource that is pending upload.");
        }

        if (verifiedSizeBytes <= 0)
        {
            throw new StorageDomainException(
                "storage.file.empty",
                "The uploaded object is empty or missing.");
        }

        Checksum = checksum;
        SizeBytes = verifiedSizeBytes;
        Status = FileResourceStatus.PendingScan;
        UpdatedAt = occurredAt;
    }

    public void MarkClean(DateTimeOffset occurredAt)
    {
        RequireStatus(FileResourceStatus.PendingScan);
        Status = FileResourceStatus.Available;
        UpdatedAt = occurredAt;
    }

    public void Promote(string finalStorageKey, DateTimeOffset occurredAt)
    {
        RequireStatus(FileResourceStatus.PendingScan);
        if (string.IsNullOrWhiteSpace(finalStorageKey))
        {
            throw new StorageDomainException(
                "storage.file.final_key_required",
                "A final storage key is required.");
        }

        StorageKey = finalStorageKey;
        Status = FileResourceStatus.Available;
        UpdatedAt = occurredAt;
    }

    public void Quarantine(DateTimeOffset occurredAt)
    {
        RequireStatus(FileResourceStatus.PendingScan);
        Status = FileResourceStatus.Quarantined;
        UpdatedAt = occurredAt;
    }

    public void SoftDelete(DateTimeOffset occurredAt)
    {
        // Spec 2026-11-26, «Por qué Deleted y sin migración»: un HrDocument sólo pasa a Deleted por la marca de HrDocumentPurge
        // (BeginHrDocumentPurge). Un camino que suelte un PDF de Hr pasa por hr.employee.documents-released.v1, nunca por acá.
        if (OwnerType is FileOwnerType.HrDocument)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "An HR document is only removed through the HR document release.");
        }

        if (Status is FileResourceStatus.Deleted or FileResourceStatus.Purged)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "The resource is already deleted.");
        }

        Status = FileResourceStatus.Deleted;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    public void PurgeAbandonedUpload(DateTimeOffset occurredAt)
    {
        RequireStatus(FileResourceStatus.PendingUpload);
        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-09-16, D7 y D8: la imagen de un comprobante se reemplaza por su versión procesada
    // antes de quedar Available, en la misma clave de staging (D4). El nombre conserva la base y
    // toma la extensión del contenido nuevo, para que una descarga desde la app baje con la que
    // corresponde.
    public void ReplaceContentWithProcessedImage(
        string mimeType,
        string extension,
        string checksum,
        long sizeBytes,
        DateTimeOffset occurredAt)
    {
        // Spec 2026-11-18: una imagen de chatbot por encima de 5 MB (el tope de Meta por link) también se reemplaza por su versión
        // comprimida. Spec 2026-12-03, R1: y la de todo dueño con perfil de imagen (ProcessedImageOwners).
        if (!ProcessedImageOwners.Includes(OwnerType))
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "Only a file whose owner has an image profile can be replaced by its processed image.");
        }

        RequireStatus(FileResourceStatus.PendingScan);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        ArgumentException.ThrowIfNullOrWhiteSpace(checksum);
        if (sizeBytes <= 0)
        {
            throw new StorageDomainException(
                "storage.file.empty",
                "The uploaded object is empty or missing.");
        }

        var normalizedExtension = "." + extension.TrimStart('.').ToLowerInvariant();
        var baseName = Path.GetFileNameWithoutExtension(Name);
        var maxBaseLength = MaxNameLength - normalizedExtension.Length;
        Name = (baseName.Length > maxBaseLength ? baseName[..maxBaseLength] : baseName)
            + normalizedExtension;
        MimeType = mimeType;
        Checksum = checksum;
        SizeBytes = sizeBytes;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-09-16, D9 y D10: registra que el comprobante ya vive en el bucket público. No es
    // Publish, que sólo acepta imágenes y protege el endpoint de publicación: acá entra un PDF (D1).
    // Idempotente con la misma clave, porque PaymentProofMoveWorker puede reintentar un mensaje.
    public void MoveToPublic(string publicStorageKey, DateTimeOffset occurredAt)
    {
        RequirePaymentProof();
        RequireStatus(FileResourceStatus.Available);
        if (string.IsNullOrWhiteSpace(publicStorageKey))
        {
            throw new StorageDomainException(
                "storage.file.public_key_required",
                "A public storage key is required.");
        }

        if (PublicStorageKey is not null)
        {
            if (string.Equals(PublicStorageKey, publicStorageKey, StringComparison.Ordinal))
            {
                return;
            }

            throw new StorageDomainException(
                "storage.file.invalid_state",
                "The payment proof was already moved to another public key.");
        }

        PublicStorageKey = publicStorageKey;
        PublishedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-09-16, D11: un comprobante que nadie adjuntó se purga como una subida abandonada.
    // Uno ya movido no: su copia pública está enlazada en un Excel.
    public void PurgeUnattachedPaymentProof(DateTimeOffset occurredAt)
    {
        RequirePaymentProof();
        RequireStatus(FileResourceStatus.Available);
        if (PublicStorageKey is not null)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "A payment proof already moved to the public bucket cannot be purged.");
        }

        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-09-16, D19: un comprobante que su pedido soltó —se reemplazó o se quitó— se purga, esté
    // movido o no. Quien llama ya borró su objeto (el público si se movió, el de staging/ si no).
    // PublicStorageKey se conserva como registro de dónde estuvo: un recurso Purged no se descarga ni se
    // vuelve a adjuntar.
    public void PurgeDetachedPaymentProof(DateTimeOffset occurredAt)
    {
        RequirePaymentProof();
        RequireStatus(FileResourceStatus.Available);
        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-11-08, «Liberación de imágenes»: se purga la imagen que ninguna galería referencia,
    // sea de un producto eliminado o de una foto que el PUT quitó de la galería. La llama
    // ProductImageReleaseProcessor en memoria, antes de borrar los objetos de R2; el estado se guarda
    // sólo si esos borrados salen bien. La copia pública la retira FilePublication.UnpublishAsync, que
    // también limpia PublicStorageKey: un recurso Purged no conserva URL pública, no se descarga ni se
    // vuelve a adjuntar.
    public void PurgeReleasedProductImage(DateTimeOffset occurredAt)
    {
        RequireProductImage();
        RequireStatus(FileResourceStatus.Available);
        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-11-26, «Por cada id», paso 3: la marca de la purga del PDF que Hr soltó. HrDocumentPurge la confirma antes de la segunda
    // pregunta y de R2: desde ese commit, un adjunto que lea Storage no lo encuentra (hr.file.not_found). Un HrDocument sólo pasa a
    // Deleted por esta marca (SoftDelete lo rechaza), así que Deleted en un HrDocument siempre significa «marcado para purgar».
    public void BeginHrDocumentPurge(DateTimeOffset occurredAt)
    {
        RequireHrDocument();
        RequireStatus(FileResourceStatus.Available);
        Status = FileResourceStatus.Deleted;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-11-26, «Por cada id», paso 4: un adjunto de Hr se cruzó con la marca. HrDocumentPurge sólo lo llama bajo el candado y
    // después de comprobar con StatAsync que el objeto sigue en R2: ninguna fila vuelve a Available sin su objeto. Sólo un HrDocument
    // marcado (Deleted, que para un HrDocument es la marca de la purga).
    public void RestoreHrDocument(DateTimeOffset occurredAt)
    {
        RequireHrDocument();
        RequireStatus(FileResourceStatus.Deleted);
        Status = FileResourceStatus.Available;
        DeletedAt = null;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-11-26, «Por cada id», paso 4: se purga el PDF que Hr soltó, con la marca Deleted ya confirmada, después de la segunda
    // pregunta a IHrDocumentReferences y de borrar los objetos de R2 (o, si un intento anterior ya los borró, aunque Hr lo nombre).
    // Sólo un HrDocument marcado: cualquier otro dueño o estado se rechaza, para que un aviso equivocado no purgue nada ajeno.
    public void PurgeReleasedHrDocument(DateTimeOffset occurredAt)
    {
        RequireHrDocument();
        RequireStatus(FileResourceStatus.Deleted);
        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Soporte fase 3 (plan F36): el adjunto del formulario público que ningún ticket reclamó a tiempo se purga. Lo llama el barrido de
    // staging después de preguntar a las sondas; quien llama borra antes los objetos (el final y sus variantes).
    public void PurgeUnclaimedSupportAttachment(DateTimeOffset occurredAt)
    {
        if (OwnerType is not FileOwnerType.SupportTicket)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                $"Expected a {FileOwnerType.SupportTicket} resource but it was {OwnerType}.");
        }

        RequireStatus(FileResourceStatus.Available);
        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    // Spec 2026-12-14 (incapacidades y licencias): el Soporte de la incapacidad que ninguna Solicitud nombra se purga. Lo llama el barrido
    // diario bajo candado; quien llama borra antes los objetos. Vale para cualquier estado vivo (sin subir, a medio revisar, en
    // cuarentena o disponible): es dato de salud.
    public void PurgeUnreferencedLeaveAttachment(DateTimeOffset occurredAt)
    {
        if (OwnerType is not FileOwnerType.LeaveAttachment)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                $"Expected a {FileOwnerType.LeaveAttachment} resource but it was {OwnerType}.");
        }

        if (Status is FileResourceStatus.Deleted or FileResourceStatus.Purged)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "The resource is already deleted.");
        }

        Status = FileResourceStatus.Purged;
        DeletedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    public void UpdateMetadata(
        string? category,
        IEnumerable<string>? tags,
        DateTimeOffset occurredAt)
    {
        if (Status is FileResourceStatus.Deleted or FileResourceStatus.Purged)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                "Metadata cannot be changed on a deleted resource.");
        }

        var normalizedCategory = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        if (normalizedCategory?.Length > 80)
        {
            throw new StorageDomainException(
                "storage.file.category_too_long",
                "The category cannot exceed 80 characters.");
        }

        var normalizedTags = (tags ?? [])
            .Select(tag => tag?.Trim().ToLowerInvariant())
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalizedTags.Length > 10 || normalizedTags.Any(tag => tag.Length > 40))
        {
            throw new StorageDomainException(
                "storage.file.tags_invalid",
                "A file can have up to 10 tags of 40 characters each.");
        }

        Category = normalizedCategory;
        Tags = normalizedTags;
        UpdatedAt = occurredAt;
    }

    public void AddVariant(
        string name,
        string storageKey,
        string mimeType,
        int width,
        int height,
        long sizeBytes)
    {
        RequireStatus(FileResourceStatus.PendingScan);
        if (_variants.Any(variant => string.Equals(variant.Name, name, StringComparison.Ordinal)))
        {
            throw new StorageDomainException(
                "storage.file.variant_exists",
                $"The variant '{name}' already exists.");
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(storageKey) ||
            string.IsNullOrWhiteSpace(mimeType) || width <= 0 || height <= 0 || sizeBytes <= 0)
        {
            throw new StorageDomainException(
                "storage.file.variant_invalid",
                "The generated file variant is invalid.");
        }

        _variants.Add(new FileVariant(Id, name, storageKey, mimeType, width, height, sizeBytes));
    }

    public FileVariant GetVariant(string name) =>
        _variants.FirstOrDefault(variant =>
            string.Equals(variant.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new StorageDomainException(
            "storage.file.variant_not_found",
            $"The variant '{name}' does not exist for this file.");

    public void Publish(string publicStorageKey, DateTimeOffset occurredAt)
    {
        EnsureDownloadable();
        // Spec 2026-11-18: el multimedia de un chatbot se manda por link (video, audio, documento), así que se publica cualquier tipo
        // que su política aceptó. Para cualquier otro dueño, sólo imágenes.
        if (OwnerType is not FileOwnerType.ChatbotMedia
            && !MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new StorageDomainException(
                "storage.file.public_image_required",
                "Only images can be published.");
        }

        if (string.IsNullOrWhiteSpace(publicStorageKey))
        {
            throw new StorageDomainException(
                "storage.file.public_key_required",
                "A public storage key is required.");
        }

        PublicStorageKey = publicStorageKey;
        PublishedAt = occurredAt;
        UpdatedAt = occurredAt;
    }

    public void Unpublish(DateTimeOffset occurredAt)
    {
        PublicStorageKey = null;
        PublishedAt = null;
        UpdatedAt = occurredAt;
    }

    /// <summary>Cuánto se puede descargar una exportación generada por el servidor (WMS, clientes, productos, proveedores) desde su creación. El bucket borra el objeto bajo <c>exports/</c> a los
    /// dos días (regla de lifecycle, README «Reportes exportados»): la fila sobrevive al objeto, y sin este tope el enlace emitido
    /// después apuntaría a un objeto que ya no está.</summary>
    public static readonly TimeSpan ExportDownloadWindow = TimeSpan.FromHours(24);

    public void EnsureNotExpired(DateTimeOffset now)
    {
        if (ServerGeneratedFiles.Includes(OwnerType) && now - CreatedAt > ExportDownloadWindow)
        {
            throw new StorageDomainException(
                "storage.file.expired",
                "The export has expired. Request it again.");
        }
    }

    // Sólo a un recurso Available se le emite una URL de descarga (invariante de la capacidad).
    public void EnsureDownloadable()
    {
        if (Status is not FileResourceStatus.Available)
        {
            throw new StorageDomainException(
                "storage.file.not_available",
                "Only an available resource can be downloaded.");
        }
    }

    private void RequirePaymentProof()
    {
        if (OwnerType is not FileOwnerType.PaymentProof)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                $"Expected a {FileOwnerType.PaymentProof} resource but it was {OwnerType}.");
        }
    }

    private void RequireProductImage()
    {
        if (OwnerType is not FileOwnerType.Product)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                $"Expected a {FileOwnerType.Product} resource but it was {OwnerType}.");
        }
    }

    private void RequireHrDocument()
    {
        if (OwnerType is not FileOwnerType.HrDocument)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                $"Expected a {FileOwnerType.HrDocument} resource but it was {OwnerType}.");
        }
    }

    private void RequireStatus(FileResourceStatus expected)
    {
        if (Status != expected)
        {
            throw new StorageDomainException(
                "storage.file.invalid_state",
                $"Expected the resource to be {expected} but it was {Status}.");
        }
    }
}
