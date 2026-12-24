namespace Modules.Invoicing.Application;

/// <summary>Políticas que exigen más de un permiso. Viven fuera de <see cref="InvoicingPermissions"/> para que el descubrimiento de permisos no
/// las cuente como permisos: no se asignan a un rol. Cuáles exigen lo dice su registro en el composition root.</summary>
public static class InvoicingPolicies
{
    /// <summary>La factura de un cobro de proyecto (spec 2026-12-23, tarjeta 676): el de emitir facturas <b>y</b> el de cobros de Proyectos.</summary>
    public const string ProjectChargeInvoice = "invoicing.project_charge.invoice";
}
