namespace BuildingBlocks.Application;

/// <summary>Cuántas filas y de qué empresas no: lo que una lectura de varias empresas aplica antes de su <c>LIMIT</c>.</summary>
public sealed record TenantBatch(int Take, IReadOnlyCollection<Guid> ExcludedTenants);

/// <summary>
/// La lectura por lote de un barrido de varias empresas (tarjeta 716): las que no pueden correr salen antes del <c>LIMIT</c>, para que no
/// ocupen el lote de las demás. Sólo lee; quien además escribe vuelve a preguntar antes de hacerlo.
/// </summary>
public static class TenantBatchReader
{
    /// <summary>
    /// Lee con <paramref name="read"/> y quita las filas de las empresas que <paramref name="canRun"/> rechaza, preguntando una vez por
    /// empresa en cada llamada. Vuelve a leer sólo si la página vino llena y apareció una bloqueada nueva: termina porque cada vuelta
    /// excluye una más. Un error de <paramref name="canRun"/> sube y corta la lectura. Las respuestas duran una llamada.
    /// </summary>
    public static async Task<IReadOnlyList<T>> ReadRunnableAsync<T>(
        int take,
        Func<TenantBatch, CancellationToken, Task<IReadOnlyList<T>>> read,
        Func<T, Guid> tenantOf,
        Func<Guid, CancellationToken, Task<bool>> canRun,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(tenantOf);
        ArgumentNullException.ThrowIfNull(canRun);

        var blocked = new HashSet<Guid>();
        var runnable = new HashSet<Guid>();
        while (true)
        {
            var page = await read(new TenantBatch(take, [.. blocked]), cancellationToken);
            var grew = false;
            foreach (var tenantId in page.Select(tenantOf).Distinct())
            {
                if (blocked.Contains(tenantId) || runnable.Contains(tenantId))
                {
                    continue;
                }

                if (await canRun(tenantId, cancellationToken))
                {
                    runnable.Add(tenantId);
                }
                else
                {
                    grew |= blocked.Add(tenantId);
                }
            }

            if (!grew || page.Count < take)
            {
                return page.Where(item => !blocked.Contains(tenantOf(item))).ToList();
            }
        }
    }
}
