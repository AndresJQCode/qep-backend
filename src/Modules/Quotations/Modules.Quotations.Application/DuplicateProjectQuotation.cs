using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record DuplicateProjectQuotationCommand(
    Guid TenantId, Guid QuotationId, DuplicateProjectQuotationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Duplica una cotización de proyecto (spec 794): encabezado, líder, estimador y alcance sin precios, en una cotización
/// nueva en estimación. El original se lee sin rastreo, así que nada de aquí lo escribe. El alta es la de
/// <see cref="ProjectQuotationOpening"/>.
/// </summary>
public sealed class DuplicateProjectQuotationHandler(
    IQuotationRepository repository,
    ProjectQuotationOpening opening,
    IQuotationProjectMembers projectMembers,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IValidator<DuplicateProjectQuotationRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<DuplicateProjectQuotationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        DuplicateProjectQuotationCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var request = command.Request;
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var original = await ProjectQuotationLoader.LoadUntrackedAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        var key = ExternalKeyFor(command.QuotationId, request.ClientRequestId!.Value);

        // El reintento devuelve la copia como esté hoy, sin validar nada más: un cliente que quedó inactivo entre los dos
        // clics no lo convierte en un error.
        if (await FindCopyAsync(command.TenantId, key, cancellationToken) is { } existing)
        {
            return await composer.ComposeAsync(command.TenantId, existing, cancellationToken);
        }

        var plan = original.ProjectPlan!;
        var duplicator = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        // Quien sigue elegible se conserva; el otro pasa a quien duplica, que ya lo es por tener projects.manage.
        var eligible = await projectMembers.FindEligibleAsync(
            command.TenantId,
            [.. new[] { original.AdvisorId.Value, plan.EstimatorMemberId }.Distinct()],
            cancellationToken);
        var lead = eligible.Contains(original.AdvisorId.Value) ? original.AdvisorId : duplicator;
        var estimator = eligible.Contains(plan.EstimatorMemberId) ? plan.EstimatorMemberId : duplicator.Value;

        var quotation = await opening.OpenCopyAsync(
            new ProjectQuotationOpeningInput(
                command.TenantId,
                request.CustomerId ?? original.ClientId,
                lead,
                new ProjectPlanHeader(
                    request.Name?.Trim() ?? plan.Name, plan.ClientRequest, estimator, PromisedOn: null),
                plan.Scope.CopyForNewQuotation(),
                duplicator),
            new ProjectQuotationSource(original.QuotationNumber, key),
            cancellationToken);
        // null: otra petición con la misma clave guardó primero, y la suya es la copia.
        quotation ??= await FindCopyAsync(command.TenantId, key, cancellationToken)
            ?? throw new InvalidOperationException("The external key is taken but no quotation has it.");

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }

    /// <summary>La búsqueda por clave no trae líneas ni partes: sólo sirve para hallar el id.</summary>
    private async Task<Quotation?> FindCopyAsync(Guid tenantId, string key, CancellationToken cancellationToken) =>
        await repository.FindByExternalKeyAsync(tenantId, key, cancellationToken) is { } found
            ? await ProjectQuotationLoader.LoadUntrackedAsync(repository, tenantId, found.Id.Value, cancellationToken)
            : null;

    /// <summary>La clave del reintento, por original: el mismo <c>clientRequestId</c> sobre otra cotización crea otra copia.</summary>
    private static string ExternalKeyFor(Guid originalId, Guid clientRequestId) =>
        $"project-duplicate:{originalId}:{clientRequestId}";
}
