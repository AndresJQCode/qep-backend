using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Storage.Infrastructure;
using Modules.Storage.Infrastructure.ObjectStorage;

namespace Modules.Storage.UnitTests;

/// <summary>
/// Cloudflare R2 es compatible con S3 **casi**, y las dos diferencias que importan están acá.
/// `AWSSDK.S3` v4 asume comportamiento de S3 que R2 no implementa, y el resultado es un 500 que
/// el cliente ve como `server.unexpected`:
///
/// <list type="bullet">
/// <item>el checksum en trailer HTTP → `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER not implemented`;</item>
/// <item>el cuerpo firmado en chunks → `STREAMING-AWS4-HMAC-SHA256-PAYLOAD not implemented`.</item>
/// </list>
///
/// **Ninguna prueba anterior podía verlos**, porque las pruebas sustituyen `IObjectStorage` por un
/// doble en memoria y la subida del navegador va por URL prefirmada, sin tocar el SDK. Sólo se
/// manifiestan contra R2 real, en `complete`, que es la primera escritura que el backend hace con
/// el cliente S3. Estas dos pruebas existen para que apagar cualquiera de los cuatro
/// interruptores vuelva a ponerse rojo acá y no en producción.
/// </summary>
public sealed class R2ObjectStorageTests
{
    [Fact]
    public async Task UploadDisablesChunkEncodingAndPayloadSigning()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        await storage.UploadAsync(
            "files/tenants/x/variants/thumbnail.webp",
            [1, 2, 3],
            "image/webp",
            TestContext.Current.CancellationToken);

