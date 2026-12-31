using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Spec 909, «Tiempo real»: los tópicos del restaurante en el hub global. El prefijo es lo anterior al primer <c>:</c>.</summary>
public static class RestaurantRealtimeTopics
{
    public const string Prefix = "restaurant";

    public const string Floor = $"{Prefix}:floor";

    public const string Kitchen = $"{Prefix}:kitchen";
}

/// <summary>Los nombres de los eventos: la pantalla los escucha tal cual. El cuerpo es sólo <c>{ checkId }</c>.</summary>
public static class RestaurantRealtimeEvents
{
    /// <summary><c>checkId</c> nulo cuando el cambio es del salón entero.</summary>
    public const string FloorChanged = "restaurantFloorChanged";

    public const string KitchenChanged = "restaurantKitchenChanged";
}

/// <summary>
/// Quién puede escuchar el salón y la cocina (spec 909). Vive en Application para no agregar referencias a <c>Pos.Api</c>; el
/// autorizador del hub sólo la llama. Exige el tópico exacto, el módulo <c>restaurant</c> prendido (la regla de
/// <c>TenantModuleGuard</c>: un tenant sin fila, el stub de desarrollo, no se niega) y el permiso que el miembro tiene ahora.
/// </summary>
public sealed class RestaurantRealtimeAccess(ITenantModules tenantModules, IPosMemberPermissions members)
{
    public const string ForbiddenCode = "restaurant.realtime.topic_forbidden";

    public async Task<bool> CanSubscribeAsync(Guid tenantId, Guid memberId, string topic, CancellationToken cancellationToken)
    {
        var permission = topic switch
        {
            RestaurantRealtimeTopics.Floor => RestaurantPermissions.TableRead,
            RestaurantRealtimeTopics.Kitchen => RestaurantPermissions.KitchenOperate,
            _ => null,
        };
        if (permission is null)
        {
            return false;
        }

        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        if (modules is not null && !modules.IsEnabled(TenantModuleKeys.Restaurant))
        {
            return false;
        }

        return await members.HasAsync(tenantId, memberId, permission, cancellationToken);
    }
}

/// <summary>
/// Avisa que algo cambió; la pantalla relee por HTTP. Se llama justo después del commit. No recibe
/// <c>CancellationToken</c>: que quien actuó cierre la pestaña no deja a los demás sin aviso.
/// </summary>
public interface IRestaurantRealtime
{
    Task FloorChangedAsync(Guid tenantId, Guid? checkId);

    Task KitchenChangedAsync(Guid tenantId, Guid? checkId);
}
