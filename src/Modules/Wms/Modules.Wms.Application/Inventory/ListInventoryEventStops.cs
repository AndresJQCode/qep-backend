using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

public sealed record ListInventoryEventStopsQuery(Guid TenantId, string? Status, int Page, int PageSize) : IQuery<InventoryEventStopPageDto>;

/// <summary>Un estado que no es un nombre exacto del enum es un 422 <c>validation.failed</c> con la clave del campo.</summary>
public sealed class ListInventoryEventStopsValidator : AbstractValidator<ListInventoryEventStopsQuery>
{
    public ListInventoryEventStopsValidator()
    {
        RuleFor(query => query.Status)
            .Must(status => Enum.GetNames<InventoryEventStopStatus>().Contains(status, StringComparer.Ordinal))
            .When(query => !string.IsNullOrWhiteSpace(query.Status))
            .WithMessage($"The status must be one of: {string.Join(", ", Enum.GetNames<InventoryEventStopStatus>())}.");
    }
}

/// <summary>La bandeja de eventos de inventario detenidos (spec 2026-11-28 §4): las <c>Stopped</c> primero, filtrable por estado, con
/// los conteos de los tres estados. Lo que se ve es un error interno: exige <c>wms.inventory_event.manage</c>.</summary>
public sealed class ListInventoryEventStopsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IInventoryEventStops stops,
    InventoryEventStopComposer composer,
    IValidator<ListInventoryEventStopsQuery> validator)
    : IQueryHandler<ListInventoryEventStopsQuery, InventoryEventStopPageDto>
{
    public async Task<InventoryEventStopPageDto> HandleAsync(ListInventoryEventStopsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.InventoryEventsManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        InventoryEventStopStatus? status = string.IsNullOrWhiteSpace(query.Status) ? null : Enum.Parse<InventoryEventStopStatus>(query.Status);

        var result = await stops.ListAsync(query.TenantId, status, page, pageSize, cancellationToken);
        var counts = await stops.CountAsync(query.TenantId, cancellationToken);
        return new InventoryEventStopPageDto(
            await composer.SummariesAsync(result.Items, cancellationToken),
            page,
            pageSize,
            result.TotalCount,
            new InventoryEventStopCountsDto(counts.Stopped, counts.Retried, counts.Discarded));
    }
}
