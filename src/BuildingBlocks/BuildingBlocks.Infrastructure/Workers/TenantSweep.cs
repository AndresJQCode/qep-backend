using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Infrastructure.Workers;

/// <summary>
/// Qué guardas aplica un recorrido por tenant (tarjeta 594). Son obligatorias: <see cref="TenantSweep.RunAsync{T}"/> no tiene un valor por
/// defecto, así que un worker nuevo tiene que elegir. <see cref="ForModule"/> aplica las dos (la eliminación pedida y el módulo apagado).
/// Eximir una exige un motivo que explique por qué ese worker no la necesita; un motivo vacío lanza.
/// </summary>
public sealed record TenantSweepGuards
{
    private TenantSweepGuards(string? moduleKey, string? moduleExemption, string? deletionExemption)
    {
        ModuleKey = moduleKey;
        ModuleExemption = moduleExemption;
        DeletionExemption = deletionExemption;
    }

    /// <summary>La clave del módulo que debe estar prendido; <c>null</c> si el worker está eximido de esa guarda.</summary>
    public string? ModuleKey { get; }

    /// <summary>Por qué el worker no pregunta por el módulo; <c>null</c> si lo pregunta.</summary>
    public string? ModuleExemption { get; }

    /// <summary>Por qué el worker no pregunta por la eliminación pedida; <c>null</c> si la pregunta.</summary>
    public string? DeletionExemption { get; }

    /// <summary>Las dos guardas: salta al tenant con la eliminación pedida y al que tiene <paramref name="moduleKey"/> apagado.</summary>
    public static TenantSweepGuards ForModule(string moduleKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleKey);
        return new TenantSweepGuards(moduleKey, null, null);
    }

    /// <summary>Sólo la guarda de eliminación: el worker no depende de un módulo, y el motivo dice por qué.</summary>
    public static TenantSweepGuards WithoutModule(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new TenantSweepGuards(null, reason, null);
    }

    /// <summary>Sólo la guarda de módulo: el worker es quien ejecuta la eliminación o debe correr aunque se haya pedido, y el motivo dice por qué.</summary>
    public TenantSweepGuards WithoutDeletion(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new TenantSweepGuards(ModuleKey, ModuleExemption, reason);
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
        if (guards.DeletionExemption is null && await guard.IsDeletionRequestedAsync(tenantId, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        if (guards.ModuleKey is { } moduleKey && !await guard.IsModuleEnabledAsync(tenantId, moduleKey, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        return await work(scope.ServiceProvider, item, cancellationToken).ConfigureAwait(false);
    }
}
