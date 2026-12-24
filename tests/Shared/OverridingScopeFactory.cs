using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace Qep.Testing;

/// <summary>A real scope with some services replaced: a sweep and its guards use the rest as it is.</summary>
internal sealed class OverridingScopeFactory(IServiceScopeFactory inner, IReadOnlyDictionary<Type, object> overrides) : IServiceScopeFactory
{
    /// <summary>One replaced service: the usual case of a worker with a single processor.</summary>
    public static OverridingScopeFactory With<TService>(IServiceScopeFactory inner, TService instance)
        where TService : class =>
        new(inner, new Dictionary<Type, object> { [typeof(TService)] = instance });

    public IServiceScope CreateScope() => new Scope(inner.CreateScope(), overrides);

    private sealed class Scope(IServiceScope inner, IReadOnlyDictionary<Type, object> overrides) : IServiceScope, IAsyncDisposable
    {
        public IServiceProvider ServiceProvider { get; } = new Provider(inner.ServiceProvider, overrides);

        public void Dispose() => inner.Dispose();

        public ValueTask DisposeAsync() => inner is IAsyncDisposable disposable ? disposable.DisposeAsync() : ValueTask.CompletedTask;
    }

    private sealed class Provider(IServiceProvider inner, IReadOnlyDictionary<Type, object> overrides) : IServiceProvider
    {
        public object? GetService(Type type) => overrides.TryGetValue(type, out var instance) ? instance : inner.GetService(type);
    }
}

/// <summary>
/// What every <c>CancellingProcessor</c> of the per-tenant sweep tests does: it records each tenant it is asked for and the first one times
/// out like an HTTP call (<see cref="TaskCanceledException"/>) with no shutdown behind it. Each test's processor implements its own module
/// interface and delegates here.
/// </summary>
internal sealed class FirstTenantTimesOut
{
    private int _calls;

    public ConcurrentQueue<Guid> Attempts { get; } = new();

    public Task ProcessTenantAsync(Guid tenantId)
    {
        Attempts.Enqueue(tenantId);
        return Interlocked.Increment(ref _calls) == 1
            ? throw new TaskCanceledException("Simulated HTTP timeout, not a shutdown.")
            : Task.CompletedTask;
    }
}
