namespace Modules.Purchases.Application;

// Tres segmentos, module.resource.action, como los demás permisos. Sobre las órdenes, dos y no más: leer incluye la lista, el
// detalle y el PDF; gestionar incluye crear, editar, borrar, enviar, confirmar, recibir y cancelar.
public static class PurchasesPermissions
{
    public const string OrderRead = "purchases.order.read";

    public const string OrderManage = "purchases.order.manage";

    /// <summary>Cambiar los ajustes de Compras por tenant (spec 2026-12-03). Leerlos pide <see cref="OrderRead"/>.</summary>
    public const string SettingsManage = "purchases.settings.manage";
}
