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
/// Avisa que algo cambió; la pantalla relee por HTTP. Se llama justo después del commit. No recibe
/// <c>CancellationToken</c>: que quien actuó cierre la pestaña no deja a los demás sin aviso.
/// </summary>
public interface IRestaurantRealtime
{
    Task FloorChangedAsync(Guid tenantId, Guid? checkId);

    Task KitchenChangedAsync(Guid tenantId, Guid? checkId);
}
