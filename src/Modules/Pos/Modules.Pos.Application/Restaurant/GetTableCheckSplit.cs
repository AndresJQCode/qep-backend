using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.Application.Restaurant;

/// <param name="Parts">En cuántas partes; ausente es inválido.</param>
public sealed record GetTableCheckSplitQuery(Guid TenantId, Guid CheckId, int? Parts) : IQuery<TableCheckSplitDto>;

/// <summary>Reparte lo que falta por pagar en partes iguales (spec 913). Sólo calcula: lee sin candado y no guarda nada.</summary>
public sealed class GetTableCheckSplitHandler(
    ITableCheckRepository checks,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    TableCheckDetails details)
    : IQueryHandler<GetTableCheckSplitQuery, TableCheckSplitDto>
{
    public async Task<TableCheckSplitDto> HandleAsync(GetTableCheckSplitQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, PosPermissions.SaleCreate);
        // Como al cobrar: pos.sale.create sólo exige la capacidad pos.
        await TenantModuleGuard.EnsureEnabledAsync(
            tenantModules, query.TenantId, TenantModuleKeys.Restaurant, cancellationToken);

        var check = await checks.FindWithRoundsAsync(
                query.TenantId, new TableCheckId(query.CheckId), forUpdate: false, cancellationToken)
            ?? throw TableCheckErrors.NotFound(query.CheckId);
        check.EnsureOpen();
        if (query.Parts is not { } parts || parts is < RestaurantLimits.MinSplitParts or > RestaurantLimits.MaxGuests)
        {
            throw SplitException.PartsInvalid();
        }

        var tip = await details.TipContextAsync(check, cancellationToken);
        var total = check.RemainingTotal;
        var amounts = EvenSplit.Of(total, parts, tip.Rounding);
        // Sin consumo, o menos unidades que partes: alguien pagaría nada.
        if (amounts.Any(amount => amount <= 0))
        {
            throw SplitException.PartsInvalid();
        }

        var suggested = Tip.Suggest(check.RemainingNetTotal(tip.EffectiveTax), tip.Percentage, tip.Rounding);
        var tips = EvenSplit.Of(suggested, parts, tip.Rounding);
        return new TableCheckSplitDto(
            check.Id.Value,
            check.Currency!,
            total,
            suggested,
            [.. amounts.Select((amount, index) => new TableCheckSplitPartDto(amount, tips[index]))]);
    }
}
