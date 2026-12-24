using Modules.Projects.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>Un cobro de proyecto con lo que dicen de él Proyectos y Cotizaciones. Lleva la cuenta bancaria y datos del cliente: el
/// <c>ToString</c> no los escribe.</summary>
internal sealed record ProjectChargeInvoiceData(ProjectChargeInvoicingFacts Facts, ExternalProjectInvoicing External)
{
    public override string ToString() => "ProjectChargeInvoiceData { }";
}

/// <summary>
/// Junta Proyectos (el cobro, sus líneas y lo que lo frena) y Cotizaciones (a quién se le factura y sus retenciones) para el adaptador de
/// Facturación electrónica (<see cref="InvoicingProjectCharges"/>), que se lo entrega al proveedor ya leído (spec 2026-12-23, tarjetas 676 y
/// 731). Vive acá porque ningún módulo de negocio referencia a otro.
/// </summary>
internal sealed class ProjectChargeInvoiceSource(IProjectChargeInvoicing projects, IExternalProjectInvoicing quotations)
{
    public async Task<ProjectChargeInvoiceData> GetAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        var facts = await projects.GetAsync(tenantId, projectId, chargeId, cancellationToken);
        var external = await quotations.GetAsync(
            new ExternalProjectInvoicingRequest(
                tenantId,
                facts.CustomerId,
                facts.QuotationId,
                facts.CompanyId,
                facts.Currency,
                facts.Today,
                [.. facts.Lines.Select(line => new ExternalProjectInvoicingLine(line.Base, line.Service.IsService))],
                facts.Amounts.Total),
            cancellationToken);
        return new ProjectChargeInvoiceData(facts, external);
    }
}
