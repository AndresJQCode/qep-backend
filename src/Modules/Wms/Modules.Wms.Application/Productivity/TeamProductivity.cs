using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary><c>GET /warehouses/{warehouseId}/productivity</c> (spec de productividad del supervisor §6.1).</summary>
public sealed record GetWarehouseProductivityQuery(Guid TenantId, Guid WarehouseId, TeamProductivityPeriodInput Period)
    : IQuery<WarehouseProductivityDto>;

/// <summary><c>GET /warehouses/{warehouseId}/productivity/{memberId}</c> (§6.2).</summary>
public sealed record GetOperatorProductivityQuery(Guid TenantId, Guid WarehouseId, Guid MemberId, TeamProductivityPeriodInput Period)
    : IQuery<OperatorProductivityDto>;

/// <summary>
/// El resumen de la bodega. Doble capa de tenant: la política exige <c>wms.productivity.read</c> y aquí se revalidan tenant, permiso y módulo; una
/// bodega ajena o inexistente es 403, nunca 404, y se mira antes que el período. No exige permiso de tipo de tarea ni membresía: quien supervisa no
/// tiene por qué operar.
/// </summary>
public sealed class GetWarehouseProductivityHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsMemberDirectory members,
    TeamProductivityReader reader,
    TeamProductivityAudit audit,
    IValidator<GetWarehouseProductivityQuery> validator)
    : IQueryHandler<GetWarehouseProductivityQuery, WarehouseProductivityDto>
{
    public async Task<WarehouseProductivityDto> HandleAsync(GetWarehouseProductivityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.ProductivityRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var reading = await reader.ReadAsync(query.TenantId, query.WarehouseId, query.Period, null, cancellationToken);
        var computed = reading.Computed;
        var ids = computed.Operators.Select(row => row.MemberId).ToList();
        var names = await members.FindNamesAsync(query.TenantId, ids, cancellationToken);
        HashSet<Guid> active = ids.Count == 0
            ? []
            : [.. await members.ListWithPermissionAsync(query.TenantId, WmsPermissions.DocumentRead, cancellationToken)];

        // Lo último antes de responder: si la auditoría no se puede escribir, no salen datos (§8.2).
        await audit.RecordWarehouseAsync(query.TenantId, query.WarehouseId, reading, cancellationToken);
        return new WarehouseProductivityDto(
            query.WarehouseId,
            reading.Period.Period.ToString(),
            reading.Period.From,
            reading.Period.To,
            reading.Zone.Id,
            computed.Totals,
            computed.UncreditedTasks,
            TeamOperatorDto.InOrder(computed.Operators.Select(
                row => TeamOperatorDto.Of(row, names.GetValueOrDefault(row.MemberId), active.Contains(row.MemberId)))));
    }
}

/// <summary>
/// El detalle de una persona, con la misma autorización del resumen. Una membresía sin nombre en el directorio del tenant <b>ni</b> datos en esta
/// consulta es 403: así responde igual una de otro tenant y una que no existe. La del tenant sin actividad es 200 con ceros.
/// </summary>
public sealed class GetOperatorProductivityHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsMemberDirectory members,
    TeamProductivityReader reader,
    TeamProductivityAudit audit,
    IValidator<GetOperatorProductivityQuery> validator)
    : IQueryHandler<GetOperatorProductivityQuery, OperatorProductivityDto>
{
    public async Task<OperatorProductivityDto> HandleAsync(GetOperatorProductivityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.ProductivityRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var reading = await reader.ReadAsync(query.TenantId, query.WarehouseId, query.Period, query.MemberId, cancellationToken);
        var computed = reading.Computed.Operators.Single();
        var name = (await members.FindNamesAsync(query.TenantId, [query.MemberId], cancellationToken)).GetValueOrDefault(query.MemberId);
        if (name is null && !computed.HasData)
        {
            throw WmsAuthorization.Denied();
        }

        // La misma regla de `active` del resumen, para una sola persona.
        var active = await members.CanPerformAsync(query.TenantId, query.MemberId, WmsPermissions.DocumentRead, cancellationToken);
        await audit.RecordOperatorAsync(query.TenantId, query.WarehouseId, query.MemberId, reading, cancellationToken);
        return new OperatorProductivityDto(
            query.WarehouseId,
            reading.Period.Period.ToString(),
            reading.Period.From,
            reading.Period.To,
            reading.Zone.Id,
            TeamOperatorDto.Of(computed, name, active),
            computed.Completed,
            computed.CompletedTruncated);
    }
}
