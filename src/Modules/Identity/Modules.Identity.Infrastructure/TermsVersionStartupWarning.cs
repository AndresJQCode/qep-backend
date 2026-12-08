using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Identity.Application;

namespace Modules.Identity.Infrastructure;

/// <summary>
/// Arrancar sin <c>Terms:CurrentVersion</c> no falla, pero deja una advertencia: el alta de distribuidores falla cerrado y
/// sin el aviso sólo se ve en la pantalla del invitado. Distingue el token <c>#{…}#</c> sin resolver porque ahí la causa es
/// que la variable del pipeline no existe. Advierte en todos los ambientes: <c>Development</c> ya trae la versión.
///
/// Es un servicio hospedado y no un validador, igual que <c>OperatorTenantStartupWarning</c> (Tenancy). Pública sólo para
/// probarla sin <c>InternalsVisibleTo</c>.
/// </summary>
public sealed class TermsVersionStartupWarning(
    IOptions<TermsOptions> options,
    ILogger<TermsVersionStartupWarning> logger) : IHostedService
{
    private static readonly Action<ILogger, Exception?> LogMissingTermsVersion =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(4112, nameof(LogMissingTermsVersion)),
            "Terms:CurrentVersion is not configured: distributor sign-up and new tenants from an invitation fail closed with identity.terms.unavailable.");

    private static readonly Action<ILogger, string, Exception?> LogUnresolvedTermsVersionToken =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(4113, nameof(LogUnresolvedTermsVersionToken)),
            "Terms:CurrentVersion is the unresolved pipeline token {Token}: the pipeline variable does not exist, so it counts as not configured and distributor sign-up fails closed with identity.terms.unavailable.");

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var terms = options.Value;
        if (terms.ResolvedCurrentVersion() is null)
        {
            var configured = terms.CurrentVersion?.Trim();
            if (TermsOptions.IsUnresolvedPipelineToken(configured))
            {
                LogUnresolvedTermsVersionToken(logger, configured!, null);
            }
            else
            {
                LogMissingTermsVersion(logger, null);
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
