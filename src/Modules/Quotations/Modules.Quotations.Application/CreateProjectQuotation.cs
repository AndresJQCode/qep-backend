using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record CreateProjectQuotationCommand(Guid TenantId, CreateProjectQuotationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Crea la cotización de proyecto con plan (spec 2026-12-15 §2): el líder la abre directamente, sin ticket, con el cliente, el
/// nombre, lo que pidió el cliente y quién estima. Nace en borrador y en estimación, sin vigencia, sin partes ni cuenta. El alta
/// es la de <see cref="ProjectQuotationOpening"/>.
/// </summary>
public sealed class CreateProjectQuotationHandler(
    ProjectQuotationOpening opening,
    IQuotationProjectMembers projectMembers,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IValidator<CreateProjectQuotationRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<CreateProjectQuotationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        CreateProjectQuotationCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var request = command.Request;
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var leadId = request.LeadMemberId!.Value;
        var estimatorId = request.EstimatorMemberId!.Value;
        await ProjectPlanMembers.EnsureEligibleAsync(
            projectMembers, command.TenantId, leadId, estimatorId, cancellationToken);
        var createdBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);

        var quotation = await opening.OpenAsync(
            new ProjectQuotationOpeningInput(
                command.TenantId,
                request.ClientId!.Value,
                new MemberId(leadId),
                new ProjectPlanHeader(
                    request.Name!.Trim(), request.ClientRequest!.Trim(), estimatorId, request.PromisedOn),
                ProjectPlanScope.Empty,
                createdBy),
            cancellationToken);

        // Sin Source no hay clave que perder: OpenAsync devuelve la cotización o lanza.
        return await composer.ComposeAsync(command.TenantId, quotation!, cancellationToken);
    }
}
