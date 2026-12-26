namespace Modules.Siigo.Application;

/// <summary>
/// El único permiso de las rutas <c>/siigo</c>, que son las de configuración (spec 2026-11-18 §5.7, tarjeta 511): es el de Facturación
/// electrónica. Siigo no ve a Invoicing (<c>SiigoLayerTests</c>), así que el código va literal; <c>CompositionRootTests</c>
/// (<c>TheSiigoSettingsPermissionIsTheInvoicingOne</c>) lo amarra a <c>InvoicingPermissions.SettingsManage</c>. Su
/// <c>PermissionDefinition</c> y su política las registra Invoicing.
/// </summary>
public static class SiigoPermissions
{
    /// <summary>Configurar las conexiones de Siigo (empresa, comprobante, impuestos, vínculos).</summary>
    public const string SettingsManage = "invoicing.settings.manage";
}
