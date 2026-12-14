using System.Collections.Concurrent;
using System.Security.Cryptography;
using Modules.Storage.Application;

namespace Qep.Testing;

/// <summary>
/// El bucket de las pruebas de integración: el de Cloudflare R2 no existe en el harness, así que una prueba que sube o baja un archivo
/// sustituye <see cref="IObjectStorage"/> por éste (las URL prefirmadas son <c>https://r2.test/{key}</c>). Se enlaza a todo proyecto
/// <c>*.IntegrationTests</c> desde <c>tests/Directory.Build.props</c>.
/// </summary>
internal sealed class InMemoryObjectStorage : IObjectStorage
{
    private readonly ConcurrentDictionary<string, byte[]> objects = new(StringComparer.Ordinal);

    public Task<Uri> CreatePresignedUploadUrlAsync(string key, string contentType, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"https://r2.test/{key}"));

    public Task<Uri> CreatePresignedDownloadUrlAsync(string key, string? downloadFileName, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"https://r2.test/{key}"));

    public Task<Uri> CreatePresignedDownloadUrlAsync(string key, TimeSpan expiry, string? downloadFileName, CancellationToken cancellationToken) =>
        Task.FromResult(new Uri($"https://r2.test/{key}"));

    public string ChecksumOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(objects.TryGetValue(key, out var content)
            ? new StoredObject(content.LongLength, Convert.ToHexStringLower(SHA256.HashData(content)))
            : null);

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task PromoteAsync(string sourceKey, string destinationKey, string expectedChecksum, CancellationToken cancellationToken)
    {
        objects[destinationKey] = objects[sourceKey].ToArray();
        return Task.CompletedTask;
    }

    public Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken) => Task.FromResult(objects[key].ToArray());

    public Task UploadAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken)
    {
        objects[key] = content.ToArray();
        return Task.CompletedTask;
    }

    public async Task UploadAsync(string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        objects[key] = buffer.ToArray();
    }

    public Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(objects.TryGetValue(key, out var bytes)
            ? new StoredObjectStream(new MemoryStream(bytes), "application/octet-stream", bytes.LongLength)
            : null);

    public bool Has(string key) => objects.ContainsKey(key);
}
