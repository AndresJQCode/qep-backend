using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// La regla de una fuente de pedidos tal como la pantalla la dibuja (spec T5 §5.1, §7). Una fuente sin fila viaja con su default
/// (<c>Manual</c>/<c>Supervisor</c>), <see cref="IsDefault"/> verdadero y <see cref="Version"/> <c>0</c>: es la versión con la que el primer
/// <c>PUT</c> la crea. <see cref="WarehouseName"/> viaja ya resuelto porque la pantalla no cruza la lista de bodegas para pintar la regla; nulo
/// con <see cref="WarehouseId"/> nulo (la bodega principal «de ese momento»: la regla no la fija).
/// </summary>
public sealed record OutboundRuleDto(
    string Source,
    string ReleaseMode,
    string AllocationMode,
    Guid? WarehouseId,
    string? WarehouseName,
    bool IsDefault,
    long Version);

/// <summary>Siempre las cinco fuentes, en el orden de <see cref="OutboundSources.All"/>, tengan fila o no: la pantalla no conoce el enum del servidor
/// y una fuente que faltara no tendría dónde encenderse (BFF, colección de tamaño fijo).</summary>
public sealed record OutboundRuleListDto(IReadOnlyList<OutboundRuleDto> Items);

/// <summary>Cuerpo de <c>PUT /outbound-rules/{source}</c>. <c>Version</c> es la que el cliente leyó: <c>0</c> crea la fila. Un modo ausente se lee como
/// vacío y falla la validación del campo.</summary>
public sealed record UpdateOutboundRuleRequest(string? ReleaseMode, string? AllocationMode, Guid? WarehouseId, long Version);

public sealed record ListOutboundRulesQuery(Guid TenantId) : IQuery<OutboundRuleListDto>;

/// <summary><c>GET /outbound-rules</c> (<c>wms.outbound.manage</c>): las cinco fuentes siempre, con <c>isDefault</c> las que no tienen fila.</summary>
public sealed class ListOutboundRulesHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IOutboundRuleRepository rules,
    IWarehouseRepository warehouses)
    : IQueryHandler<ListOutboundRulesQuery, OutboundRuleListDto>
{
    public async Task<OutboundRuleListDto> HandleAsync(ListOutboundRulesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.OutboundManage, ct: cancellationToken);

        var stored = (await rules.ListAsync(query.TenantId, cancellationToken)).ToDictionary(rule => rule.Source, StringComparer.Ordinal);
        var names = (await warehouses.ListAsync(query.TenantId, includeInactive: true, cancellationToken))
            .ToDictionary(warehouse => warehouse.Id.Value, warehouse => warehouse.Name);
        return new OutboundRuleListDto(
            [.. OutboundSources.All.Select(source => OutboundRuleMapper.ToDto(
                stored.TryGetValue(source, out var rule) ? rule : null,
                source,
                rule?.WarehouseId is { } warehouseId ? names.GetValueOrDefault(warehouseId) : null))]);
    }
}

public sealed record UpdateOutboundRuleCommand(
    Guid TenantId, string Source, string ReleaseMode, string AllocationMode, Guid? WarehouseId, long Version) : ICommand<OutboundRuleDto>
{
    public static UpdateOutboundRuleCommand From(Guid tenantId, string source, UpdateOutboundRuleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, source, request.ReleaseMode ?? string.Empty, request.AllocationMode ?? string.Empty, request.WarehouseId, request.Version);
    }
}

