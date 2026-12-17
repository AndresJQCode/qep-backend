using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>Las fases opcionales que aceptó el cliente, sin <c>If-Match</c>: la vista previa no compite con nadie porque no escribe.</summary>
public sealed record PreviewProjectApprovalQuery(Guid TenantId, Guid QuotationId, PreviewProjectApprovalRequest Request)
    : IQuery<ProjectPlanPricingDto>;

/// <summary>
/// El precio que quedaría congelado al aprobar con esa selección, sin persistir nada (tarjeta 526). Aprueba <b>en memoria</b> un agregado
/// leído sin rastreo y dibuja la foto con el mismo compositor del detalle, así que recorre exactamente el código que congela y el total
/// coincide por construcción. El orden es el de aprobar, sin la versión: gestor → validador → 404 → estado → fases. La fecha (hoy de la
/// empresa), el medio (<see cref="ProjectApprovalChannel.Other"/>) y quién la registra no entran en ningún monto y la respuesta no los
/// devuelve: sólo satisfacen la firma del dominio. Sin historial, auditoría, evento ni <c>SaveChangesAsync</c>.
/// </summary>
public sealed class PreviewProjectApprovalHandler(
    IQuotationRepository repository,
    ITenantClock tenantClock,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IValidator<PreviewProjectApprovalRequest> validator,
    ProjectQuotationComposer composer)
    : IQueryHandler<PreviewProjectApprovalQuery, ProjectPlanPricingDto>
{
    public async Task<ProjectPlanPricingDto> HandleAsync(
        PreviewProjectApprovalQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);
        // Sin rastreo: la aprobación muta el agregado en memoria y no puede quedar nada en el change tracker que un SaveChangesAsync del
        // mismo scope llegue a persistir.
        var quotation = await ProjectQuotationLoader.LoadUntrackedAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);

        // El mismo paso que aprobar (tarjeta 528), sin fecha: vale «hoy» de la empresa.
        await ProjectApprovalApplication.ApplyAsync(
            quotation,
            query.Request.AcceptedOptionalPhaseIds!,
            approvedOn: null,
            ProjectApprovalChannel.Other,
            query.TenantId,
            membershipDirectory,
            executionContext,
            tenantClock,
            cancellationToken);

        return await composer.ComposePricingAsync(query.TenantId, quotation, cancellationToken);
    }
}
