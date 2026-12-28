using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Lo que hacen igual, dentro de una empresa, los procesos programados que recorren proyectos (hitos por fecha, corte mensual y plazo de soporte
/// que vence): no tocar una que no está activa, recorrer <b>todas</b> las páginas de proyectos y atender cada vencido en su propio scope, sin que el fallo de uno frene a los
/// demás. El ciclo, las guardas (<c>TenantSweep</c>) y los mensajes de log son de cada worker.
/// </summary>
internal static class ProjectDueSweep
{
    /// <summary>Proyectos que se leen por página por defecto; la siguiente página sigue después del último <c>Id</c>.</summary>
    public const int DefaultPageSize = 200;

    /// <summary>Devuelve cuántas veces <paramref name="apply"/> devolvió <c>true</c>. Sólo sube la cancelación de la pasada: cualquier otro
    /// fallo de un vencido va a <paramref name="onDueFailed"/>.</summary>
    public static async Task<int> RunTenantAsync<TProject, TDue>(
        IServiceScopeFactory scopeFactory,
        IServiceProvider tenantServices,
        Guid tenantId,
        int pageSize,
        Func<Guid?, int, CancellationToken, Task<IReadOnlyList<TProject>>> readPage,
        Func<TProject, Guid> idOf,
        Func<IReadOnlyList<TProject>, CancellationToken, Task<IReadOnlyList<TDue>>> listDue,
        Func<IServiceProvider, TDue, CancellationToken, Task<bool>> apply,
        Action<TDue, Exception> onDueFailed,
        CancellationToken cancellationToken)
    {
        if (await tenantServices.GetRequiredService<ITenantDirectory>().GetStatusAsync(new TenantId(tenantId), cancellationToken)
            != TenantStatus.Active)
        {
            return 0;
        }

        var applied = 0;
        Guid? after = null;
        while (true)
        {
            var page = await readPage(after, pageSize, cancellationToken);
            foreach (var due in await listDue(page, cancellationToken))
            {
                if (await ApplyAsync(scopeFactory, due, apply, onDueFailed, cancellationToken))
                {
                    applied++;
                }
            }

            if (page.Count < pageSize)
            {
                return applied;
            }

            after = idOf(page[^1]);
        }
    }

    private static async Task<bool> ApplyAsync<TDue>(
        IServiceScopeFactory scopeFactory,
        TDue due,
        Func<IServiceProvider, TDue, CancellationToken, Task<bool>> apply,
        Action<TDue, Exception> onDueFailed,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            return await apply(scope.ServiceProvider, due, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            onDueFailed(due, exception);
            return false;
        }
    }
}
