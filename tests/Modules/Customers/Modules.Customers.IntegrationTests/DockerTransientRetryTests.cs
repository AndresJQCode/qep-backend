using System.Net;
using Docker.DotNet;
using Qep.Testing;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// La politica de reintento del arranque del Postgres compartido, sin Docker: el intento es un delegado que falla como fallo
/// Docker en la corrida del 2026-11-30 (<see cref="DockerContainerNotFoundException"/> en <c>CheckReadinessAsync</c>).
/// </summary>
public sealed class DockerTransientRetryTests
{
    private static readonly Func<int, TimeSpan> NoWait = _ => TimeSpan.Zero;

    [Fact]
    public async Task ATransientDockerFailureIsRetriedUntilTheStartWorks()
    {
        var attempts = 0;

        var started = await DockerTransientRetry.RunAsync(
            () => ++attempts < 3
                ? throw new DockerContainerNotFoundException(HttpStatusCode.NotFound, "No such container")
                : Task.FromResult("server"),
            NoWait);

        Assert.Equal("server", started);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task ATransientFailureWrappedByTestcontainersIsRetriedToo()
    {
        var attempts = 0;

        await DockerTransientRetry.RunAsync(
            () => ++attempts < 2
                ? throw new InvalidOperationException(
                    "Readiness check failed.", new DockerContainerNotFoundException(HttpStatusCode.NotFound, "No such container"))
                : Task.FromResult(0),
            NoWait);

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AnyOtherFailureIsNotRetried()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => DockerTransientRetry.RunAsync<int>(
            () =>
            {
                attempts++;
                throw new InvalidOperationException("Bad configuration.");
            },
            NoWait));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task ATransientFailureThatPersistsGivesUpAfterTheLastAttempt()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<DockerContainerNotFoundException>(() => DockerTransientRetry.RunAsync<int>(
            () =>
            {
                attempts++;
                throw new DockerContainerNotFoundException(HttpStatusCode.NotFound, "No such container");
            },
            NoWait));

        Assert.Equal(DockerTransientRetry.Attempts, attempts);
    }
}
