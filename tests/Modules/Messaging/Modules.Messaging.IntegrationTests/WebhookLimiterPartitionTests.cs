using System.Net;
using Microsoft.AspNetCore.Http;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-12-11 CA-4: el limitador de webhooks es por proveedor (patrón de ruta). Una ruta con su partición llena (permiso y
/// cola) responde 429, pero las otras rutas siguen llegando a la verificación de la firma.</summary>
public sealed class WebhookLimiterPartitionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASaturatedWebhookRouteDoesNotThrottleTheOthers()
    {
        // Host propio, fuera del pool: la prueba deriva el host con otra configuración del limitador (WithWebHostBuilder), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Messaging:Webhook:ConcurrencyLimit", "1");
            builder.UseSetting("Messaging:Webhook:QueueLimit", "1");
        });
        using var client = host.CreateClient();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Tres POST a Shopify con el cuerpo sin terminar: uno retiene el permiso, otro espera en la cola y el tercero se rechaza. Cuál
        // de los tres llega último no importa: se espera al primero que responda, que sólo puede ser el rechazado.
        var shopify = Enumerable.Range(0, 3).Select(_ => PostWithOpenBodyAsync(host.Server, "/api/webhooks/shopify", release.Task)).ToList();
        var first = await Task.WhenAny(shopify).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var rejected = await first;
        Assert.Equal(StatusCodes.Status429TooManyRequests, rejected.Response.StatusCode);

        // WhatsApp sin firma: pasa el limitador y llega a la verificación de la firma (401), no se queda en 429.
        using var whatsApp = new HttpRequestMessage(HttpMethod.Post, WebhookUrl) { Content = new StringContent("{}") };
        var response = await client.SendAsync(whatsApp, Ct);

        release.SetResult();
        await Task.WhenAll(shopify.Where(post => !ReferenceEquals(post, first))).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static Task<HttpContext> PostWithOpenBodyAsync(Microsoft.AspNetCore.TestHost.TestServer server, string route, Task finish) =>
        server.SendAsync(
            context =>
            {
                context.Request.Method = HttpMethods.Post;
                context.Request.Path = route;
                context.Request.Body = new OpenBody(finish);
            },
            Ct);

    /// <summary>Un cuerpo que no termina hasta que se suelta <c>finish</c>: retiene el permiso del limitador sin depender de tiempos.</summary>
    private sealed class OpenBody(Task finish) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await finish.WaitAsync(cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
