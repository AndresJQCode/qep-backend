using System.Globalization;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Integrations.Infrastructure.Persistence;
using Modules.Tenancy.Application;

namespace Modules.Integrations.Infrastructure.Meta;

/// <summary>La sección <c>Integrations:Instagram</c> (spec 2026-10-14 §9): cada cuánto corre el refresco y con cuántos
/// días de margen se refresca un token.</summary>
public sealed class InstagramRefreshOptions
{
    public const string SectionName = "Integrations:Instagram";

    /// <summary>Diario. Un token vive 60 días y se refresca con 15 de margen: un pod caído una semana no lo pierde.</summary>
    public int RefreshIntervalMinutes { get; set; } = 1440;

    public int RefreshBeforeExpiryDays { get; set; } = 15;
}

internal sealed record InstagramRefreshRunResult(int Refreshed, int Rejected, int Deferred);

/// <summary>
/// Spec 2026-10-14, decisión 5: refresca el token de cada conexión <c>instagram</c> <c>Active</c> a la que le quedan
/// menos de <see cref="InstagramRefreshOptions.RefreshBeforeExpiryDays"/> días, con el molde de
/// <c>ConnectionSecretRekeyWorker</c>: al arrancar y cada intervalo, un scope por conexión, nunca tumba el host.
/// <list type="bullet">
/// <item>Meta sólo refresca un token con más de 24 h: uno más nuevo (la fecha del secreto) se deja para la próxima.</item>
/// <item>Un 4xx de Meta es definitivo: la conexión pasa a <c>NeedsAttention</c> con <c>token_expired</c> por
/// <see cref="IConnectionHealthReporter"/>, que audita y publica. La persona vuelve a conectar.</item>
/// <item>Timeout, red o 5xx se registran y esperan a la próxima corrida.</item>
/// <item>El token nuevo entra por <see cref="IntegrationConnection.Update"/>, que lo cifra y marca la verificación; un
/// <c>PUT</c> en el medio choca por versión y la conexión vuelve en la próxima corrida.</item>
/// <item>Lo mismo si el choque de versión sale al reportar el rechazo: esa conexión cuenta como diferida y la corrida sigue
/// con las demás (owner, 2026-11-14), como en <c>ShopifyTokenRefreshWorker</c>.</item>
/// <item>Un solo refresco por conexión (owner, 2026-11-14, réplicas múltiples): todo va bajo
/// <c>pg_try_advisory_xact_lock(InstagramTokenLock.Namespace, hashtext(id))</c>, tomado antes de leer la conexión y de llamar
/// a Meta. Si Meta invalida el token viejo al refrescar, el perdedor guardaría uno muerto o recibiría un 4xx y marcaría la
/// conexión sin motivo, y ese camino no pasa por el <c>Version</c>. Ocupado, se difiere y vuelve en la próxima corrida. El
/// guardado del token o del rechazo confirma la transacción con el candado tomado; cualquier otra salida la deshace.</item>
/// <item>Con la eliminación de la empresa pedida no se llama a Meta ni se guarda nada: la conexión cuenta como diferida (tarjeta 623).</item>
/// </list>
/// <see cref="FirstRunCompletion"/> se completa siempre tras la primera corrida: las pruebas la esperan.
/// </summary>
internal sealed partial class InstagramTokenRefreshWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<InstagramRefreshOptions> options,
    ILogger<InstagramTokenRefreshWorker> logger) : BackgroundService
{
    /// <summary>Meta: «the token must be at least 24 hours old».</summary>
    public static readonly TimeSpan MinimumTokenAge = TimeSpan.FromHours(24);

    private readonly TaskCompletionSource _firstRun = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task FirstRunCompletion => _firstRun.Task;

    internal TimeSpan Interval { get; } = TimeSpan.FromMinutes(Math.Max(1, options.Value.RefreshIntervalMinutes));

    internal TimeSpan RefreshBefore { get; } = TimeSpan.FromDays(Math.Max(1, options.Value.RefreshBeforeExpiryDays));

    [LoggerMessage(Level = LogLevel.Information, Message = "instagram token refresh finished: {Refreshed} refreshed, {Rejected} rejected, {Deferred} deferred")]
    private static partial void LogFinished(ILogger logger, int refreshed, int rejected, int deferred);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Instagram connection {ConnectionId}: Meta rejected the token refresh (HTTP {HttpStatus}, code {Code}); the connection needs attention.")]
    private static partial void LogRejected(ILogger logger, Guid connectionId, int httpStatus, int? code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Instagram connection {ConnectionId}: the token refresh could not reach Meta ({Reason}); it is retried on the next run.")]
    private static partial void LogDeferred(ILogger logger, Guid connectionId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Instagram connection {ConnectionId}: the connection changed while its rejected token was being reported; it is retried on the next run.")]
    private static partial void LogRejectConflict(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Instagram connection {ConnectionId}: another process holds its token lock; it is retried on the next run.")]
    private static partial void LogLocked(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Instagram token refresh failed; it runs again on the next interval.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    // Card 594: the loop is the shared one (PeriodicLoop). FirstRunCompletion completes in a finally of the tick, so it also does when the
    // first run fails.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(nameof(InstagramTokenRefreshWorker), Interval),
            async cancellationToken =>
            {
                try
                {
                    await RunOnceAsync(cancellationToken);
                }
                finally
                {
                    _firstRun.TrySetResult();
                }
            },
            exception => LogFailed(logger, exception),
            stoppingToken);

    internal async Task<InstagramRefreshRunResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Guid> due;
        DateTimeOffset now;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            var dbContext = scope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
            var providerKey = IntegrationProviders.Instagram.Key;
            var candidates = await dbContext.Connections
                .AsNoTracking()
                .Where(connection => connection.ProviderKey == providerKey && connection.Status == ConnectionStatus.Active)
                .Select(connection => new { connection.Id, connection.Fields })
                .ToListAsync(cancellationToken);
            due = candidates
                .Where(candidate => IsDue(candidate.Fields.GetValueOrDefault(InstagramFieldKeys.TokenExpiresAt), now, RefreshBefore))
                .Select(candidate => candidate.Id)
                .ToList();
        }

        var refreshed = 0;
        var rejected = 0;
        var deferred = 0;
        foreach (var connectionId in due)
        {
            switch (await RefreshOneAsync(connectionId, now, cancellationToken))
            {
                case Outcome.Refreshed:
                    refreshed++;
                    break;
                case Outcome.Rejected:
                    rejected++;
                    break;
                default:
                    deferred++;
                    break;
            }
        }

        LogFinished(logger, refreshed, rejected, deferred);
        return new InstagramRefreshRunResult(refreshed, rejected, deferred);
    }

    /// <summary>Sin fecha legible se refresca: es mejor un refresco de más que un token vencido sin aviso.</summary>
    internal static bool IsDue(string? tokenExpiresAt, DateTimeOffset now, TimeSpan refreshBefore) =>
        !DateTimeOffset.TryParse(tokenExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expiresAt)
        || expiresAt - now <= refreshBefore;

    private enum Outcome
    {
        Refreshed,
        Rejected,
        Deferred,
    }

    private async Task<Outcome> RefreshOneAsync(Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IntegrationsDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var gateway = scope.ServiceProvider.GetRequiredService<IInstagramLoginGateway>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>();
        // Disponer la transacción sin guardar la deshace y suelta el candado: así salen los retornos tempranos.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await unitOfWork.TryLockInstagramTokenAsync(connectionId, cancellationToken))
        {
            // Otra réplica o una corrida solapada la está refrescando.
            LogLocked(logger, connectionId);
            return Outcome.Deferred;
        }

        var connection = await dbContext.Connections.SingleOrDefaultAsync(connection => connection.Id == connectionId, cancellationToken);
        if (connection is not { Status: ConnectionStatus.Active })
        {
            return Outcome.Deferred;
        }

        // Tarjeta 623: con la eliminación pedida no se llama a Meta ni se guarda. La baja corre al comienzo de la eliminación y el token
        // (60 días, margen de 15) sigue vigente; refrescarlo a la vez podría dejarle a la baja un token ya cambiado.
        if (await scope.ServiceProvider.GetRequiredService<ITenantDeletionState>()
            .IsDeletionRequestedAsync(connection.TenantId, cancellationToken))
        {
            return Outcome.Deferred;
        }

        var secret = connection.Secrets.FirstOrDefault(stored => string.Equals(stored.FieldKey, InstagramFieldKeys.AccessToken, StringComparison.Ordinal));
        if (secret is null || now - secret.UpdatedAt < MinimumTokenAge)
        {
            return Outcome.Deferred;
        }

        if (!protector.TryUnprotect(connection.Id, secret.FieldKey, secret.Protected, out var current))
        {
            // Llave retirada o bytes dañados: la pantalla ya lo muestra como no legible; reconectar lo arregla.
            LogDeferred(logger, connection.Id, "unreadable_secret");
            return Outcome.Deferred;
        }

        var refreshedToken = await gateway.RefreshAsync(current, cancellationToken);
        if (!refreshedToken.Succeeded || refreshedToken.Value is not { } token || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            var failure = refreshedToken.Failure ?? new GraphFailure(0, null, null, "no_token");
            if (failure.HttpStatus is 0 or 408 or >= 500)
            {
                LogDeferred(logger, connection.Id, failure.Reason);
                return Outcome.Deferred;
            }

            LogRejected(logger, connection.Id, failure.HttpStatus, failure.Code);
            try
            {
                // El guardado del reporte confirma la transacción, con el candado todavía tomado.
                await scope.ServiceProvider.GetRequiredService<IConnectionHealthReporter>()
                    .ReportCredentialsRejectedAsync(connection.TenantId, connection.Id, ConnectionFailureCodes.TokenExpired, cancellationToken);
                return Outcome.Rejected;
            }
            catch (RequestConcurrencyException)
            {
                // Otro guardado cambió la conexión entre la lectura y el reporte: vuelve en la próxima corrida, y las que
                // vienen detrás en esta lista se siguen refrescando.
                LogRejectConflict(logger, connection.Id);
                return Outcome.Deferred;
            }
        }

        var provider = IntegrationProviders.Instagram;
        var fields = new Dictionary<string, string>(connection.Fields, StringComparer.Ordinal)
        {
            [InstagramFieldKeys.TokenExpiresAt] = ConnectInstagramHandler.TokenExpiry(now, token.ExpiresIn),
        };
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal) { [InstagramFieldKeys.AccessToken] = token.AccessToken };
        connection.Update(provider, connection.Name, fields, secrets, protector.Protect, now, verified: true);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Outcome.Refreshed;
        }
        catch (RequestConcurrencyException)
        {
            // Un PUT guardó esta conexión en el medio: vuelve en la próxima corrida.
            return Outcome.Deferred;
        }
    }
}
