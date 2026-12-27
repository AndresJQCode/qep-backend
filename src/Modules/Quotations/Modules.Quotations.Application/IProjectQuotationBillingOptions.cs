namespace Modules.Quotations.Application;

/// <summary>El puerto hacia Companies para lo que «Precio y pagos» ofrece cobrar: Quotations no referencia Companies.</summary>
public interface IProjectQuotationBillingOptions
{
    /// <summary>
    /// Las empresas activas del tenant por nombre, cada una con sus cuentas por banco y número. Una empresa sin cuentas sale
    /// con la lista vacía.
    /// </summary>
    Task<IReadOnlyList<ProjectQuotationBillingCompanyOption>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
}
