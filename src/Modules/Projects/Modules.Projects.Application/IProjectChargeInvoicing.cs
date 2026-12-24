using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Lo que un facturador necesita saber de un cobro (spec 2026-12-23, tarjeta 676). Los montos (<paramref name="Amounts"/>) son los del cobro;
/// las líneas los reparten. <paramref name="Blockers"/> son los códigos de todo lo que impide facturarlo; <paramref name="CanBePrepared"/> es
/// que está confirmado (<paramref name="IsConfirmed"/>) y tiene algo que facturar, y sólo entonces trae líneas. <paramref name="CompanyId"/> es la empresa que factura.
/// <paramref name="Account"/> es la cuenta a la que se le paga y <paramref name="Today"/> el día de la empresa. Lleva la cuenta bancaria: el
/// <c>ToString</c> no la escribe.
/// </summary>
public sealed record ProjectChargeInvoicingFacts(
    Guid ProjectId,
    Guid ChargeId,
    long Version,
    Guid CustomerId,
    Guid? QuotationId,
    Guid? CompanyId,
    string Currency,
    DateOnly Today,
    ProjectChargeAmounts Amounts,
    IReadOnlyList<ProjectInvoiceLine> Lines,
    IReadOnlyList<string> Blockers,
    bool CanBePrepared,
    bool IsConfirmed,
    ProjectBillingAccount? Account,
    Guid ResponsibleMemberId,
    string? ResponsibleName,
    string Concept,
    string Observations)
{
    public override string ToString() => "ProjectChargeInvoicingFacts { }";
}

/// <summary>
/// El cobro de un proyecto visto por un facturador (tarjeta 676). Lo implementa <see cref="ProjectChargeInvoicing"/>; el adaptador hacia
/// Facturación electrónica vive en Bootstrapper. Exige <c>projects.billing.manage</c> (403) y da 404 sin proyecto o sin cobro. No escribe.
/// </summary>
public interface IProjectChargeInvoicing
{
    Task<ProjectChargeInvoicingFacts> GetAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken);
}
