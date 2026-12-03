using System.Net;
using Docker.DotNet;
using Qep.Testing;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// El arranque del Postgres compartido de cada harness (<see cref="SharedServerStart{TServer}"/>), sin Docker: el arranque es un
/// delegado. Sin el <c>Lazy</c> de antes, una falla que no es pasajera (una migración rota, un validador que falla al arrancar) se
/// repetía en cada prueba, de a una: en Messaging eran horas de fallas en fila donde antes todo fallaba en un minuto.
/// </summary>
public sealed class SharedServerStartTests
{
    [Fact]
    public async Task ADeterministicFailureIsRememberedAndRethrownWithoutStartingAgain()
    {
        var starts = 0;
        var broken = new InvalidOperationException("The template could not be migrated.");
        var server = new SharedServerStart<string>(() =>
        {
            starts++;
            return Task.FromException<string>(broken);
        });

        var first = await Assert.ThrowsAsync<InvalidOperationException>(server.GetAsync);
        var second = await Assert.ThrowsAsync<InvalidOperationException>(server.GetAsync);

        Assert.Same(broken, first);
        Assert.Same(broken, second);
        Assert.Equal(1, starts);
    }

    // El arranque ya reintenta los transitorios de Docker (DockerTransientRetry); uno que igual se escapa recibe un arranque más,
    // de la prueba siguiente, y si vuelve a fallar se guarda.
    [Fact]
    public async Task ATransientFailureGetsOneMoreStartAndThenIsRemembered()
    {
        var starts = 0;
        var server = new SharedServerStart<string>(() =>
        {
            starts++;
            return Task.FromException<string>(new DockerContainerNotFoundException(HttpStatusCode.NotFound, "No such container"));
        });

        await Assert.ThrowsAsync<DockerContainerNotFoundException>(server.GetAsync);
        await Assert.ThrowsAsync<DockerContainerNotFoundException>(server.GetAsync);
        await Assert.ThrowsAsync<DockerContainerNotFoundException>(server.GetAsync);

        Assert.Equal(2, starts);
    }

    // Quotations, 2026-11-30: un contenedor que desaparece mientras Testcontainers espera su log de listo llega como
    // InvalidOperationException («Could not find resource …»). Es pasajero: no se guarda a la primera.
    [Fact]
    public async Task ATestcontainersResourceThatIsGoneGetsOneMoreStartAndThenIsRemembered()
    {
        var starts = 0;
        var server = new SharedServerStart<string>(() =>
        {
            starts++;
            return Task.FromException<string>(new InvalidOperationException(
                "Could not find resource 'DockerContainer'. Please create the resource by calling StartAsync(CancellationToken) or CreateAsync(CancellationToken)."));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(server.GetAsync);
        Assert.Equal(1, starts);

        await Assert.ThrowsAsync<InvalidOperationException>(server.GetAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(server.GetAsync);

        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task AfterATransientFailureTheNextStartIsKept()
    {
        var starts = 0;
        var server = new SharedServerStart<string>(() => ++starts == 1
            ? Task.FromException<string>(new DockerContainerNotFoundException(HttpStatusCode.NotFound, "No such container"))
            : Task.FromResult("server"));

        await Assert.ThrowsAsync<DockerContainerNotFoundException>(server.GetAsync);

        Assert.Equal("server", await server.GetAsync());
        Assert.Equal("server", await server.GetAsync());
        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task ConcurrentTestsStartTheServerOnce()
    {
        var starts = 0;
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new SharedServerStart<string>(() =>
        {
            Interlocked.Increment(ref starts);
            return release.Task;
        });

        var waiting = Enumerable.Range(0, 8).Select(_ => server.GetAsync()).ToArray();
        release.SetResult("server");

        Assert.All(await Task.WhenAll(waiting), started => Assert.Equal("server", started));
        Assert.Equal(1, starts);
    }
}
