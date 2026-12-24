using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>Quién registra la aprobación y el instante con el que se congeló: lo que el guardado necesita después del paso común.</summary>
internal sealed record ProjectApprovalApplied(MemberId RecordedBy, DateTimeOffset ApprovedAt);

/// <summary>
/// Los pasos que aprobar a mano y su vista previa comparten (tarjeta 528), en el orden en que tienen que correr: la guarda de estado,
/// la fecha, las fases opcionales, quién registra y <see cref="Quotation.ApproveProject"/>. Los dos recorren el mismo código y por eso
/// el total de la vista previa coincide por construcción con lo que se congela. Va acá y no copiado en los dos handlers, como
/// <see cref="ProjectPricingApplication"/>. Lo que <b>no</b> está acá es lo que sólo hace aprobar: la versión esperada, el historial,
/// el evento, la auditoría y <c>SaveChangesAsync</c>.
/// </summary>
internal static class ProjectApprovalApplication
{
    /// <param name="approvedOn">La fecha que dijo el líder; <c>null</c> en la vista previa, que usa «hoy» de la empresa.</param>
    public static async Task<ProjectApprovalApplied> ApplyAsync(
        Quotation quotation,
        IEnumerable<Guid> acceptedOptionalPhaseIds,
        DateOnly? approvedOn,
        ProjectApprovalChannel channel,
        Guid tenantId,
        IMembershipDirectory membershipDirectory,
        IExecutionContext executionContext,
        ITenantClock tenantClock,
        CancellationToken cancellationToken)
    {
        // Los 422 de estado van antes que los de campo: no tiene sentido marcar la fecha de una cotización que no se puede aprobar.
        quotation.EnsureProjectApprovable();

        // «Hoy» es el de la empresa y no el de UTC: entre las 19:00 y la medianoche de Bogotá ya es «mañana» para el reloj del servidor.
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        if (approvedOn > calendar.Today)
        {
            throw new ValidationException(
                [new ValidationFailure(
                    nameof(ApproveProjectQuotationRequest.ApprovedOn), "La fecha de aprobación no puede ser posterior a hoy.")]);
        }

        var accepted = ProjectAcceptedPhases.EnsureOptionalOf(quotation, acceptedOptionalPhaseIds);

        var recordedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, tenantId, cancellationToken);
        quotation.ApproveProject(approvedOn ?? calendar.Today, channel, accepted, recordedBy, calendar.UtcNow);
        // Las opcionales aceptadas pueden pasar el total de lo que cabe (tarjeta 753), y la vista previa tiene que decirlo.
        quotation.EnsureAmountsFit();
        return new ProjectApprovalApplied(recordedBy, calendar.UtcNow);
    }
}
