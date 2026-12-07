using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-07: lo que haría la copia, para que el diálogo muestre exactamente lo que se va a prender sin que
/// la pantalla sepa qué es efectivo ni calcule la diferencia.</summary>
public sealed record GetModuleCopyPreviewQuery(TenantId TenantId, TenantId TargetTenantId, Guid? SourceTenantId)
    : IQuery<OperatorModuleCopyPreviewDto>;

public sealed class GetModuleCopyPreviewValidator : AbstractValidator<GetModuleCopyPreviewQuery>
{
    public GetModuleCopyPreviewValidator()
    {
        RuleFor(query => query.SourceTenantId)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must((query, source) => source != query.TargetTenantId.Value)
            .WithMessage("The source tenant must be different from the target.")
            .OverridePropertyName("sourceTenantId");
    }
}

public sealed class GetModuleCopyPreviewHandler(
    IOperatorTenantReader reader,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant,
    IValidator<GetModuleCopyPreviewQuery> validator)
    : IQueryHandler<GetModuleCopyPreviewQuery, OperatorModuleCopyPreviewDto>
{
    public async Task<OperatorModuleCopyPreviewDto> HandleAsync(
        GetModuleCopyPreviewQuery query, CancellationToken cancellationToken)
    {
        OperatorAuthorization.EnsureAuthorized(executionContext, query.TenantId, OperatorPermissions.TenantsRead, operatorTenant);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var target = await reader.FindAsync(query.TargetTenantId, cancellationToken)
            ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");
        var source = await ModuleCopySource.LoadAsync(reader, new TenantId(query.SourceTenantId!.Value), cancellationToken);
        var copy = TenantModuleCopy.Plan(ModuleCopySource.ActiveKeys(source), ModuleCopySource.ActiveKeys(target));

        return new OperatorModuleCopyPreviewDto(
            source.TenantId,
            source.DisplayName,
            copy.ToActivate.Select(key => key.Value).ToArray(),
            copy.ToDeactivate.Select(key => key.Value).ToArray(),
            copy.Unchanged.Select(key => key.Value).ToArray());
    }
}
