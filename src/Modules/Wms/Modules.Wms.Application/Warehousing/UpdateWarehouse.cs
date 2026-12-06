using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado como <see cref="CreateWarehouseCommand"/> (S25).</summary>
public sealed record UpdateWarehouseCommand(
    Guid TenantId,
    Guid WarehouseId,
    string Name,
    Guid? CityId,
    bool IsActive,
    long Version,
    string Country,
    string? CityName,
    Guid? RegionId)
    : ICommand<WarehouseDto>, IWarehouseLocalityCommand
{
    public static UpdateWarehouseCommand From(Guid tenantId, Guid warehouseId, UpdateWarehouseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Regla 1 también en la edición: un PUT sin país deja la bodega en CO (spec 2026-12-05 §9, riesgo aceptado).
        return new(
            tenantId,
            warehouseId,
            request.Name ?? string.Empty,
            request.CityId,
            request.IsActive,
            request.Version,
            WarehouseLocalityRules.CountryOrColombia(request.Country),
            request.CityName,
            request.RegionId);
    }
}

public sealed class UpdateWarehouseValidator : AbstractValidator<UpdateWarehouseCommand>
{
    public UpdateWarehouseValidator()
    {
        RuleFor(command => command.Name).MustBeAWarehouseName();
        Include(new WarehouseLocalityRules());
    }
}

public sealed class UpdateWarehouseHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWmsGeographyReader geography,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateWarehouseCommand> validator)
    : ICommandHandler<UpdateWarehouseCommand, WarehouseDto>
{
    public async Task<WarehouseDto> HandleAsync(UpdateWarehouseCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsNotFound.Warehouse(command.WarehouseId);
        WmsVersions.Ensure(warehouse.Version, command.Version);
        await WarehouseRules.EnsureCityAsync(geography, command.CityId, cancellationToken);
        await WarehouseRules.EnsureRegionAsync(geography, command.Country, command.RegionId, cancellationToken);

        var before = (warehouse.Name, warehouse.Country, warehouse.CityId, warehouse.CityName, warehouse.RegionId, warehouse.IsActive);
        var now = clock.UtcNow;
        warehouse.Update(command.Name, command.ToLocality(), command.IsActive, now);

        // Sólo lo que cambió: el reporte de auditoría pregunta «qué campo», no «cómo quedó la bodega».
        var changed = new Dictionary<string, string?>();
        if (before.Name != warehouse.Name)
        {
            changed["name"] = warehouse.Name;
        }

        if (!string.Equals(before.Country, warehouse.Country, StringComparison.Ordinal))
        {
            changed["country"] = warehouse.Country;
        }

        if (before.CityId != warehouse.CityId)
        {
            changed["cityId"] = warehouse.CityId?.ToString();
        }

        if (!string.Equals(before.CityName, warehouse.CityName, StringComparison.Ordinal))
        {
            changed["cityName"] = warehouse.CityName;
        }

        if (before.RegionId != warehouse.RegionId)
        {
            changed["regionId"] = warehouse.RegionId?.ToString();
        }

        if (before.IsActive != warehouse.IsActive)
        {
            changed["isActive"] = warehouse.IsActive ? "true" : "false";
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            WarehouseUpdated,
            Resources.Warehouse,
            warehouse.Id.Value.ToString(),
            changed,
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await WarehouseDtoMapper.ToDtoAsync(warehouse, geography, cancellationToken);
    }
}
