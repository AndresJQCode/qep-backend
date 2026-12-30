namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Spec 2026-12-30 (restaurante, salón y mesas), «Permisos», y spec 907 (cancelar platos). Los cinco exigen la capacidad <c>restaurant</c> (RequiredModules) y
/// cada uno necesita su política en AddAuthorization: sin ella, RequireAuthorization no resuelve y el síntoma es 500, no 403.
/// </summary>
public static class RestaurantPermissions
{
    public const string TableRead = "restaurant.table.read";

    /// <summary>Abrir, mover y liberar la cuenta de una mesa, pedirla, enviar sus comandas y marcar lo entregado. No cobra.</summary>
    public const string TableServe = "restaurant.table.serve";

    public const string LayoutManage = "restaurant.layout.manage";

    /// <summary>Ver las comandas en la cocina y marcar los platos listos (spec 909). Es el del rol «Cocina», que no ve cuentas ni precios.</summary>
    public const string KitchenOperate = "restaurant.kitchen.operate";

    /// <summary>Cancelar, con motivo, un plato ya enviado (spec 907). Es de un encargado: ninguna plantilla sembrada lo lleva.</summary>
    public const string ItemCancel = "restaurant.item.cancel";
}
