using System.Runtime.CompilerServices;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// La liberación del limitador de <c>RateLimitingMiddleware</c> (tests/Shared/RateLimiterRelease.cs), sin Docker: un
/// <c>WebApplication</c> mínimo con <c>UseRateLimiter</c>, que arma su host por el mismo <c>WebApplicationBuilder</c> que el
/// <c>Program</c> de cualquier <c>WebApplicationFactory</c>. Nada en la prueba registra la liberación: la pone el hosting startup
/// del ensamblado, como en todos los hosts de las pruebas de integración.
/// </summary>
public sealed class RateLimiterReleaseTests
{
    [Fact]
    public async Task ADisposedHostIsNotKeptAliveByItsRateLimiter()
    {
        var services = await RunAndDisposeHostAsync();

        for (var attempt = 0; attempt < 10 && services.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            // El latido del limitador corre cada 100 ms: si todavía lo tiene, lo sigue teniendo después de varios.
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.False(services.IsAlive, "The disposed host is still alive: the rate limiter heartbeat roots it.");
    }

    [Fact]
    public async Task AHostWithoutRateLimiterStillDisposes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);
        using (var client = app.GetTestClient())
        {
            Assert.Equal("ok", await client.GetStringAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken));
        }

        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    // Fuera de la prueba y sin inlining: ninguna variable local de la prueba puede mantener vivo el host.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> RunAndDisposeHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("fixed", limiter =>
        {
            limiter.PermitLimit = 100;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
            limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        }));

        var app = builder.Build();
        app.UseRateLimiter();
        app.MapGet("/", () => "ok").RequireRateLimiting("fixed");
        await app.StartAsync(TestContext.Current.CancellationToken);
        using (var client = app.GetTestClient())
        {
            var response = await client.GetAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken);
            Assert.Equal(StatusCodes.Status200OK, (int)response.StatusCode);
        }

        await app.StopAsync(TestContext.Current.CancellationToken);
        var services = new WeakReference(app.Services);
        await app.DisposeAsync();
        return services;
    }
}
