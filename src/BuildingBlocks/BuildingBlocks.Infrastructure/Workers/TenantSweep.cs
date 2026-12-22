using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Infrastructure.Workers;

/// <summary>
/// Qué guardas aplica un recorrido por tenant (tarjeta 594). Son obligatorias: <see cref="TenantSweep.RunAsync{T}"/> no tiene un valor por
/// defecto, así que un worker nuevo tiene que elegir. Hoy hay una sola forma, <see cref="ForModule"/>, que aplica las dos (la eliminación
/// pedida y el módulo apagado). Un worker que necesite eximir una guarda no usa <c>TenantSweep</c>: va a <c>PeriodicWorkerGuardInventory</c>
/// como <c>NotNeeded</c> con su motivo, y esa decisión queda visible en la prueba de arquitectura.
/// </summary>
public sealed record TenantSweepGuards
{
    private TenantSweepGuards(string moduleKey) => ModuleKey = moduleKey;

    /// <summary>La clave del módulo que debe estar prendido.</summary>
    public string ModuleKey { get; }

    /// <summary>Las dos guardas: salta al tenant con la eliminación pedida y al que tiene <paramref name="moduleKey"/> apagado.</summary>
    public static TenantSweepGuards ForModule(string moduleKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleKey);
        return new TenantSweepGuards(moduleKey);
    }
}

/// <summary>
/// El recorrido por tenant de los workers periódicos (tarjeta 594). Por cada elemento abre un scope, pregunta primero por la eliminación y
/// después por el módulo, y sólo entonces llama a <c>work</c> con ese mismo scope. El fallo de un tenant, también al preguntar una guarda,
/// llama a <c>onTenantFailed</c> y sigue con el siguiente; sólo sube la cancelación de la pasada. Un error de la guarda nunca se toma como
/// permiso para seguir.
/// <para>No guarda la marca contra réplicas ni la transacción: eso queda en el <c>work</c> de cada módulo.</para>
/// </summary>
public static class TenantSweep
{
    /// <summary>Devuelve la suma de lo que devuelve <paramref name="work"/> en los tenants que pasaron las guardas.</summary>
    public static async Task<int> RunAsync<T>(
        IServiceScopeFactory scopeFactory,
        IReadOnlyCollection<T> items,
        Func<T, Guid> tenantOf,
        TenantSweepGuards guards,
        Func<IServiceProvider, T, CancellationToken, Task<int>> work,
        Action<Guid, Exception> onTenantFailed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(tenantOf);
        ArgumentNullException.ThrowIfNull(guards);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(onTenantFailed);

        var total = 0;
        foreach (var item in items)
        {
            var tenantId = tenantOf(item);
            try
            {
                total += await RunTenantAsync(scopeFactory, item, tenantId, guards, work, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                onTenantFailed(tenantId, exception);
            }
        }

        return total;
    }

    private static async Task<int> RunTenantAsync<T>(
        IServiceScopeFactory scopeFactory,
        T item,
        Guid tenantId,
        TenantSweepGuards guards,
        Func<IServiceProvider, T, CancellationToken, Task<int>> work,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<ITenantWorkGuard>();
        if (await guard.IsDeletionRequestedAsync(tenantId, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        if (!await guard.IsModuleEnabledAsync(tenantId, guards.ModuleKey, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        return await work(scope.ServiceProvider, item, cancellationToken).ConfigureAwait(false);
    }
}
