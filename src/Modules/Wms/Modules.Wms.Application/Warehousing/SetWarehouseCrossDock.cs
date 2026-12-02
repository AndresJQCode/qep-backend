using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado como <see cref="UpdateWarehouseCommand"/> (S25).</summary>
public sealed record SetWarehouseCrossDockCommand(Guid TenantId, Guid WarehouseId, bool Enabled, int MaxWaitHours, long Version)
    : ICommand<WarehouseDto>
{
    public static SetWarehouseCrossDockCommand From(Guid tenantId, Guid warehouseId, SetWarehouseCrossDockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, warehouseId, request.Enabled, request.MaxWaitHours, request.Version);
    }
}

public sealed class SetWarehouseCrossDockValidator : AbstractValidator<SetWarehouseCrossDockCommand>
{
    public SetWarehouseCrossDockValidator()
    {
        RuleFor(command => command.MaxWaitHours).InclusiveBetween(Warehouse.MinCrossDockWaitHours, Warehouse.MaxCrossDockWaitHours);
        // Sin cuerpo o sin version llega 0: se dice como error de campo y no como un 412 que confunde.
        RuleFor(command => command.Version).GreaterThan(0);
    }
}

/// <summary>
/// El interruptor del cross-docking de una bodega y su umbral de espera (spec T8 §5.8, D-6), con la versión de la bodega. Repetir lo mismo no
/// escribe ni audita. Apagar no toca los <c>CrossDock</c> abiertos; encender no reprocesa recepciones ya confirmadas (DA-23).
/// </summary>
public sealed class SetWarehouseCrossDockHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsGeographyReader geography,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<SetWarehouseCrossDockCommand> validator)
    : ICommandHandler<SetWarehouseCrossDockCommand, WarehouseDto>
{
    public async Task<WarehouseDto> HandleAsync(SetWarehouseCrossDockCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsNotFound.Warehouse(command.WarehouseId);
        WmsVersions.Ensure(warehouse.Version, command.Version);

        var now = clock.UtcNow;
        if (warehouse.SetCrossDock(command.Enabled, command.MaxWaitHours, now))
        {
            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                WarehouseUpdated,
                Resources.Warehouse,
                warehouse.Id.Value.ToString(),
                new Dictionary<string, string?>
                {
                    ["crossDockEnabled"] = warehouse.CrossDockEnabled ? "true" : "false",
                    ["crossDockMaxWaitHours"] = warehouse.CrossDockMaxWaitHours.ToString(CultureInfo.InvariantCulture),
                },
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await WarehouseDtoMapper.ToDtoAsync(warehouse, geography, cancellationToken);
    }
}
