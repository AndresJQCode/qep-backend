using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Infrastructure.Workers;

/// <summary>
/// La hora de cada tick de un worker periódico (tarjeta 594). <see cref="IClock"/> es <i>scoped</i> en esta aplicación, así que leerla exige
/// abrir un scope: este es el único sitio donde se hace por tick. Va aparte de <c>PeriodicLoop</c> porque necesita
/// <see cref="IServiceScopeFactory"/>. Lo usan los workers cuyo tick recibe <c>now</c>; los demás leen la hora en el scope de su propio trabajo.
/// </summary>
public static class PeriodicClock
{
    /// <summary>Convierte un tick que recibe la hora en uno sin ella: lee <see cref="IClock.UtcNow"/> en un scope propio, lo cierra y recién
    /// entonces corre <paramref name="tick"/>.</summary>
    public static Func<CancellationToken, Task> WithNow(
        IServiceScopeFactory scopeFactory,
        Func<DateTimeOffset, CancellationToken, Task> tick)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(tick);
        return async cancellationToken =>
        {
            DateTimeOffset now;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            }

            await tick(now, cancellationToken).ConfigureAwait(false);
        };
    }
}
