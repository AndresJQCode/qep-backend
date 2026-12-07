using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary><c>POST …/layout/racks/preview</c>: no escribe. Es una consulta (<c>IQuery</c>) aunque la ruta sea <c>POST</c>, porque lleva un cuerpo.</summary>
public sealed record PreviewRackBlockQuery(Guid TenantId, Guid WarehouseId, RackBlockRequest Request) : IQuery<RackBlockPreviewDto>;

/// <summary><c>POST …/layout/racks</c> (ruta IK): crea el árbol <c>Aisle</c> › <c>Rack</c> › <c>Level</c> › <c>Bin</c> y su geometría en una transacción.</summary>
public sealed record GenerateRackBlockCommand(Guid TenantId, Guid WarehouseId, RackBlockRequest Request) : ICommand<LayoutDto>;

/// <summary>
/// El validador de los dos: la vista previa y la generación aplican las mismas reglas (spec 2026-12-06 §2.4), sin repetirlas. Claves de
/// <c>errors</c> planas, las de las propiedades del cuerpo: <c>ZoneId</c>, <c>AisleCode</c>, <c>RacksPerSide</c>, <c>Sides</c> (distinto de 1 y 2),
/// <c>BaysPerRack</c>, <c>Levels</c>, <c>PositionsPerLevel</c>, <c>BayWidthM</c>, <c>DepthM</c>, <c>LevelHeightM</c>, <c>AisleWidthM</c>, <c>Origin</c>,
/// <c>Origin.X</c>, <c>Origin.Z</c>, <c>RotationDeg</c>, <c>Role</c>, <c>StorageClasses[i]</c>, <c>Capacity.*</c> y <c>CodePattern</c> (token desconocido o llave sin
/// cerrar). El tope de ubicaciones y los conflictos no son del validador: viajan por <c>RackBlockPlan</c>.
/// </summary>
public sealed class RackBlockRequestValidator : AbstractValidator<RackBlockRequest>
{
    public RackBlockRequestValidator()
    {
        RuleFor(request => request.ZoneId).NotEmpty();
        RuleFor(request => request.AisleCode)
            .Must(code => !string.IsNullOrWhiteSpace(code) && code.Trim().Length <= LocationCodes.MaxLength)
            .WithMessage($"El código del pasillo es obligatorio y tiene como máximo {LocationCodes.MaxLength} caracteres.");

        RuleFor(request => request.RacksPerSide).GreaterThanOrEqualTo(1);
        RuleFor(request => request.Sides).Must(sides => sides is 1 or 2).WithMessage("Un pasillo tiene uno o dos lados.");
        RuleFor(request => request.BaysPerRack).GreaterThanOrEqualTo(1);
        RuleFor(request => request.Levels).GreaterThanOrEqualTo(1);
        RuleFor(request => request.PositionsPerLevel).GreaterThanOrEqualTo(1);

        RuleFor(request => request.BayWidthM).MustBeASize();
        RuleFor(request => request.DepthM).MustBeASize();
        RuleFor(request => request.LevelHeightM).MustBeASize();
        RuleFor(request => request.AisleWidthM).MustBeAGap();
        RuleFor(request => request.RotationDeg).MustBeADegreeTurn();

        RuleFor(request => request.Origin).NotNull().WithMessage("El bloque necesita su origen.");
        When(request => request.Origin is not null, () =>
        {
            RuleFor(request => request.Origin!.X).MustBeAPosition();
            RuleFor(request => request.Origin!.Z).MustBeAPosition();
        });

        RuleFor(request => request.Role)
            .Must(role => LocationRules.TryParse<LocationRole>(role, out _))
            .WithMessage($"Elige uno de: {string.Join(", ", Enum.GetNames<LocationRole>())}.");
        RuleForEach(request => request.StorageClasses).MustBeAStorageClass();

        When(request => request.Capacity is not null, () =>
        {
            RuleFor(request => request.Capacity!.MaxWeightKg).MustFitTheWeightColumn();
            RuleFor(request => request.Capacity!.MaxVolumeM3).MustFitTheVolumeColumn();
        });

        RuleFor(request => request.CodePattern)
            .Must(pattern => RackBlockCodePattern.TryParse(pattern, out _))
            .WithMessage("El patrón sólo admite {aisle}, {side}, {rack}, {bay}, {level} y {position}, con cada llave cerrada.");
    }
}