/// <summary>Una fuente, un modo de liberación o un modo de asignación que no son un nombre exacto son un 422 <c>validation.failed</c> con la clave del
/// campo (nunca un 404 de ruta: la fuente es un dato que el formulario puede equivocar).</summary>
public sealed class UpdateOutboundRuleValidator : AbstractValidator<UpdateOutboundRuleCommand>
{
    public UpdateOutboundRuleValidator()
    {
        RuleFor(command => command.Source)
            .Must(source => OutboundSources.TryParse(source, out _))
            .WithMessage("La fuente debe ser Manual, Shopify, Store, Quotation o Wholesale.");
        RuleFor(command => command.ReleaseMode)
            .Must(mode => Enum.GetNames<OutboundReleaseMode>().Contains(mode, StringComparer.Ordinal))
            .WithMessage("El modo de liberación debe ser Manual o Auto.");
        RuleFor(command => command.AllocationMode)
            .Must(mode => Enum.GetNames<OutboundAllocationMode>().Contains(mode, StringComparer.Ordinal))
            .WithMessage("El modo de asignación debe ser Rules o Supervisor.");
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// Crea o cambia la regla de una fuente (spec T5 §5.1, §7). Permiso <c>wms.outbound.manage</c>. La versión va en el cuerpo
/// (<see cref="WmsVersions.Ensure"/>, 412): <c>0</c> crea la fila, y dos peticiones que la crean a la vez pierden contra la clave primaria, que
/// <c>WmsUnitOfWork</c> traduce al mismo 412. La bodega, si viene, tiene que ser del tenant (403, nunca 404) y estar activa (422
/// <c>wms.outbound.warehouse_invalid</c>); una regla <c>Auto</c> sin bodega necesita una bodega principal activa (422
/// <c>wms.outbound.rule_invalid</c>). La auditoría (valor anterior y nuevo) va en la misma transacción que el cambio.
/// </summary>
public sealed class UpdateOutboundRuleHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IOutboundRuleRepository rules,
    IWarehouseRepository warehouses,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateOutboundRuleCommand> validator)
    : ICommandHandler<UpdateOutboundRuleCommand, OutboundRuleDto>
{
    public async Task<OutboundRuleDto> HandleAsync(UpdateOutboundRuleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.OutboundManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var row = await rules.FindForUpdateAsync(command.TenantId, command.Source, cancellationToken);
        WmsVersions.Ensure(row?.Version ?? 0, command.Version);

        Warehouse? warehouse = null;
        if (command.WarehouseId is { } warehouseId)
        {
            warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(warehouseId), cancellationToken)
                ?? throw WmsAuthorization.Denied();
            await authorization.EnsureAsync(
                executionContext, command.TenantId, WmsPermissions.OutboundManage, warehouseId: warehouseId, ct: cancellationToken);
            if (!warehouse.IsActive)
            {
                throw new WmsDomainException(WmsErrorCodes.OutboundWarehouseInvalid, "La bodega está inactiva; actívala o elige otra.");
            }
        }

        var releaseMode = Enum.Parse<OutboundReleaseMode>(command.ReleaseMode);
        var allocationMode = Enum.Parse<OutboundAllocationMode>(command.AllocationMode);
        var principal = releaseMode == OutboundReleaseMode.Auto && warehouse is null
            ? await warehouses.FindPrincipalAsync(command.TenantId, cancellationToken)
            : null;
        Guid? principalId = principal is { IsActive: true } ? principal.Id.Value : null;

        var now = clock.UtcNow;
        var current = row ?? OutboundRule.DefaultFor(command.TenantId, command.Source);
        var before = (
            Release: current.ReleaseMode.ToString(),
            Allocation: current.AllocationMode.ToString(),
            Warehouse: current.WarehouseId?.ToString());
        if (row is null)
        {
            row = OutboundRule.Create(command.TenantId, command.Source, releaseMode, allocationMode, command.WarehouseId, principalId, now);
            rules.Add(row);
        }
        else
        {
            row.Update(releaseMode, allocationMode, command.WarehouseId, principalId, now);
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            OutboundRuleUpdated,
            Resources.OutboundRule,
            row.Source,
            new Dictionary<string, string?>
            {
                ["releaseMode"] = row.ReleaseMode.ToString(),
                ["allocationMode"] = row.AllocationMode.ToString(),
                ["warehouseId"] = row.WarehouseId?.ToString(),
                ["previousReleaseMode"] = before.Release,
                ["previousAllocationMode"] = before.Allocation,
                ["previousWarehouseId"] = before.Warehouse,
            },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return OutboundRuleMapper.ToDto(row, row.Source, warehouse?.Name);
    }
}

internal static class OutboundRuleMapper
{
    /// <summary>Una fuente sin fila viaja con su default, <c>isDefault</c> y versión <c>0</c>.</summary>
    public static OutboundRuleDto ToDto(OutboundRule? rule, string source, string? warehouseName)
    {
        var effective = rule ?? OutboundRule.DefaultFor(Guid.Empty, source);
        return new OutboundRuleDto(
            source,
            effective.ReleaseMode.ToString(),
            effective.AllocationMode.ToString(),
            effective.WarehouseId,
            warehouseName,
            rule is null,
            rule?.Version ?? 0);
    }
}
