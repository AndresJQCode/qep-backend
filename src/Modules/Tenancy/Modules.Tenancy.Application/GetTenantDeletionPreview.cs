using BuildingBlocks.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Spec 2026-12-08: lo que se perdería, para el diálogo de confirmación.</summary>
public sealed record GetTenantDeletionPreviewQuery(TenantId TenantId, TenantId TargetTenantId)
    : IQuery<OperatorTenantDeletionPreviewDto>;

public sealed class GetTenantDeletionPreviewHandler(
    IOperatorTenantReader reader,
    IEnumerable<ITenantDataPurger> purgers,
    ITenantPendingData pendingData,
    IExecutionContext executionContext,
    IOperatorTenant operatorTenant)
    : IQueryHandler<GetTenantDeletionPreviewQuery, OperatorTenantDeletionPreviewDto>
{
    public async Task<OperatorTenantDeletionPreviewDto> HandleAsync(
        GetTenantDeletionPreviewQuery query, CancellationToken cancellationToken)
    {
        OperatorAuthorization.EnsureAuthorized(executionContext, query.TenantId, OperatorPermissions.TenantsDelete, operatorTenant);
        // Es lectura: no mira el estado de la empresa.
        _ = await reader.FindAsync(query.TargetTenantId, cancellationToken)
            ?? throw new ResourceNotFoundException("tenancy.tenant.not_found", "The tenant was not found.");

        var tenantId = query.TargetTenantId.Value;
        var counts = await pendingData.CountAsync(tenantId, cancellationToken);
        foreach (var purger in purgers)
        {
            counts = counts.Add(await purger.CountAsync(tenantId, cancellationToken));
        }

        var accounts = await reader.CountAccountsAsync(query.TargetTenantId, cancellationToken);
        return new OperatorTenantDeletionPreviewDto(
            counts.Invoices, counts.Orders, counts.Payments, counts.PayrollPeriods, counts.Customers, counts.Products,
            counts.Quotations, counts.Conversations, counts.Files, accounts.Deleted, accounts.LosingAccess);
    }
}
