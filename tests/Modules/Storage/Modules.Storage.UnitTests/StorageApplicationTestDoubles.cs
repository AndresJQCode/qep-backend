using BuildingBlocks.Application;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Storage.UnitTests;

// Dobles de los puertos de Storage.Application, a mano y sin librería de mocking, como el resto del
// repositorio: devuelven lo sembrado y anotan lo que reciben.

internal sealed class InMemoryFileResourceRepository(params FileResource[] resources) : IFileResourceRepository
{
    public void Add(FileResource resource) => throw new NotSupportedException();

    public Task<FileResource?> GetAsync(FileResourceId id, CancellationToken cancellationToken) =>
        Task.FromResult(resources.FirstOrDefault(resource => resource.Id == id));

    // Ningún handler de Storage lee en lote: lo usa sólo el composition root.
    public Task<IReadOnlyList<FileResource>> ListByIdsAsync(
        IReadOnlyCollection<FileResourceId> ids, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>Lo que el handler pidió excluir en la última búsqueda (spec 2026-10-07). El filtro
    /// es SQL y lo cubre integración; acá se fija qué le pide el handler al repositorio.</summary>
    public IReadOnlyCollection<FileOwnerType>? LastExcludedOwnerTypes { get; private set; }

    public Task<(IReadOnlyList<FileResource> Items, int TotalCount)> SearchAsync(
        Guid tenantId,
        string? search,
        FileResourceStatus? status,
        string? kind,
        string? category,
        string? tag,
        FileOwnerFilter? owner,
        IReadOnlyCollection<FileOwnerType> excludedOwnerTypes,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        LastExcludedOwnerTypes = excludedOwnerTypes;
        // Todo lo sembrado, sin filtrar: los filtros son SQL y los cubre integración.
        return Task.FromResult<(IReadOnlyList<FileResource>, int)>((resources, resources.Length));
    }
}

/// <summary>El bucket privado: sólo firma descargas, con la clave a la vista para que la prueba vea
/// qué se firmó.</summary>
internal sealed class SigningObjectStorage : IObjectStorage
{
    public const string SignedBaseUrl = "https://r2.test";

    public Task<Uri> CreatePresignedUploadUrlAsync(
        string key, string contentType, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Uri> CreatePresignedDownloadUrlAsync(
        string key, string? downloadFileName, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"{SignedBaseUrl}/{key}?signature=test"));

