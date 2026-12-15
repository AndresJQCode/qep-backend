namespace Modules.Invoicing.Application;

/// <summary>Las acciones de auditoría de Facturación electrónica (spec 2026-12-15 §2). Son contrato con la pantalla de auditoría: no se
/// renombran.</summary>
public static class InvoicingAuditActions
{
    /// <summary>Una empresa cambió de proveedor de facturación o de conexión, o dejó de facturar. Lleva los nombres de lo que cambió, nunca
    /// ids ni credenciales.</summary>
    public const string AssignmentChanged = "invoicing.assignment.changed";

    /// <summary>El recurso de la entrada: la empresa a la que se le cambió la asignación.</summary>
    public const string CompanyResourceType = "company";
}
