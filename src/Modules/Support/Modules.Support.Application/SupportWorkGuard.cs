using BuildingBlocks.Application;
using Modules.Tenancy.Domain;

namespace Modules.Support.Application;

/// <summary>
/// Tarjeta 623: las dos guardas de los workers de Soporte (la eliminación pedida y el módulo apagado) en un solo sitio. Sin caché propia:
/// cada llamada pregunta otra vez.
/// </summary>
public sealed class SupportWorkGuard(ITenantWorkGuard guard)
{
    /// <summary>Primero la eliminación y después el módulo, como <c>TenantSweep</c>. Un error de la guarda sube: si no se sabe, no se
    /// escribe.</summary>
    public async Task<bool> CanRunAsync(Guid tenantId, CancellationToken cancellationToken) =>
        !await guard.IsDeletionRequestedAsync(tenantId, cancellationToken)
        && await guard.IsModuleEnabledAsync(tenantId, TenantModuleKeys.Support.Value, cancellationToken);

    /// <summary>
    /// Lee hasta <paramref name="take"/> filas de empresas que pueden correr. <paramref name="read"/> recibe las empresas que tiene que
    /// dejar fuera <b>antes</b> de su <c>LIMIT</c>: si la página vino llena y trajo empresas bloqueadas, se vuelve a leer sin ellas, así las
    /// filas de una empresa bloqueada no ocupan para siempre los puestos de las demás. Termina porque cada relectura excluye al menos una
    /// empresa más. La lista de excluidas no pasa de una llamada a otra.
    /// </summary>
    public async Task<IReadOnlyList<T>> ListRunnableAsync<T>(
        int take,
        Func<IReadOnlyCollection<Guid>, Task<IReadOnlyList<T>>> read,
        Func<T, Guid> tenantOf,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(tenantOf);

        var answers = new Dictionary<Guid, bool>();
        var excluded = new HashSet<Guid>();
        while (true)
        {
            var page = await read([.. excluded]);
            var runnable = new List<T>(page.Count);
            var grew = false;
            foreach (var row in page)
            {
                var tenantId = tenantOf(row);
                if (!answers.TryGetValue(tenantId, out var canRun))
                {
                    answers[tenantId] = canRun = await CanRunAsync(tenantId, cancellationToken);
                }

                if (canRun)
                {
                    runnable.Add(row);
                }
                else
                {
                    grew |= excluded.Add(tenantId);
                }
            }

            if (!grew || page.Count < take)
            {
                return runnable;
            }
        }
    }
}
