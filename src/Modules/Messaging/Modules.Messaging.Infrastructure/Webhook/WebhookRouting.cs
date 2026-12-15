using Microsoft.Extensions.Caching.Memory;
using Modules.Messaging.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Messaging.Infrastructure.Webhook;

/// <summary>§8.2: ruta por <c>phone_number_id</c> y módulo del tenant, con caché por pod de 60 s (D-M18).
/// Pausar o borrar tarda hasta un minuto en reflejarse; aceptado (§13). La guarda de eliminación (spec 2026-12-09 §2.5) no tiene
/// esa ventana: ver <see cref="IsTenantBeingDeletedAsync"/>.</summary>
internal sealed class WebhookRouting(
    IMessagingConnectionDirectory directory, ITenantModules tenantModules, ITenantDeletionState deletionState, IMemoryCache cache)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    /// <summary>Spec 2026-12-09 §2.5: si la empresa de una ruta tiene la eliminación pedida, el cambio se descarta sin escribir nada
    /// (<see cref="WebhookDiscardReasons.TenantDeleted"/>). Sin caché, a propósito: la ruta cacheada de una empresa ya purgada sigue
    /// saliendo un minuto, y una guarda cacheada dejaría escribir en ese minuto.</summary>
    public Task<bool> IsTenantBeingDeletedAsync(Guid tenantId, CancellationToken cancellationToken) =>
        deletionState.IsDeletionRequestedAsync(tenantId, cancellationToken);

    /// <summary>Sólo se cachea lo encontrado: un <c>null</c> cacheado descartaría por un minuto los mensajes
    /// de un número recién conectado, y el descarte no tiene vuelta atrás.</summary>
    public async Task<MessagingRoute?> FindRouteAsync(string phoneNumberId, CancellationToken cancellationToken)
    {
        var key = $"messaging:route:{phoneNumberId}";
        if (cache.TryGetValue(key, out MessagingRoute? cached) && cached is not null)
        {
            return cached;
        }

        var route = await directory.FindRouteAsync(phoneNumberId, cancellationToken);
        if (route is not null)
        {
            cache.Set(key, route, Ttl);
        }

        return route;
    }

    /// <summary>Spec 2026-10-14 §8.2: la cuenta profesional de Instagram (<c>entry[].id</c>), con la misma regla de caché.</summary>
    public async Task<MessagingRoute?> FindInstagramRouteAsync(string igUserId, CancellationToken cancellationToken)
    {
        var key = $"messaging:route:instagram:{igUserId}";
        if (cache.TryGetValue(key, out MessagingRoute? cached) && cached is not null)
        {
            return cached;
        }

        var route = await directory.FindInstagramRouteAsync(igUserId, cancellationToken);
        if (route is not null)
        {
            cache.Set(key, route, Ttl);
        }

        return route;
    }

    public Task<bool> IsModuleEnabledAsync(Guid tenantId, CancellationToken cancellationToken) =>
        cache.GetOrCreateAsync($"messaging:module:{tenantId}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Ttl;
            var set = await tenantModules.FindAsync(tenantId, cancellationToken);
            // null = el stub: no bloquea, como TenantModuleGuard.
            return set is null || set.IsEnabled(TenantModuleKeys.Messaging);
        });
}
