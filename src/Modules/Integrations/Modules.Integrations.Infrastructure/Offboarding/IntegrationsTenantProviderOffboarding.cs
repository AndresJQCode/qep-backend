using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Integrations.Application;
using Modules.Integrations.Application.Shopify;
using Modules.Integrations.Domain;
using Modules.Integrations.Infrastructure.Persistence;

namespace Modules.Integrations.Infrastructure.Offboarding;

/// <summary>
/// Spec 2026-12-10 §2.5 y §2.6: al eliminar una empresa, la baja ante Meta y Shopify de lo que ninguna otra empresa usa, en este
/// orden: WhatsApp (una llamada por WABA, aunque la empresa tenga varios números en ella), Instagram y Shopify. Corre antes de que
/// <see cref="IntegrationsTenantDataPurger"/> borre los tokens, y sólo lee el esquema <c>integrations</c>.
/// <list type="bullet">
/// <item>Una WABA con un número de otra empresa queda <see cref="ProviderOffboardingOutcome.KeptShared"/>: el índice de
/// <c>(provider_key, account_id)</c> de las rutas no es único. Una cuenta de Instagram no puede compartirse
/// (<c>IX_connection_routes_provider_external</c> es único), así que no se pregunta.</item>
/// <item>Una tienda que otra empresa está enlazando (o una instalación iniciada desde Shopify), canjeada y vigente, queda
/// <see cref="ProviderOffboardingOutcome.KeptShared"/>: <c>appUninstall</c> le quitaría la app.</item>
/// <item>Una tienda con la app ya desinstalada es <see cref="ProviderOffboardingOutcome.AlreadyGone"/>; un token vencido es
/// <c>token_expired</c> sin llamar: no se refresca (sólo lo hace <c>ShopifyTokenRefreshWorker</c> bajo su candado).</item>
/// <item>Cada llamada va aislada: un fallo del proveedor o lo inesperado de una llamada vuelve como Failed con un código fijo y la
/// siguiente cuenta se intenta igual. Lo que lanza la base sube. Todo cabe en <see cref="Budget"/>: el lease del primer intento de la
/// eliminación no se renueva.</item>
/// <item>Los logs llevan la cuenta y el código, nunca el token, la respuesta ni el mensaje de una excepción.</item>
/// </list>
/// </summary>
internal sealed partial class IntegrationsTenantProviderOffboarding(
    IntegrationsDbContext dbContext,
    ISecretProtector protector,
    IWhatsAppSignupGateway whatsApp,
    IInstagramLoginGateway instagram,
    IShopifyAdminGateway shopify,
    IClock clock,
    ILogger<IntegrationsTenantProviderOffboarding> logger) : ITenantProviderOffboarding
{
    internal static readonly TimeSpan DefaultBudget = TimeSpan.FromMinutes(3);

    internal const string TokenExpired = "token_expired";
    internal const string NoToken = "no_token";
    internal const string BudgetExhausted = "budget_exhausted";
    internal const string UnexpectedError = "unexpected_error";

    /// <summary>Lo que puede durar toda la baja; la prueba del presupuesto lo baja.</summary>
    internal TimeSpan Budget { get; set; } = DefaultBudget;

    public string Source => "integrations";

    [LoggerMessage(Level = LogLevel.Information, Message = "Provider offboarding of tenant {TenantId}: {Provider} {Account} {Outcome} ({Reason})")]
    private static partial void LogResult(
        ILogger logger, Guid tenantId, string provider, string account, ProviderOffboardingOutcome outcome, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider offboarding of tenant {TenantId}: {Provider} {Account} failed with {ExceptionType}")]
    private static partial void LogUnexpected(ILogger logger, Guid tenantId, string provider, string account, string exceptionType);

    public async Task<IReadOnlyList<ProviderOffboardingResult>> OffboardAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var whatsAppKey = IntegrationProviders.WhatsAppCloud.Key;
        var instagramKey = IntegrationProviders.Instagram.Key;
        var shopifyKey = IntegrationProviders.Shopify.Key;
        var routes = await dbContext.Routes.AsNoTracking()
            .Where(route => route.TenantId == tenantId
                && (route.ProviderKey == whatsAppKey || route.ProviderKey == instagramKey || route.ProviderKey == shopifyKey))
            .ToListAsync(cancellationToken);
        if (routes.Count == 0)
        {
            return [];
        }

        var connectionIds = routes.Select(route => route.ConnectionId).Distinct().ToList();
        var connections = await dbContext.Connections.AsNoTracking()
            .Where(connection => connection.TenantId == tenantId && connectionIds.Contains(connection.Id))
            .ToDictionaryAsync(connection => connection.Id, cancellationToken);

        var wabas = routes
            .Where(route => route.ProviderKey == whatsAppKey && route.AccountId is not null)
            .GroupBy(route => route.AccountId!, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToList();
        var wabaIds = wabas.Select(group => group.Key).ToList();
        var sharedWabas = wabaIds.Count == 0
            ? []
            : (await dbContext.Routes.AsNoTracking()
                .Where(route => route.ProviderKey == whatsAppKey
                    && route.AccountId != null
                    && wabaIds.Contains(route.AccountId!)
                    && route.TenantId != tenantId)
                .Select(route => route.AccountId!)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var stores = routes
            .Where(route => route.ProviderKey == shopifyKey)
            .OrderBy(route => route.ExternalId, StringComparer.Ordinal)
            .ToList();
        var storeDomains = stores.Select(route => route.ExternalId).ToList();
        var sharedStores = storeDomains.Count == 0
            ? []
            : (await dbContext.ShopifyInstalls.AsNoTracking()
                .Where(install => storeDomains.Contains(install.ShopDomain)
                    && install.ProtectedToken != null
                    && install.ExpiresAt > now
                    && install.InitiatedTenantId != tenantId)
                .Select(install => install.ShopDomain)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        var results = new List<ProviderOffboardingResult>();

        foreach (var waba in wabas)
        {
            if (sharedWabas.Contains(waba.Key))
            {
                results.Add(Record(tenantId, new ProviderOffboardingResult(whatsAppKey, waba.Key, ProviderOffboardingOutcome.KeptShared, null)));
                continue;
            }

            // Una llamada por WABA: el token de la primera conexión de la empresa con esa WABA que se deja descifrar.
            var token = waba
                .Select(route => connections.GetValueOrDefault(route.ConnectionId))
                .OfType<IntegrationConnection>()
                .OrderBy(connection => connection.Id)
                .Select(connection => ReadToken(connection, WhatsAppCloudFieldKeys.AccessToken))
                .FirstOrDefault(value => value is not null);
            results.Add(await CallAsync(
                tenantId, whatsAppKey, waba.Key, token,
                async accessToken => Reason(await whatsApp.UnsubscribeAppAsync(waba.Key, accessToken, budget.Token)),
                cancellationToken, budget.Token));
        }

        foreach (var route in routes.Where(route => route.ProviderKey == instagramKey).OrderBy(route => route.ExternalId, StringComparer.Ordinal))
        {
            var connection = connections.GetValueOrDefault(route.ConnectionId);
            if (connection is not null && IsExpired(connection.Fields.GetValueOrDefault(InstagramFieldKeys.TokenExpiresAt), now))
            {
                results.Add(Record(tenantId, Failed(instagramKey, route.ExternalId, TokenExpired)));
                continue;
            }

            results.Add(await CallAsync(
                tenantId, instagramKey, route.ExternalId, connection is null ? null : ReadToken(connection, InstagramFieldKeys.AccessToken),
                async accessToken => Reason(await instagram.UnsubscribeAsync(route.ExternalId, accessToken, budget.Token)),
                cancellationToken, budget.Token));
        }

        foreach (var route in stores)
        {
            var connection = connections.GetValueOrDefault(route.ConnectionId);
            if (connection is { Status: ConnectionStatus.NeedsAttention }
                && string.Equals(connection.LastFailureCode, ConnectionFailureCodes.AppUninstalled, StringComparison.Ordinal))
            {
                results.Add(Record(tenantId, new ProviderOffboardingResult(shopifyKey, route.ExternalId, ProviderOffboardingOutcome.AlreadyGone, null)));
                continue;
            }

            if (sharedStores.Contains(route.ExternalId))
            {
                results.Add(Record(tenantId, new ProviderOffboardingResult(shopifyKey, route.ExternalId, ProviderOffboardingOutcome.KeptShared, null)));
                continue;
            }

            if (connection is not null && ShopifyTokenRefresh.IsExpired(connection.Fields.GetValueOrDefault(ShopifyFieldKeys.TokenExpiresAt), now))
            {
                results.Add(Record(tenantId, Failed(shopifyKey, route.ExternalId, TokenExpired)));
                continue;
            }

            results.Add(await CallAsync(
                tenantId, shopifyKey, route.ExternalId, connection is null ? null : ReadToken(connection, ShopifyFieldKeys.AccessToken),
                async accessToken =>
                {
                    await shopify.UninstallAppAsync(route.ExternalId, accessToken, budget.Token);
                    return null;
                },
                cancellationToken, budget.Token));
        }

        return results;
    }

    /// <summary>Una llamada al proveedor, aislada. Devuelve el motivo del fallo o null si salió bien.</summary>
    private async Task<ProviderOffboardingResult> CallAsync(
        Guid tenantId,
        string provider,
        string account,
        string? token,
        Func<string, Task<string?>> call,
        CancellationToken cancellationToken,
        CancellationToken budgetToken)
    {
        if (budgetToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Record(tenantId, Failed(provider, account, BudgetExhausted));
        }

        if (token is null)
        {
            return Record(tenantId, Failed(provider, account, NoToken));
        }

        string? reason;
        try
        {
            reason = await call(token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // El apagado del host: sube, y el intento cuenta como fallido.
            throw;
        }
        catch (OperationCanceledException) when (budgetToken.IsCancellationRequested)
        {
            reason = BudgetExhausted;
        }
        catch (ShopifyGatewayException exception)
        {
            reason = Reason(exception);
        }
        catch (Exception exception)
        {
            // Sin el mensaje: podría citar un valor.
            LogUnexpected(logger, tenantId, provider, account, exception.GetType().Name);
            reason = UnexpectedError;
        }

        return Record(tenantId, reason is null
            ? new ProviderOffboardingResult(provider, account, ProviderOffboardingOutcome.Done, null)
            : Failed(provider, account, reason));
    }

    private ProviderOffboardingResult Record(Guid tenantId, ProviderOffboardingResult result)
    {
        LogResult(logger, tenantId, result.Provider, result.Account, result.Outcome, result.Reason ?? "-");
        return result;
    }

    private static ProviderOffboardingResult Failed(string provider, string account, string reason) =>
        new(provider, account, ProviderOffboardingOutcome.Failed, reason);

    private string? ReadToken(IntegrationConnection connection, string fieldKey) =>
        connection.Secrets.FirstOrDefault(secret => string.Equals(secret.FieldKey, fieldKey, StringComparison.Ordinal)) is { } secret
        && protector.TryUnprotect(connection.Id, secret.FieldKey, secret.Protected, out var token)
            ? token
            : null;

    // El vencimiento de Instagram viaja en el mismo formato que el de Shopify (ISO 8601 "O", UTC): ShopifyTokenRefresh.Format.
    private static bool IsExpired(string? tokenExpiresAt, DateTimeOffset now) => ShopifyTokenRefresh.IsExpired(tokenExpiresAt, now);

    private static string? Reason(GraphResult<bool> result) =>
        result.Failure switch
        {
            null => null,
            { Code: { } code } => $"graph_{code}",
            { } failure => failure.Reason,
        };

    private static string Reason(ShopifyGatewayException exception) =>
        exception switch
        {
            { Kind: ShopifyGatewayFailure.Rejected, Status: 200 } => "user_errors",
            { Kind: ShopifyGatewayFailure.Rejected, Status: { } status } => $"http_{status}",
            { Kind: ShopifyGatewayFailure.Unreachable, Status: { } status } => $"http_{status}",
            { Kind: ShopifyGatewayFailure.Unreachable } => "unreachable",
            { Kind: ShopifyGatewayFailure.Invalid } => "invalid_response",
            _ => UnexpectedError,
        };
}