        var request = Assert.IsType<PutObjectRequest>(client.Captured);
        Assert.False(request.UseChunkEncoding);
        Assert.True(request.DisablePayloadSigning);
    }

    // Spec 2026-11-21: la copia pública de una factura se sube directo al bucket público, con las mismas
    // dos banderas que el privado (R2 no implementa el cuerpo firmado en chunks).
    [Fact]
    public async Task PublicUploadPutsTheBytesInThePublicBucketWithTheR2Flags()
    {
        using var client = new CapturingS3Client();
        var storage = new R2PublicObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private", PublicBucket = "qep-public", PublicBaseUrl = "https://assets.example" },
        }));

        await storage.UploadAsync(
            "invoices/abc.pdf", new byte[] { 1, 2, 3 }, "application/pdf", TestContext.Current.CancellationToken);

        var request = Assert.IsType<PutObjectRequest>(client.Captured);
        Assert.Equal(("qep-public", "invoices/abc.pdf", "application/pdf"), (request.BucketName, request.Key, request.ContentType));
        Assert.False(request.UseChunkEncoding);
        Assert.True(request.DisablePayloadSigning);
    }

    // Spec 2026-10-09 §6.6: un medio de WhatsApp puede pesar 100 MB; sube por stream con el largo
    // explícito y las mismas dos banderas que el byte[], porque R2 no implementa el cuerpo firmado en chunks.
    [Fact]
    public async Task UploadByStreamKeepsTheR2FlagsAndTheExplicitLength()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));
        await using var content = new MemoryStream(new byte[10]);

        await storage.UploadAsync("k", content, 10, "image/jpeg", TestContext.Current.CancellationToken);

        var request = Assert.IsType<PutObjectRequest>(client.Captured);
        Assert.False(request.UseChunkEncoding);
        Assert.True(request.DisablePayloadSigning);
        Assert.Equal("image/jpeg", request.ContentType);
        Assert.Equal(10, request.Headers.ContentLength);
    }

    // Spec 2026-10-20 D10: el stream de R2 no admite búsqueda, así que el rango viaja en el GET y no se lee el objeto entero.
    [Fact]
    public async Task ARangedReadAsksR2ForThatRangeOnly()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        var opened = await storage.OpenReadRangeAsync("messaging/t/m", 100, 199, TestContext.Current.CancellationToken);

        var request = Assert.IsType<GetObjectRequest>(client.CapturedGet);
        Assert.Equal(("qep-private", "messaging/t/m", 100L, 199L), (request.BucketName, request.Key, request.ByteRange.Start, request.ByteRange.End));
        Assert.NotNull(opened);
        Assert.Equal((100L, "video/mp4"), (opened.Length, opened.ContentType));
        await opened.Content.DisposeAsync();
    }

    // El ETag de R2 para un PutObject de una sola parte es el MD5 del cuerpo en hexadecimal: es lo que StatAsync va a leer.
    [Fact]
    public void TheChecksumOfAContentIsTheSinglePartETag()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions { R2 = new R2Options { Bucket = "b" } }));

        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", storage.ChecksumOf("abc"u8.ToArray()));
    }

    [Fact]
    public async Task DownloadUrlHonoursTheRequestedExpiryAndFileName()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        var url = await storage.CreatePresignedDownloadUrlAsync(
            "exports/tenants/x/2026/08/report.xlsx",
            TimeSpan.FromHours(24),
            "clientes-20260831-101500.xlsx",
            TestContext.Current.CancellationToken);

        var query = Uri.UnescapeDataString(url.Query);
        Assert.Contains("X-Amz-Expires=86400", query, StringComparison.Ordinal);
        Assert.Contains("attachment", query, StringComparison.Ordinal);
        Assert.Contains("clientes-20260831-101500.xlsx", query, StringComparison.Ordinal);
    }

    // Sin nombre de descarga no se manda el override: la cabecera vacía haría que el navegador
    // muestre el objeto en vez de bajarlo, que es peor que no decir nada.
    [Fact]
    public async Task DownloadUrlOmitsContentDispositionWhenNoFileNameIsGiven()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        var url = await storage.CreatePresignedDownloadUrlAsync(
            "exports/tenants/x/2026/08/report.xlsx",
            TimeSpan.FromHours(1),
            downloadFileName: null,
            TestContext.Current.CancellationToken);

        var query = Uri.UnescapeDataString(url.Query);
        Assert.Contains("X-Amz-Expires=3600", query, StringComparison.Ordinal);
        Assert.DoesNotContain("response-content-disposition", query, StringComparison.Ordinal);
    }

    // El PDF de una cotización no lo baja un navegador: lo baja Meta, para adjuntarlo al
    // mensaje de WhatsApp, con un cliente HTTP estricto. Un espacio o una comilla literal en el
    // query string hacen la URL inválida por RFC 3986, y Meta descarta el mensaje entero minutos
    // después de que Zenvia ya respondió 200 — un fallo que no se parece en nada a su causa.
    //
    // El `Uri` que sale de acá está bien escapado (`%3B%20filename%3D%22…%22`). Lo que rompía
    // era convertirlo con `Uri.ToString()`, que devuelve la forma legible y **desescapa** el
    // query. Por eso los consumidores usan `AbsoluteUri`, y esta prueba mide sobre `AbsoluteUri`
    // y no sobre `Query`: la propiedad `Query` conserva el escapado siempre, así que asertar
    // sobre ella no habría visto nunca el defecto.
    [Fact]
    public async Task DownloadUrlEscapesEverySeparatorInTheContentDisposition()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        var url = await storage.CreatePresignedDownloadUrlAsync(
            "files/tenants/x/2026/09/01a079b2567d729697a615e72755164e",
            TimeSpan.FromHours(24),
            "Cotizacion-QUO-2026-0002.pdf",
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain(' ', url.AbsoluteUri);
        Assert.DoesNotContain('"', url.AbsoluteUri);
    }

    // FileUploadPolicy deja pasar nombres con comillas o caracteres de control (Path.GetFileName, ≤ 260).
    // En la quoted-string de Content-Disposition (RFC 6266) la comilla se escapa con backslash; sin eso
    // la cabecera queda rota y la descarga termina con un nombre equivocado.
    [Fact]
    public async Task DownloadUrlEscapesQuotesInTheContentDispositionFileName()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        var url = await storage.CreatePresignedDownloadUrlAsync(
            "files/tenants/x/2026/09/report.pdf",
            TimeSpan.FromHours(24),
            "we\"ird.pdf",
            TestContext.Current.CancellationToken);

        var query = Uri.UnescapeDataString(url.Query);
        Assert.Contains("filename=\"we\\\"ird.pdf\"", query, StringComparison.Ordinal);
    }

    // Un CR o un LF dentro del nombre partirían la cabecera (inyección de cabeceras): los caracteres de
    // control se quitan. Con nombres sin ninguno de esos caracteres la salida es idéntica a la de antes.
    [Fact]
    public async Task DownloadUrlStripsControlCharactersFromTheContentDispositionFileName()
    {
        using var client = new CapturingS3Client();
        var storage = new R2ObjectStorage(client, Options.Create(new StorageOptions
        {
            R2 = new R2Options { Bucket = "qep-private" },
        }));

        var url = await storage.CreatePresignedDownloadUrlAsync(
            "files/tenants/x/2026/09/report.pdf",
            TimeSpan.FromHours(24),
            "mal\r\ninado.pdf",
            TestContext.Current.CancellationToken);

        var query = Uri.UnescapeDataString(url.Query);
        Assert.DoesNotContain('\r', query);
        Assert.DoesNotContain('\n', query);
        Assert.Contains("filename=\"malinado.pdf\"", query, StringComparison.Ordinal);
    }

    [Fact]
    public void ClientIsBuiltWithoutChecksumTrailers()
    {
        var services = new ServiceCollection();
        services.AddStorageInfrastructure(Configuration());
        using var provider = services.BuildServiceProvider();

        var config = Assert.IsType<AmazonS3Client>(provider.GetRequiredService<IAmazonS3>()).Config;

        Assert.Equal(
            RequestChecksumCalculation.WHEN_REQUIRED,
            Assert.IsType<AmazonS3Config>(config).RequestChecksumCalculation);
        Assert.Equal(
            ResponseChecksumValidation.WHEN_REQUIRED,
            Assert.IsType<AmazonS3Config>(config).ResponseChecksumValidation);
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:QepDatabase"] =
                    "Host=localhost;Port=5432;Database=unit_tests;Username=x;Password=x",
                ["Storage:R2:AccountId"] = "account",
                ["Storage:R2:AccessKeyId"] = "key",
                ["Storage:R2:SecretAccessKey"] = "secret",
                ["Storage:R2:Bucket"] = "qep-private",
            })
            .Build();

    // Doble a mano, como el resto del repositorio: no hay librería de mocking. Hereda del cliente
    // real porque `IAmazonS3` tiene demasiada superficie para implementarla entera, y lo único
    // que hace falta es quedarse con el request sin que salga a la red.
    private sealed class CapturingS3Client : AmazonS3Client
    {
        public CapturingS3Client()
            : base(
                new BasicAWSCredentials("key", "secret"),
                new AmazonS3Config
                {
                    ServiceURL = "https://example.invalid",
                    ForcePathStyle = true,
                    AuthenticationRegion = "auto",
                })
        {
        }

        public PutObjectRequest? Captured { get; private set; }

        public GetObjectRequest? CapturedGet { get; private set; }

        public override Task<GetObjectResponse> GetObjectAsync(GetObjectRequest request, CancellationToken cancellationToken = default)
        {
            CapturedGet = request;
            var response = new GetObjectResponse
            {
                ResponseStream = new MemoryStream(new byte[100]),
                ContentLength = 100,
                HttpStatusCode = System.Net.HttpStatusCode.PartialContent,
            };
            response.Headers.ContentType = "video/mp4";
            return Task.FromResult(response);
        }

        public override Task<PutObjectResponse> PutObjectAsync(
            PutObjectRequest request,
            CancellationToken cancellationToken = default)
        {
            Captured = request;
            return Task.FromResult(new PutObjectResponse());
        }
    }
}
