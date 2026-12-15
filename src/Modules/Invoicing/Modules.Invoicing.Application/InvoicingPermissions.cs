namespace Modules.Invoicing.Application;

// Tres segmentos, module.resource.action, como los demás permisos. Cada uno es el equivalente nuevo de un permiso de Siigo
// (spec 2026-12-15 §2): configurar la facturación de las empresas, emitir facturas y leer las fallas de llamadas.
public static class InvoicingPermissions
{
    public const string SettingsManage = "invoicing.settings.manage";

    public const string InvoiceIssue = "invoicing.invoice.issue";

    public const string CallsRead = "invoicing.calls.read";
}
