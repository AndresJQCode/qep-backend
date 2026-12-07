using System.Globalization;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record DeleteLayoutElementCommand(Guid TenantId, Guid WarehouseId, Guid ElementId) : ICommand<LayoutDto>;

/// <summary>
/// <c>DELETE …/layout/elements/{elementId}</c> (spec 2026-12-06 §2.5): quita el elemento y las ubicaciones que cuelgan de él, sólo si ninguna tiene
/// existencias, placas, tareas ni historia. Responde el plano entero.
/// <list type="bullet">
/// <item>Permiso → bodega propia (ajena o inexistente es 403) → transacción con el candado <c>warehouse-layout:{id}</c> → bodega y plano.</item>
/// <item>Un elemento que no está (o una bodega sin plano) es 200 con el plano actual, sin escribir ni auditar: borrar es idempotente.</item>
/// <item>Las ubicaciones son el subárbol de <c>locationId</c> (nada si es nulo). Si alguna está atada a otro elemento o está en uso,
/// <c>wms.layout.element_in_use</c> y no se toca nada.</item>
/// <item>Se borran de las hojas hacia la raíz con las reglas del agregado (las de sistema siguen protegidas); el pasillo que queda sin estanterías no
/// se borra, porque no es la ubicación del elemento.</item>
/// </list>
/// </summary>
public sealed class DeleteLayoutElementHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutRepository layouts,
    ILayoutElementUsageProbe usageProbe,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<DeleteLayoutElementCommand, LayoutDto>
{
    public async Task<LayoutDto> HandleAsync(DeleteLayoutElementCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(LayoutLocks.Of(command.WarehouseId), cancellationToken);

        var layout = await layouts.FindForUpdateAsync(command.TenantId, command.WarehouseId, cancellationToken);
        if (layout is null)
        {
            return new LayoutDto(0, null, []);
        }

        var element = layout.FindElement(command.ElementId);
        if (element is null)
        {
            return LayoutDtoMapper.ToDto(layout);
        }

        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var locations = SubtreeOf(warehouse, element.LocationId);
        await EnsureUnusedAsync(command.TenantId, layout, element, locations, cancellationToken);

        // De las hojas hacia la raíz: el agregado exige que no tenga hijos, y el repositorio sólo le dice a EF que borre la fila.
        foreach (var location in locations.AsEnumerable().Reverse())
        {
            warehouse.RemoveLocation(location.Id);
            warehouses.RemoveLocation(location);
        }

        var now = clock.UtcNow;
        layout.RemoveElement(element.Id, now);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            LayoutElementDeleted,
            Resources.WarehouseLayout,
            command.WarehouseId.ToString(),
            new Dictionary<string, string?>
            {
                ["elementId"] = element.Id.ToString(),
                ["kind"] = element.Kind.ToString(),
                ["name"] = element.Name,
                ["locationId"] = element.LocationId?.ToString(),
                ["deletedLocationCount"] = locations.Count.ToString(CultureInfo.InvariantCulture),
            },
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return LayoutDtoMapper.ToDto(layout);
    }

    private async Task EnsureUnusedAsync(
        Guid tenantId, WarehouseLayout layout, LayoutElement element, List<Location> locations, CancellationToken cancellationToken)
    {
        if (locations.Count == 0)
        {
            return;
        }

        var ids = locations.Select(location => location.Id.Value).ToHashSet();
        var heldByAnother = layout.Elements.Any(other => other.Id != element.Id && other.LocationId is { } id && ids.Contains(id));
        if (heldByAnother || await usageProbe.IsInUseAsync(tenantId, ids, cancellationToken))
        {
            throw new LayoutElementInUseException(element.Id, element.Name);
        }
    }

    /// <summary>La ubicación del elemento y todo lo que cuelga de ella, de la raíz hacia las hojas (por niveles). Vacío si no está atado.</summary>
    private static List<Location> SubtreeOf(Warehouse warehouse, Guid? rootId)
    {
        if (rootId is not { } id || warehouse.FindLocation(new LocationId(id)) is not { } root)
        {
            return [];
        }

        var children = warehouse.Locations.ToLookup(location => location.ParentId);
        var subtree = new List<Location> { root };
        for (var index = 0; index < subtree.Count; index++)
        {
            subtree.AddRange(children[subtree[index].Id]);
        }

        return subtree;
    }
}
