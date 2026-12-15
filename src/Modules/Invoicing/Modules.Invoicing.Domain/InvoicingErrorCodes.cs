namespace Modules.Invoicing.Domain;

/// <summary>
/// Códigos estables de error de Facturación electrónica (spec 2026-12-15 §2). El mapeo a HTTP vive en <c>ApiExceptionHandler</c>;
/// acá sólo el contrato.
/// </summary>
public static class InvoicingErrorCodes
{
    /// <summary>409: la conexión que se suelta tiene facturas en envío o por confirmar.</summary>
    public const string AssignmentOpenInvoices = "invoicing.assignment.open_invoices";

    /// <summary>409: la conexión ya factura para otra empresa.</summary>
    public const string AssignmentConnectionTaken = "invoicing.assignment.connection_taken";

    /// <summary>422 (campo <c>connectionId</c>): ningún proveedor de facturación lista esa conexión.</summary>
    public const string AssignmentConnectionInvalid = "invoicing.assignment.connection_invalid";

    /// <summary>422 (campo <c>companyId</c>): la empresa no está activa o ya no existe. No está en el contrato aprobado: el candado
    /// de referencias de la empresa exige un código para «la empresa ya no está» (spec §8, D-3).</summary>
    public const string AssignmentCompanyInvalid = "invoicing.assignment.company_invalid";
}
