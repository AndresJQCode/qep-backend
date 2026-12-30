namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Spec 2026-12-30 (restaurante, salón y mesas), «Permisos». Los cuatro exigen la capacidad <c>restaurant</c> (RequiredModules) y
/// cada uno necesita su política en AddAuthorization: sin ella, RequireAuthorization no resuelve y el síntoma es 500, no 403.
/// </summary>
public static class RestaurantPermissions
{
    public const string TableRead = "restaurant.table.read";

    /// <summary>Abrir, mover y liberar la cuenta de una mesa. No cobra.</summary>
    public const string TableServe = "restaurant.table.serve";

    public const string LayoutManage = "restaurant.layout.manage";

    /// <summary>
    /// Nace sin ruta que lo use (D-15): una plantilla se siembra una sola vez, así que el rol «Cocina» tiene que traerlo desde
    /// el principio. Las comandas llegan en la rebanada 3.
    /// </summary>
    public const string KitchenOperate = "restaurant.kitchen.operate";
}
