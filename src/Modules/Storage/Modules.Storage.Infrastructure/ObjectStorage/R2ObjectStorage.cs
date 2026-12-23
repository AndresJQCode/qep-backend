using System.Net;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using Modules.Storage.Application;

namespace Modules.Storage.Infrastructure.ObjectStorage;

// Adaptador de Cloudflare R2 sobre el cliente AWSSDK.S3 compatible con S3 (ADR 0020). Las
// URLs prefirmadas las emite R2 directamente; el cliente nunca ve credenciales.
internal sealed class R2ObjectStorage(IAmazonS3 client, IOptions<StorageOptions> options)
    : IObjectStorage
{
    private string Bucket => options.Value.R2.Bucket;

    private TimeSpan Expiry => TimeSpan.FromMinutes(options.Value.PresignedUrlMinutes);

    public async Task<Uri> CreatePresignedUploadUrlAsync(
        string key, string contentType, CancellationToken cancellationToken)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = DateTime.UtcNow.Add(Expiry),
        };
        request.Headers["If-None-Match"] = "*";
        var url = await client.GetPreSignedURLAsync(request);
        return new Uri(url);
    }

    public Task<Uri> CreatePresignedDownloadUrlAsync(
        string key, string? downloadFileName, CancellationToken cancellationToken) =>
        CreatePresignedDownloadUrlAsync(key, Expiry, downloadFileName, cancellationToken);

    public async Task<Uri> CreatePresignedDownloadUrlAsync(
        string key,
        TimeSpan expiry,
        string? downloadFileName,
        CancellationToken cancellationToken)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = Bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(expiry),
        };

        if (!string.IsNullOrWhiteSpace(downloadFileName))
        {
            // Va firmado como override de cabecera de respuesta: sin esto el navegador nombra la
            // descarga con el último segmento de la clave, que es un identificador opaco.
            request.ResponseHeaderOverrides.ContentDisposition =
                $"attachment; filename=\"{EscapeContentDispositionFileName(downloadFileName)}\"";
        }

        var url = await client.GetPreSignedURLAsync(request);
        return new Uri(url);
    }

    // Los nombres pasan FileUploadPolicy (Path.GetFileName, ≤ 260) pero pueden traer comillas o caracteres de
    // control. En la quoted-string de Content-Disposition (RFC 6266) se escapan `\` y `"`, y los caracteres de
    // control (< 0x20 y 0x7F) se quitan: un CR/LF sin escapar partiría la cabecera. Con nombres sin ninguno de
    // esos caracteres la salida es idéntica a la de antes.
    private static string EscapeContentDispositionFileName(string fileName)
    {
        var escaped = new StringBuilder(fileName.Length);
        foreach (var character in fileName)
        {
            if (character < 0x20 || character == 0x7F)
            {
                continue;
            }

            escaped.Append(character switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                _ => character.ToString(),
            });
        }

        return escaped.ToString();
    }

    public async Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await client.GetObjectMetadataAsync(Bucket, key, cancellationToken);
            var checksum = (metadata.ETag ?? string.Empty).Trim('"');
            return new StoredObject(metadata.ContentLength, checksum);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    // El ETag de un PutObject de una sola parte es el MD5 del cuerpo en hexadecimal (UploadAsync(byte[]) nunca sube por partes). No
    // es un uso criptográfico: sólo compara contra lo que StatAsync lee del mismo almacenamiento.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "R2's single-part ETag is MD5.")]
    public string ChecksumOf(byte[] content) =>
        Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(content));

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        client.DeleteObjectAsync(Bucket, key, cancellationToken);

    public async Task PromoteAsync(
        string sourceKey,
        string destinationKey,
        string expectedChecksum,
        CancellationToken cancellationToken)
    {
        await client.CopyObjectAsync(
            new CopyObjectRequest
            {
                SourceBucket = Bucket,
                SourceKey = sourceKey,
                DestinationBucket = Bucket,
                DestinationKey = destinationKey,
                ETagToMatch = expectedChecksum,
            },
            cancellationToken);
    }

    public async Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken)
    {
        using var response = await client.GetObjectAsync(Bucket, key, cancellationToken);
        using var buffer = new MemoryStream();
        await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    public async Task UploadAsync(
        string key, byte[] content, string contentType, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(content);
        await client.PutObjectAsync(
            new PutObjectRequest
            {
                BucketName = Bucket,
                Key = key,
                InputStream = stream,
                ContentType = contentType,
                // R2 no implementa el cuerpo firmado en chunks: responde 500
                // "STREAMING-AWS4-HMAC-SHA256-PAYLOAD not implemented". El SDK lo usa por
                // defecto cuando la carga va por InputStream, así que hay que apagarlo a mano.
                // Con la firma de payload desactivada el cuerpo viaja como UNSIGNED-PAYLOAD,
                // que es lo que R2 espera; la integridad la sigue dando TLS, y el llamador
                // verifica el ETag contra el checksum que ya conoce.
                UseChunkEncoding = false,
                DisablePayloadSigning = true,
            },
            cancellationToken);
    }

    public Task UploadAsync(
        string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken)
    {
        var request = new PutObjectRequest
        {
            BucketName = Bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            // Las mismas dos banderas que el byte[] (ver arriba): R2 no implementa el cuerpo firmado en
            // chunks. Sin chunks el SDK necesita el largo antes de subir, y un stream de red no lo sabe.
            UseChunkEncoding = false,
            DisablePayloadSigning = true,
        };
        request.Headers.ContentLength = contentLength;
        return client.PutObjectAsync(request, cancellationToken);
    }

    public async Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.GetObjectAsync(Bucket, key, cancellationToken);
            return new StoredObjectStream(
                response.ResponseStream,
                response.Headers.ContentType ?? "application/octet-stream",
                response.ContentLength);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    // Spec 2026-10-20 D10: el stream de GetObject no admite búsqueda, así que el rango viaja en el GET y R2 sólo manda ese tramo.
    public async Task<StoredObjectStream?> OpenReadRangeAsync(string key, long first, long last, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.GetObjectAsync(
                new GetObjectRequest { BucketName = Bucket, Key = key, ByteRange = new ByteRange(first, last) },
                cancellationToken);
            return new StoredObjectStream(
                response.ResponseStream,
                response.Headers.ContentType ?? "application/octet-stream",
                response.ContentLength);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