    public Task<Uri> CreatePresignedDownloadUrlAsync(
        string key, TimeSpan expiry, string? downloadFileName, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public string ChecksumOf(byte[] content) => throw new NotSupportedException();

    public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task PromoteAsync(
        string sourceKey, string destinationKey, string expectedChecksum, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task UploadAsync(
        string key, byte[] content, string contentType, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task UploadAsync(
        string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>El bucket público: sólo arma URLs.</summary>
internal sealed class FixedPublicObjectStorage : IPublicObjectStorage
{
    public Task UploadAsync(string publicKey, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) => Task.CompletedTask;

    public const string BaseUrl = "https://assets-qep.example.co";

    public bool IsConfigured => true;

    public Task CopyFromPrivateAsync(string privateKey, string publicKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task DeleteAsync(string publicKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> ExistsAsync(string publicKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public string GetUrl(string publicKey) => $"{BaseUrl}/{publicKey}";

    public Task<PublicObjectPage> ListAsync(
        string prefix, string? continuationToken, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

internal sealed class CountingStorageUnitOfWork : IStorageUnitOfWork
{
    public int Saves { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        return Task.FromResult(1);
    }
}

internal sealed class RecordingStorageAuditPublisher : IStorageAuditPublisher
{
    public List<string> Actions { get; } = [];

    /// <summary>Lo que se publicó como el sistema, completo: la acción sola no dice por qué ni sobre qué.</summary>
    public List<(Guid? TenantId, string Action, string ResourceType, string ResourceId, string Outcome)> SystemEntries { get; } = [];

    public void Publish(
        Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
        Actions.Add(action);

    public void PublishSystem(
        Guid? tenantId, string action, string resourceType, string resourceId, string outcome, DateTimeOffset occurredAt)
    {
        Actions.Add(action);
        SystemEntries.Add((tenantId, action, resourceType, resourceId, outcome));
    }
}

internal sealed class AllowAllExecutionContext(Guid tenantId) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => true;
}

/// <summary>Un miembro con todos los permisos menos uno: el permiso extra del dueño del archivo.</summary>
internal sealed class ExecutionContextLacking(Guid tenantId, string missingPermission) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => !string.Equals(permission, missingPermission, StringComparison.Ordinal);
}

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; } = now;
}

/// <summary>El bucket público que anota copias (clave pública → clave privada) y borrados, para ver
/// qué tocó un handler (spec 2026-09-16, D15).</summary>
internal sealed class RecordingPublicObjectStorage : IPublicObjectStorage
{
    public Task UploadAsync(string publicKey, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) => Task.CompletedTask;

    public const string BaseUrl = "https://assets-qep.example.co";

    public Dictionary<string, string> Copies { get; } = new(StringComparer.Ordinal);

    public List<string> DeletedKeys { get; } = [];

    public bool IsConfigured => true;

    public Task CopyFromPrivateAsync(string privateKey, string publicKey, CancellationToken cancellationToken)
    {
        Copies[publicKey] = privateKey;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string publicKey, CancellationToken cancellationToken)
    {
        DeletedKeys.Add(publicKey);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string publicKey, CancellationToken cancellationToken) =>
        Task.FromResult(Copies.ContainsKey(publicKey) && !DeletedKeys.Contains(publicKey));

    public string GetUrl(string publicKey) => $"{BaseUrl}/{publicKey}";

    public Task<PublicObjectPage> ListAsync(
        string prefix, string? continuationToken, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>El bucket público sin configurar: cualquier operación además de leer `IsConfigured` es
/// inesperada. Sirve para fijar que `PublishFileHandler` lo detecta antes de cargar el archivo
/// (fix round 1, Task 2: el chequeo se restauró al inicio del handler).</summary>
internal sealed class UnconfiguredPublicObjectStorage : IPublicObjectStorage
{
    public Task UploadAsync(string publicKey, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) => Task.CompletedTask;

    public bool IsConfigured => false;

    public Task CopyFromPrivateAsync(string privateKey, string publicKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task DeleteAsync(string publicKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> ExistsAsync(string publicKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public string GetUrl(string publicKey) => throw new NotSupportedException();

    public Task<PublicObjectPage> ListAsync(
        string prefix, string? continuationToken, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>La sonda de otro módulo, con una respuesta fija, y los archivos por los que le preguntaron.</summary>
internal sealed class StubFileReferenceProbe(bool referenced) : IFileReferenceProbe
{
    public string Source => "test";

    public List<Guid> Asked { get; } = [];

    public Task<bool> HasReferencesAsync(Guid fileId, CancellationToken cancellationToken)
    {
        Asked.Add(fileId);
        return Task.FromResult(referenced);
    }
}

/// <summary>El puerto de módulos con una respuesta fija; <c>null</c> = tenant simulado por el stub,
/// que ni filtra ni bloquea (spec 2026-10-07). <see cref="Simulated"/> es el default de los
/// constructores de prueba que no son sobre módulos.</summary>
internal sealed class FixedTenantModules(TenantModuleSet? set) : ITenantModules
{
    public static FixedTenantModules Simulated => new(null);

    public static FixedTenantModules AllBut(params TenantModuleKey[] missing) =>
        new(TenantModuleSet.FromStored(TenantModuleKeys.All.Except(missing)));

    public List<Guid> Asked { get; } = [];

    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Asked.Add(tenantId);
        return Task.FromResult(set);
    }
}

/// <summary>El bucket privado que no se puede tocar: cualquier llamada lanza. Un handler que lo usara
/// antes del guard de módulo tiraría esta excepción en vez del 403, y la prueba lo ve.</summary>
internal sealed class UntouchableObjectStorage : IObjectStorage
{
    private static InvalidOperationException Touched() => new("The private bucket must not be touched.");

    public Task<Uri> CreatePresignedUploadUrlAsync(string key, string contentType, CancellationToken cancellationToken) =>
        throw Touched();

    public Task<Uri> CreatePresignedDownloadUrlAsync(string key, string? downloadFileName, CancellationToken cancellationToken) =>
        throw Touched();

    public Task<Uri> CreatePresignedDownloadUrlAsync(
        string key, TimeSpan expiry, string? downloadFileName, CancellationToken cancellationToken) =>
        throw Touched();

    public string ChecksumOf(byte[] content) => throw new NotSupportedException();

    public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken) => throw Touched();

    public Task DeleteAsync(string key, CancellationToken cancellationToken) => throw Touched();

    public Task PromoteAsync(
        string sourceKey, string destinationKey, string expectedChecksum, CancellationToken cancellationToken) =>
        throw Touched();

    public Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken) => throw Touched();

    public Task UploadAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken) =>
        throw Touched();

    public Task UploadAsync(
        string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken) =>
        throw Touched();

    public Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        throw Touched();
}

internal sealed class UntouchableContentInspector : IFileContentInspector
{
    public bool Matches(string name, string mimeType, byte[] content) =>
        throw new InvalidOperationException("The content must not be inspected.");
}

internal sealed class UntouchableVariantGenerator : IImageVariantGenerator
{
    public bool Supports(string mimeType) => throw new InvalidOperationException("No variants must be generated.");

    public Task<IReadOnlyList<GeneratedFileVariant>> GenerateAsync(
        FileOwnerType ownerType, byte[] content, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No variants must be generated.");
}

internal sealed class UntouchableImageProcessor : IUploadedImageProcessor
{
    public bool Supports(FileOwnerType ownerType, string mimeType) =>
        throw new InvalidOperationException("No image must be processed.");

    public Task<ProcessedImage> ProcessAsync(FileOwnerType ownerType, byte[] content, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No image must be processed.");
}

internal sealed class UntouchableChatbotMediaProcessing : IChatbotMediaProcessing
{
    public bool Matches(string name, ReadOnlySpan<byte> header) =>
        throw new InvalidOperationException("No chatbot media must be checked.");

    public Task<ProcessedChatbotImage?> ShrinkAsync(byte[] content, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No chatbot media must be shrunk.");
}

internal sealed class UntouchableScanner : IFileScanner
{
    public Task<FileScanResult> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Nothing must be scanned.");
}