/// <summary>
/// <c>POST …/layout/racks/preview</c> (spec 2026-12-06 §2.4): lo que la generación haría, sin escribir nada. Permiso → validador → bodega propia (ajena o
/// inexistente es 403, nunca 404) → bodega y plano <b>sin candado ni transacción</b>: es una lectura y la pantalla la repite mientras el usuario
/// mueve parámetros. Los conflictos (cruce, fuera del edificio, código tomado, demasiadas ubicaciones) viajan en <c>conflicts</c> con 200: la pantalla
/// necesita verlos todos a la vez. Sí son error la validación (422) y una zona que no es una <c>Zone</c> de la bodega (<c>wms.location.parent_invalid</c>).
/// </summary>
public sealed class PreviewRackBlockHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutRepository layouts,
    IValidator<RackBlockRequest> validator)
    : IQueryHandler<PreviewRackBlockQuery, RackBlockPreviewDto>
{
    public async Task<RackBlockPreviewDto> HandleAsync(PreviewRackBlockQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.WarehouseManage, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);

        var warehouse = await warehouses.GetAsync(query.TenantId, new WarehouseId(query.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var layout = await layouts.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);

        var plan = RackBlockPlan.Create(RackBlockSpecs.From(query.Request));
        var conflicts = plan.Check(warehouse, layout);

        return new RackBlockPreviewDto(
            [.. plan.Elements.Select(LayoutDtoMapper.ToDto)],
            plan.LocationCount,
            plan.SampleCodes(RackBlockPlan.SampleSize),
            [.. conflicts.Select(RackBlockConflicts.ToDto)]);
    }
}

internal static class RackBlockConflicts
{
    /// <summary>Lo que la pantalla resalta: con un cruce, el elemento <b>existente</b> (el que se nombra); con lo demás, el del conflicto.</summary>
    public static RackBlockConflictDto ToDto(RackBlockConflict conflict) =>
        conflict.Code == WmsErrorCodes.LayoutOverlap
            ? new RackBlockConflictDto(conflict.Code, conflict.OtherElementId, conflict.OtherElementName, conflict.LocationCode)
            : new RackBlockConflictDto(conflict.Code, conflict.ElementId, conflict.ElementName, conflict.LocationCode);
}

/// <summary>Del cuerpo ya validado al plan puro del dominio. Aquí se parsea lo que el validador aceptó: el rol, las clases y el patrón.</summary>
internal static class RackBlockSpecs
{
    public static RackBlockSpec From(RackBlockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var origin = request.Origin ?? throw new ArgumentException("The origin is required.", nameof(request));
        var capacity = request.Capacity is { } value
            ? LocationRules.Capacity(value.MaxWeightKg, value.MaxVolumeM3, value.MaxUnits)
            : LocationCapacity.None;

        return new RackBlockSpec(
            new LocationId(request.ZoneId),
            request.AisleCode ?? string.Empty,
            request.RacksPerSide,
            request.Sides,
            request.BaysPerRack,
            request.Levels,
            request.PositionsPerLevel,
            request.BayWidthM,
            request.DepthM,
            request.LevelHeightM,
            request.AisleWidthM,
            origin.X,
            origin.Z,
            request.RotationDeg,
            LocationRules.Parse<LocationRole>(request.Role ?? string.Empty),
            LocationRules.Classes(request.StorageClasses),
            capacity,
            request.CodePattern);
    }
}
