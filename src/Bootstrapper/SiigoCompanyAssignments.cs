using Modules.Integrations.Domain;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 §2: el puerto de Siigo hacia la asignación común de Facturación electrónica. Siigo no referencia Invoicing
/// (<c>SiigoLayerTests</c>) ni Invoicing a Siigo (<c>InvoicingLayerTests</c>): este adaptador de Bootstrapper reenvía a
/// <see cref="InvoicingAssignments"/> con la clave del proveedor de Siigo, así la ruta vieja y la emisión de facturas pasan por las
/// mismas reglas que <c>PUT /invoicing/companies/{id}/provider</c> y no hay otra copia de ellas.
/// </summary>
internal sealed class SiigoCompanyAssignments(InvoicingAssignments assignments) : ISiigoCompanyAssignments
{
    private static string ProviderKey => IntegrationProviders.Siigo.Key;

    public Task<Guid?> FindConnectionOfCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
        assignments.FindConnectionAsync(tenantId, companyId, ProviderKey, cancellationToken);

    public async Task<SiigoCompanyAssignmentOutcome> AssignAsync(
        Guid tenantId, Guid actorId, Guid connectionId, Guid companyId, CancellationToken cancellationToken) =>
        await assignments.MoveConnectionAsync(tenantId, actorId, ProviderKey, connectionId, companyId, cancellationToken) switch
        {
            InvoicingMoveOutcome.Assigned => SiigoCompanyAssignmentOutcome.Assigned,
            InvoicingMoveOutcome.CompanyTaken => SiigoCompanyAssignmentOutcome.CompanyTaken,
            _ => throw new InvalidOperationException("Unknown move outcome."),
        };
}
